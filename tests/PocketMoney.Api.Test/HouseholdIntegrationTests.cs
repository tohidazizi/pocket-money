using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using PocketMoney.Application;
using PocketMoney.Application.Contract;
using PocketMoney.Global;
using Xunit;

namespace PocketMoney.Api.Test;

/// <summary>
/// Phase 2 integration tests: household CRUD, auto-registration, parent PIN
/// (API Spec §3, §4.1, SDS §7.1.2) against real PostgreSQL.
/// UIDs are unique per test — the database persists across the run.
/// </summary>
[Collection("database")]
public class HouseholdIntegrationTests
{
    private readonly DatabaseFixture _fixture;
    private static readonly FakeTimeProvider Time = new();

    public HouseholdIntegrationTests(DatabaseFixture fixture) => _fixture = fixture;

    private HouseholdService CreateService(DatabaseFixture fixture)
    {
        // One shared context: the audit service stages rows on the same
        // unit of work the service saves.
        var db = fixture.CreateContext();
        return new HouseholdService(db, new AuditService(db), Time);
    }

    private static string UniqueIp() =>
        $"10.{Random.Shared.Next(1, 254)}.{Random.Shared.Next(1, 254)}.{Random.Shared.Next(1, 254)}";

    // ------------------------------------------------------------------
    // Auto-Registration (SDS §7.1.2, C1)
    // ------------------------------------------------------------------

    [Fact]
    public async Task First_sign_in_creates_household_with_owner_parent()
    {
        var uid = Guid.NewGuid().ToString("D");
        var service = CreateService(_fixture);

        var result = await service.GetOrCreateAsync(uid, "new@test.local", emailVerified: true, UniqueIp());
        var response = result.Should().BeOfType<GetHouseholdResult.Ok>().Which.Household;

        var self = response.Parents.Should().ContainSingle().Subject;
        self.Id.Should().Be(uid);
        self.IsOwner.Should().BeTrue();
        self.HasPin.Should().BeFalse();
        response.MaxParents.Should().Be(Constants.MaxParentsPerHousehold);

        await using var db = _fixture.CreateContext();
        var household = await db.Households.SingleAsync(h => h.Id == response.Id);
        household.DefaultCurrencyKey.Should().Be(CurrencyType.PointKey);
    }

    [Fact]
    public async Task Second_sign_in_returns_existing_household_without_duplication()
    {
        var (household, owner) = await _fixture.SeedHouseholdAsync();
        var service = CreateService(_fixture);

        var first = (await service.GetOrCreateAsync(owner.Id, owner.Email, emailVerified: true, UniqueIp()))
            .Should().BeOfType<GetHouseholdResult.Ok>().Which.Household;
        var second = (await service.GetOrCreateAsync(owner.Id, email: null, emailVerified: false, UniqueIp()))
            .Should().BeOfType<GetHouseholdResult.Ok>().Which.Household;

        first.Id.Should().Be(household.Id);
        second.Id.Should().Be(household.Id);
        second.Parents.Should().HaveCount(1);
    }

    [Fact]
    public async Task Sign_in_with_verified_pending_invitation_email_joins_inviting_household()
    {
        var (household, owner) = await _fixture.SeedHouseholdAsync();
        var invitedEmail = $"invited-{Guid.NewGuid():N}@test.local";
        await _fixture.SeedPendingInvitationAsync(household.Id, owner.Id, invitedEmail);
        var guestUid = Guid.NewGuid().ToString("D");
        var service = CreateService(_fixture);

        var result = await service.GetOrCreateAsync(
            guestUid, invitedEmail.ToUpperInvariant(), emailVerified: true, UniqueIp());
        var response = result.Should().BeOfType<GetHouseholdResult.Ok>().Which.Household;

        response.Id.Should().Be(household.Id);
        response.Parents.Should().HaveCount(2);
        response.Parents.Single(p => p.Id == guestUid).IsOwner.Should().BeFalse();

        await using var db = _fixture.CreateContext();
        var invitation = await db.HouseholdInvitations.SingleAsync(i => i.HouseholdId == household.Id);
        invitation.IsAccepted.Should().BeTrue();
        var audit = await db.AuditLogs
            .Where(a => a.EventType == AuditEventType.ParentJoined && a.ActorId == guestUid)
            .ToListAsync();
        audit.Should().ContainSingle();
    }

    [Fact]
    public async Task Sign_in_with_unverified_pending_invitation_email_is_rejected_and_creates_nothing()
    {
        var (household, owner) = await _fixture.SeedHouseholdAsync();
        var invitedEmail = $"invited-unverified-{Guid.NewGuid():N}@test.local";
        await _fixture.SeedPendingInvitationAsync(household.Id, owner.Id, invitedEmail);
        var unverifiedUid = Guid.NewGuid().ToString("D");
        var service = CreateService(_fixture);

        var rejected = await service.GetOrCreateAsync(
            unverifiedUid, invitedEmail, emailVerified: false, UniqueIp());

        rejected.Should().BeOfType<GetHouseholdResult.EmailNotVerified>(
            "an unverified email must neither join the inviting household nor create a trap household");

        await using (var db = _fixture.CreateContext())
        {
            (await db.Parents.AnyAsync(p => p.Id == unverifiedUid)).Should().BeFalse();
            var invitation = await db.HouseholdInvitations.SingleAsync(i => i.HouseholdId == household.Id);
            invitation.IsAccepted.Should().BeFalse();
        }

        // Once verified, the legitimate invitee joins cleanly.
        var verified = await CreateService(_fixture).GetOrCreateAsync(
            unverifiedUid, invitedEmail, emailVerified: true, UniqueIp());

        verified.Should().BeOfType<GetHouseholdResult.Ok>()
            .Which.Household.Id.Should().Be(household.Id);
    }

    [Fact]
    public async Task Sign_in_with_unverified_email_and_no_invitation_creates_own_household()
    {
        var uid = Guid.NewGuid().ToString("D");
        var email = $"solo-{Guid.NewGuid():N}@test.local";
        var service = CreateService(_fixture);

        var result = await service.GetOrCreateAsync(uid, email, emailVerified: false, UniqueIp());

        result.Should().BeOfType<GetHouseholdResult.Ok>()
            .Which.Household.Parents.Should().ContainSingle(p => p.Id == uid && p.IsOwner);
    }

    [Fact]
    public async Task Sign_in_with_like_wildcard_characters_in_email_does_not_match_other_invitations()
    {
        var (household, owner) = await _fixture.SeedHouseholdAsync();
        var tag = Guid.NewGuid().ToString("N")[..8];
        var invitedEmail = $"alice1bob.{tag}@test.local";
        await _fixture.SeedPendingInvitationAsync(household.Id, owner.Id, invitedEmail);

        // Under ILIKE, '_' matches '1' and '%' matches any prefix.
        var underscoreUid = Guid.NewGuid().ToString("D");
        var percentUid = Guid.NewGuid().ToString("D");

        var underscoreResp = (await CreateService(_fixture).GetOrCreateAsync(
                underscoreUid, $"alice_bob.{tag}@test.local", emailVerified: true, UniqueIp()))
            .Should().BeOfType<GetHouseholdResult.Ok>().Which.Household;

        var percentResp = (await CreateService(_fixture).GetOrCreateAsync(
                percentUid, $"%.{tag}@test.local", emailVerified: true, UniqueIp()))
            .Should().BeOfType<GetHouseholdResult.Ok>().Which.Household;

        underscoreResp.Id.Should().NotBe(household.Id, "'_' in caller email must not act as a single-char wildcard");
        percentResp.Id.Should().NotBe(household.Id, "'%' in caller email must not act as a multi-char wildcard");

        await using var db = _fixture.CreateContext();
        var invitation = await db.HouseholdInvitations.SingleAsync(i => i.HouseholdId == household.Id);
        invitation.IsAccepted.Should().BeFalse();
    }

    // ------------------------------------------------------------------
    // PUT /household/settings (API Spec §3.3)
    // ------------------------------------------------------------------

    [Fact]
    public async Task Update_settings_changes_name_and_default_currency()
    {
        var (household, owner) = await _fixture.SeedHouseholdAsync();
        var service = CreateService(_fixture);

        var result = await service.UpdateSettingsAsync(owner.Id, "The Azizi Family", "USD", UniqueIp());

        result.Should().BeOfType<UpdateSettingsResult.Ok>()
            .Which.Household.DisplayName.Should().Be("The Azizi Family");

        await using var db = _fixture.CreateContext();
        var reloaded = await db.Households.SingleAsync(h => h.Id == household.Id);
        reloaded.DefaultCurrencyKey.Should().Be("USD");
    }

    [Fact]
    public async Task Update_settings_rejects_unknown_currency_key()
    {
        var (_, owner) = await _fixture.SeedHouseholdAsync();
        var service = CreateService(_fixture);

        var result = await service.UpdateSettingsAsync(owner.Id, null, "XYZ", UniqueIp());

        result.Should().BeOfType<UpdateSettingsResult.ValidationFailed>();
    }

    [Fact]
    public async Task Update_settings_rejects_oversized_display_name()
    {
        var (_, owner) = await _fixture.SeedHouseholdAsync();
        var service = CreateService(_fixture);

        var result = await service.UpdateSettingsAsync(owner.Id, new string('a', 61), "USD", UniqueIp());

        result.Should().BeOfType<UpdateSettingsResult.ValidationFailed>();
    }

    // ------------------------------------------------------------------
    // DELETE /household (API Spec §3.4)
    // ------------------------------------------------------------------

    [Fact]
    public async Task Owner_can_delete_household_and_audit_survives()
    {
        var (household, owner) = await _fixture.SeedHouseholdAsync();
        var service = CreateService(_fixture);

        var result = await service.DeleteAsync(owner.Id, UniqueIp());

        result.Should().BeOfType<DeleteHouseholdResult.Deleted>();

        await using var db = _fixture.CreateContext();
        (await db.Households.AnyAsync(h => h.Id == household.Id)).Should().BeFalse();
        (await db.Parents.AnyAsync(p => p.Id == owner.Id)).Should().BeFalse();
        var audit = await db.AuditLogs
            .Where(a => a.EventType == AuditEventType.HouseholdDeleted && a.HouseholdId == household.Id)
            .ToListAsync();
        audit.Should().ContainSingle();
    }

    [Fact]
    public async Task Owner_can_delete_household_with_children_transactions_second_parent_and_invitations_atomically()
    {
        var (household, owner) = await _fixture.SeedHouseholdAsync(displayName: "Full Subtree Home");
        var secondParent = await _fixture.SeedSecondParentAsync(household.Id);
        var (invitation, _) = await _fixture.SeedPendingInvitationAsync(
            household.Id, owner.Id, $"pending-{Guid.NewGuid():N}@test.local");

        Guid childByOwnerId;
        Guid childBySecondId;
        Guid tx1Id;
        Guid tx2Id;
        await using (var seedDb = _fixture.CreateContext())
        {
            var childByOwner = new PocketMoney.Domain.Entities.Child
            {
                HouseholdId = household.Id,
                AccountId = Base31Generator.GenerateAccountId(),
                DisplayName = "Mia",
                PinHash = PinHasher.Hash("1234"),
                CurrencyKey = "USD",
                CurrentBalance = 25.00m,
                CreatorId = owner.Id,
            };
            var childBySecond = new PocketMoney.Domain.Entities.Child
            {
                HouseholdId = household.Id,
                AccountId = Base31Generator.GenerateAccountId(),
                DisplayName = "Leo",
                PinHash = PinHasher.Hash("5678"),
                CurrencyKey = "USD",
                CurrentBalance = 10.00m,
                CreatorId = secondParent.Id,
            };
            var tx1 = new PocketMoney.Domain.Entities.Transaction
            {
                HouseholdId = household.Id,
                ChildId = childByOwner.Id,
                Type = TransactionType.Credit,
                CurrencyKey = "USD",
                Amount = 25.00m,
                Reason = "Birthday gift",
                RemainingAfter = 25.00m,
                CreatorId = owner.Id,
            };
            var tx2 = new PocketMoney.Domain.Entities.Transaction
            {
                HouseholdId = household.Id,
                ChildId = childBySecond.Id,
                Type = TransactionType.Credit,
                CurrencyKey = "USD",
                Amount = 10.00m,
                Reason = "Chores",
                RemainingAfter = 10.00m,
                CreatorId = secondParent.Id,
            };

            seedDb.Children.AddRange(childByOwner, childBySecond);
            seedDb.Transactions.AddRange(tx1, tx2);
            await seedDb.SaveChangesAsync();

            childByOwnerId = childByOwner.Id;
            childBySecondId = childBySecond.Id;
            tx1Id = tx1.Id;
            tx2Id = tx2.Id;
        }

        var service = CreateService(_fixture);
        var result = await service.DeleteAsync(owner.Id, UniqueIp());

        result.Should().BeOfType<DeleteHouseholdResult.Deleted>(
            "children.creator_id -> parents RESTRICT must not block owner household deletion (C4)");

        await using var verifyDb = _fixture.CreateContext();
        (await verifyDb.Households.AnyAsync(h => h.Id == household.Id)).Should().BeFalse();
        (await verifyDb.Parents.AnyAsync(p => p.HouseholdId == household.Id)).Should().BeFalse();
        (await verifyDb.Children.AnyAsync(c => c.Id == childByOwnerId || c.Id == childBySecondId)).Should().BeFalse();
        (await verifyDb.Transactions.AnyAsync(t => t.Id == tx1Id || t.Id == tx2Id)).Should().BeFalse();
        (await verifyDb.HouseholdInvitations.AnyAsync(i => i.Id == invitation.Id)).Should().BeFalse();

        var audits = await verifyDb.AuditLogs
            .Where(a => a.EventType == AuditEventType.HouseholdDeleted && a.HouseholdId == household.Id)
            .ToListAsync();
        audits.Should().ContainSingle().Which.ActorId.Should().Be(owner.Id);
    }

    [Fact]
    public async Task Non_owner_delete_is_rejected()
    {
        var (household, owner) = await _fixture.SeedHouseholdAsync();
        var second = await _fixture.SeedSecondParentAsync(household.Id);
        var service = CreateService(_fixture);

        var result = await service.DeleteAsync(second.Id, UniqueIp());

        result.Should().BeOfType<DeleteHouseholdResult.OwnerOnly>();

        await using var db = _fixture.CreateContext();
        (await db.Households.AnyAsync(h => h.Id == household.Id)).Should().BeTrue();
    }

    // ------------------------------------------------------------------
    // PUT /household/parents/me/pin (API Spec §4.1)
    // ------------------------------------------------------------------

    [Fact]
    public async Task First_time_pin_set_succeeds_without_current_pin()
    {
        var (_, owner) = await _fixture.SeedHouseholdAsync();
        var service = CreateService(_fixture);

        var result = await service.SetMyPinAsync(owner.Id, currentPin: null, newPin: "4321", UniqueIp());

        result.Should().BeOfType<SetParentPinResult.Ok>();

        await using var db = _fixture.CreateContext();
        var parent = await db.Parents.SingleAsync(p => p.Id == owner.Id);
        PinHasher.Verify("4321", parent.ParentPinHash).Should().BeTrue();
    }

    [Fact]
    public async Task First_time_pin_set_with_current_pin_is_validation_error()
    {
        var (_, owner) = await _fixture.SeedHouseholdAsync();
        var service = CreateService(_fixture);

        var result = await service.SetMyPinAsync(owner.Id, currentPin: "1234", newPin: "4321", UniqueIp());

        result.Should().BeOfType<SetParentPinResult.ValidationFailed>();
    }

    [Fact]
    public async Task Pin_change_requires_matching_current_pin()
    {
        var (_, owner) = await _fixture.SeedHouseholdAsync();
        var service = CreateService(_fixture);
        await service.SetMyPinAsync(owner.Id, null, "4321", UniqueIp());

        var wrong = await service.SetMyPinAsync(owner.Id, "9999", "5555", UniqueIp());
        var missing = await service.SetMyPinAsync(owner.Id, null, "5555", UniqueIp());
        var right = await service.SetMyPinAsync(owner.Id, "4321", "5555", UniqueIp());

        wrong.Should().BeOfType<SetParentPinResult.InvalidCredentials>();
        missing.Should().BeOfType<SetParentPinResult.ValidationFailed>();
        right.Should().BeOfType<SetParentPinResult.Ok>();
    }

    // ------------------------------------------------------------------
    // POST /household/parents/me/pin/verify (code review v01.1.0 M9)
    // ------------------------------------------------------------------

    [Fact]
    public async Task Verify_pin_is_read_only_and_does_not_rewrite_hash_or_append_audit_logs()
    {
        var (_, owner) = await _fixture.SeedHouseholdAsync();
        var limiter = new ParentPinAttemptLimiter();
        var time = new FakeTimeProvider();

        await using (var setupDb = _fixture.CreateContext())
        {
            var setupService = new HouseholdService(setupDb, new AuditService(setupDb), time, limiter);
            (await setupService.SetMyPinAsync(owner.Id, null, "4321", UniqueIp()))
                .Should().BeOfType<SetParentPinResult.Ok>();
        }

        string hashBefore;
        int auditCountBefore;
        await using (var beforeDb = _fixture.CreateContext())
        {
            hashBefore = (await beforeDb.Parents.SingleAsync(p => p.Id == owner.Id)).ParentPinHash;
            auditCountBefore = await beforeDb.AuditLogs
                .CountAsync(a => a.ActorId == owner.Id && a.EventType == AuditEventType.ParentPinChanged);
        }

        await using (var verifyDb = _fixture.CreateContext())
        {
            var service = new HouseholdService(verifyDb, new AuditService(verifyDb), time, limiter);
            var ok = await service.VerifyMyPinAsync(owner.Id, "4321", UniqueIp());
            ok.Should().BeOfType<VerifyParentPinResult.Ok>();
        }

        await using var afterDb = _fixture.CreateContext();
        var hashAfter = (await afterDb.Parents.SingleAsync(p => p.Id == owner.Id)).ParentPinHash;
        var auditCountAfter = await afterDb.AuditLogs
            .CountAsync(a => a.ActorId == owner.Id && a.EventType == AuditEventType.ParentPinChanged);

        hashAfter.Should().Be(hashBefore, "verifying the PIN must not re-salt/re-write parents.parent_pin_hash");
        auditCountAfter.Should().Be(auditCountBefore, "idle-unlock verification must not emit ParentPinChanged audit rows");
    }

    [Fact]
    public async Task Verify_pin_returns_PinNotSet_when_parent_has_no_pin_and_throttles_after_max_failures()
    {
        var (_, owner) = await _fixture.SeedHouseholdAsync();
        var limiter = new ParentPinAttemptLimiter();
        var time = new FakeTimeProvider();

        await using (var noPinDb = _fixture.CreateContext())
        {
            var noPinService = new HouseholdService(noPinDb, new AuditService(noPinDb), time, limiter);
            (await noPinService.VerifyMyPinAsync(owner.Id, "1234", UniqueIp()))
                .Should().BeOfType<VerifyParentPinResult.PinNotSet>();
        }

        await using (var setDb = _fixture.CreateContext())
        {
            var setService = new HouseholdService(setDb, new AuditService(setDb), time, limiter);
            await setService.SetMyPinAsync(owner.Id, null, "2468", UniqueIp());
        }

        await using var db = _fixture.CreateContext();
        var service = new HouseholdService(db, new AuditService(db), time, limiter);

        for (var i = 1; i < Constants.Parent.MaxPinVerifyAttempts; i++)
        {
            (await service.VerifyMyPinAsync(owner.Id, "0000", UniqueIp()))
                .Should().BeOfType<VerifyParentPinResult.InvalidCredentials>();
        }

        var locked = await service.VerifyMyPinAsync(owner.Id, "0000", UniqueIp());
        locked.Should().BeOfType<VerifyParentPinResult.Locked>()
            .Which.LockedUntil.Should().Be(time.GetUtcNow().AddMinutes(Constants.Parent.PinVerifyCooldownMinutes));

        // Even the correct PIN is rejected while cooldown is active.
        (await service.VerifyMyPinAsync(owner.Id, "2468", UniqueIp()))
            .Should().BeOfType<VerifyParentPinResult.Locked>();

        // Once the cooldown elapses, the correct PIN succeeds again.
        time.Advance(TimeSpan.FromMinutes(Constants.Parent.PinVerifyCooldownMinutes + 1));
        (await service.VerifyMyPinAsync(owner.Id, "2468", UniqueIp()))
            .Should().BeOfType<VerifyParentPinResult.Ok>();
    }
}
