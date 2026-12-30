using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using PocketMoney.Application;
using PocketMoney.Application.Contract;
using PocketMoney.Global;
using Xunit;

namespace PocketMoney.Api.Test;

/// <summary>
/// Vertical slice integration tests: child login + lockout ladder (SDS §3.3)
/// against real PostgreSQL. Deterministic via injected TimeProvider.
/// </summary>
[Collection("database")]
public class ChildLoginIntegrationTests
{
    private readonly DatabaseFixture _fixture;

    // The IP-ban ladder (SDS §3.3) keys on IP. Each test gets its own IP so
    // attempts never accumulate across tests; within a test the same IP is
    // reused so the ladder counts correctly.
    private static ClientInfo NewClient() =>
        new($"10.{Random.Shared.Next(1, 254)}.{Random.Shared.Next(1, 254)}.{Random.Shared.Next(1, 254)}",
            "POST /api/v1/auth/child/login | UA: test");

    public ChildLoginIntegrationTests(DatabaseFixture fixture) => _fixture = fixture;

    private ChildAuthService CreateService(FakeTimeProvider time)
    {
        // The issuer needs config; a stub avoids Jwt key plumbing in tests.
        return new ChildAuthService(_fixture.CreateContext(), new StubTokenIssuer(), time);
    }

    [Fact]
    public async Task Successful_login_returns_token_and_resets_counter()
    {
        var client = NewClient();
        var child = await _fixture.SeedChildAsync("1234");
        var service = CreateService(new FakeTimeProvider());

        var result = await service.LoginAsync(child.AccountId, "1234", client);

        result.Should().BeOfType<ChildLoginResult.Success>()
            .Which.DisplayName.Should().Be("Mia");

        await using var db = _fixture.CreateContext();
        var reloaded = await db.Children.FirstAsync(c => c.Id == child.Id);
        reloaded.UnsuccessfulLoginAttempts.Should().Be(0);
    }

    [Fact]
    public async Task Wrong_pin_returns_invalid_credentials()
    {
        var client = NewClient();
        var child = await _fixture.SeedChildAsync("1234");
        var service = CreateService(new FakeTimeProvider());

        var result = await service.LoginAsync(child.AccountId, "9999", client);

        result.Should().BeOfType<ChildLoginResult.InvalidCredentials>();
    }

    [Fact]
    public async Task Lowercase_account_id_is_normalized_to_uppercase()
    {
        var client = NewClient();
        var child = await _fixture.SeedChildAsync("1234", accountId: "MJ74K");
        var service = CreateService(new FakeTimeProvider());

        var result = await service.LoginAsync("mj74k", "1234", client);

        result.Should().BeOfType<ChildLoginResult.Success>();
    }

    [Fact]
    public async Task Malformed_input_returns_validation_failed_and_is_audited()
    {
        var client = NewClient();
        var service = CreateService(new FakeTimeProvider());

        var result = await service.LoginAsync("bad", "12", client);

        result.Should().BeOfType<ChildLoginResult.ValidationFailed>();

        await using var db = _fixture.CreateContext();
        (await db.LoginAttempts.CountAsync(l => l.AccountId == "bad")).Should().Be(1);
    }

    [Fact]
    public async Task Unknown_account_returns_invalid_credentials_and_is_audited()
    {
        var client = NewClient();
        var service = CreateService(new FakeTimeProvider());

        var result = await service.LoginAsync("ZZZZZ", "1234", client);

        result.Should().BeOfType<ChildLoginResult.InvalidCredentials>();

        await using var db = _fixture.CreateContext();
        (await db.LoginAttempts.CountAsync(l => l.AccountId == "ZZZZZ" && !l.IsSuccessful)).Should().Be(1);
    }

    [Fact]
    public async Task Lockout_ladder_3_failures_locks_for_5_minutes()
    {
        var client = NewClient();
        var child = await _fixture.SeedChildAsync("1234");
        var time = new FakeTimeProvider();
        var service = CreateService(time);

        for (var i = 0; i < Constants.Lockout.MaxFailedAttemptsPerLockout; i++)
            await service.LoginAsync(child.AccountId, "0000", client);

        var locked = await service.LoginAsync(child.AccountId, "1234", client); // correct PIN still fails

        locked.Should().BeOfType<ChildLoginResult.Locked>()
            .Which.LockedUntil.Should().Be(time.GetUtcNow().AddMinutes(Constants.Lockout.FirstLockoutMinutes));
    }

    [Fact]
    public async Task Lockout_ladder_6_failures_locks_for_15_minutes()
    {
        var client = NewClient();
        var child = await _fixture.SeedChildAsync("1234");
        var time = new FakeTimeProvider();
        var service = CreateService(time);

        for (var i = 0; i < Constants.Lockout.MaxFailedAttemptsPerLockout; i++)
            await service.LoginAsync(child.AccountId, "0000", client);

        // M4: advance past the 5-minute lock so the next 3 failures reach tier 2 (15 min).
        time.Advance(TimeSpan.FromMinutes(Constants.Lockout.FirstLockoutMinutes + 1));

        for (var i = 0; i < Constants.Lockout.MaxFailedAttemptsPerLockout; i++)
            await service.LoginAsync(child.AccountId, "0000", client);

        var locked = await service.LoginAsync(child.AccountId, "1234", client);

        locked.Should().BeOfType<ChildLoginResult.Locked>()
            .Which.LockedUntil.Should().Be(time.GetUtcNow().AddMinutes(Constants.Lockout.SecondLockoutMinutes));
    }

    [Fact]
    public async Task Lockout_ladder_9_failures_locks_permanently()
    {
        var client = NewClient();
        var child = await _fixture.SeedChildAsync("1234");
        var time = new FakeTimeProvider();
        var service = CreateService(time);

        for (var i = 0; i < Constants.Lockout.MaxFailedAttemptsPerLockout; i++)
            await service.LoginAsync(child.AccountId, "0000", client);

        time.Advance(TimeSpan.FromMinutes(Constants.Lockout.FirstLockoutMinutes + 1));

        for (var i = 0; i < Constants.Lockout.MaxFailedAttemptsPerLockout; i++)
            await service.LoginAsync(child.AccountId, "0000", client);

        time.Advance(TimeSpan.FromMinutes(Constants.Lockout.SecondLockoutMinutes + 1));

        for (var i = 0; i < Constants.Lockout.MaxFailedAttemptsPerLockout; i++)
            await service.LoginAsync(child.AccountId, "0000", client);

        var locked = await service.LoginAsync(child.AccountId, "1234", client);

        locked.Should().BeOfType<ChildLoginResult.PermanentlyLocked>();

        await using var db = _fixture.CreateContext();
        var reloaded = await db.Children.FirstAsync(c => c.Id == child.Id);
        reloaded.IsPermanentlyLocked.Should().BeTrue();
    }

    [Fact]
    public async Task Hammering_active_5_minute_lock_does_not_escalate_to_permanent_lock_and_recovers_after_expiry()
    {
        var child = await _fixture.SeedChildAsync("1234");
        var time = new FakeTimeProvider();
        var service = CreateService(time);

        // 3 wrong attempts trigger the 5-minute timed lock.
        for (var i = 0; i < Constants.Lockout.MaxFailedAttemptsPerLockout; i++)
            await service.LoginAsync(child.AccountId, "0000", NewClient());

        // Hammer 12 more times across rotating IPs while the 5-minute lock is active (M4).
        for (var i = 0; i < 12; i++)
        {
            var duringLock = await service.LoginAsync(child.AccountId, "0000", NewClient());
            duringLock.Should().BeOfType<ChildLoginResult.Locked>(
                "attempts during an active timed lock must not escalate to permanent lock");
        }

        // Once the 5-minute lock expires, the child can still log in with the valid PIN.
        time.Advance(TimeSpan.FromMinutes(Constants.Lockout.FirstLockoutMinutes + 1));
        var afterExpiry = await service.LoginAsync(child.AccountId, "1234", NewClient());
        afterExpiry.Should().BeOfType<ChildLoginResult.Success>();
    }

    [Fact]
    public async Task Ip_ban_count_decays_after_quiet_period_and_malformed_inputs_do_not_trigger_ip_ban()
    {
        var client = NewClient();
        var child = await _fixture.SeedChildAsync("1234");
        var time = new FakeTimeProvider();
        var service = CreateService(time);

        // 15 malformed requests from the same IP: audited, but must NOT trigger an IP ban (M5).
        for (var i = 0; i < Constants.IpBan.FailureThreshold + 5; i++)
        {
            var invalid = await service.LoginAsync("BAD", "12", client);
            invalid.Should().BeOfType<ChildLoginResult.ValidationFailed>();
        }

        // Valid login from that same IP still succeeds immediately.
        (await service.LoginAsync(child.AccountId, "1234", client))
            .Should().BeOfType<ChildLoginResult.Success>();

        // Trigger a first 1-day IP ban with 10 format-valid failures.
        for (var i = 0; i < Constants.IpBan.FailureThreshold; i++)
            await service.LoginAsync("ZZZZZ", "0000", client);

        (await service.LoginAsync(child.AccountId, "1234", client))
            .Should().BeOfType<ChildLoginResult.IpBanned>()
            .Which.BannedUntil.Should().Be(time.GetUtcNow().AddDays(Constants.IpBan.FirstBanDays));

        // Advance past the 1-day ban PLUS the 30-day quiet decay window (M5).
        time.Advance(TimeSpan.FromDays(Constants.IpBan.FirstBanDays + Constants.IpBan.BanDecayDays + 1));

        // Trigger another ban: BanCount must decay back to tier 1 (1 day), not tier 2 (7 days).
        for (var i = 0; i < Constants.IpBan.FailureThreshold; i++)
            await service.LoginAsync("ZZZZZ", "0000", client);

        (await service.LoginAsync(child.AccountId, "1234", client))
            .Should().BeOfType<ChildLoginResult.IpBanned>()
            .Which.BannedUntil.Should().Be(time.GetUtcNow().AddDays(Constants.IpBan.FirstBanDays));
    }

    [Fact]
    public async Task Timed_lock_expires_and_allows_login_again()
    {
        var client = NewClient();
        var child = await _fixture.SeedChildAsync("1234");
        var time = new FakeTimeProvider();
        var service = CreateService(time);

        for (var i = 0; i < Constants.Lockout.MaxFailedAttemptsPerLockout; i++)
            await service.LoginAsync(child.AccountId, "0000", client);

        time.Advance(TimeSpan.FromMinutes(Constants.Lockout.FirstLockoutMinutes + 1));

        var result = await service.LoginAsync(child.AccountId, "1234", client);
        result.Should().BeOfType<ChildLoginResult.Success>();
    }

    [Fact]
    public async Task Ip_ban_after_threshold_failures_returns_banned()
    {
        var client = NewClient();
        var child = await _fixture.SeedChildAsync("1234");
        var time = new FakeTimeProvider();
        var service = CreateService(time);

        // 10 failures from one IP within the window triggers the ban (NFR-4)
        for (var i = 0; i < Constants.IpBan.FailureThreshold; i++)
            await service.LoginAsync(child.AccountId, "0000", client);

        var result = await service.LoginAsync(child.AccountId, "1234", client);

        result.Should().BeOfType<ChildLoginResult.IpBanned>()
            .Which.BannedUntil.Should().Be(time.GetUtcNow().AddDays(Constants.IpBan.FirstBanDays));
    }

    [Fact]
    public async Task Manual_parent_lock_is_not_downgraded_by_failed_login_attempts()
    {
        var client = NewClient();
        var child = await _fixture.SeedChildAsync("1234");

        // Parent locks manually: LockedUntil = MaxValue, counter stays 0.
        await using (var setupDb = _fixture.CreateContext())
        {
            var entity = await setupDb.Children.SingleAsync(c => c.Id == child.Id);
            entity.LockedUntil = DateTimeOffset.MaxValue;
            entity.UnsuccessfulLoginAttempts = 0;
            await setupDb.SaveChangesAsync();
        }

        var time = new FakeTimeProvider();
        var service = CreateService(time);

        // 3 failures reach tier 1 (5 min); 6 reach tier 2 (15 min) — neither may downgrade MaxValue (C2).
        for (var i = 0; i < Constants.Lockout.MaxFailedAttemptsPerLockout * 2; i++)
        {
            var attempt = await service.LoginAsync(child.AccountId, "0000", client);
            attempt.Should().BeOfType<ChildLoginResult.PermanentlyLocked>();
        }

        // Advance well past the 15-minute timed tier and try the CORRECT PIN.
        time.Advance(TimeSpan.FromMinutes(Constants.Lockout.SecondLockoutMinutes + 10));
        var afterWait = await service.LoginAsync(child.AccountId, "1234", client);
        afterWait.Should().BeOfType<ChildLoginResult.PermanentlyLocked>();

        await using var verifyDb = _fixture.CreateContext();
        var reloaded = await verifyDb.Children.SingleAsync(c => c.Id == child.Id);
        reloaded.IsPermanentlyLocked.Should().BeTrue();
    }

    [Fact]
    public async Task Saturated_failure_counter_does_not_wrap_or_downgrade_permanent_lock()
    {
        var child = await _fixture.SeedChildAsync("1234");

        await using (var setupDb = _fixture.CreateContext())
        {
            var entity = await setupDb.Children.SingleAsync(c => c.Id == child.Id);
            entity.LockedUntil = null;
            entity.UnsuccessfulLoginAttempts = byte.MaxValue - 1;
            await setupDb.SaveChangesAsync();
        }

        var time = new FakeTimeProvider();
        var service = CreateService(time);

        // First wrong attempt reaches byte.MaxValue and locks permanently; subsequent
        // attempts remain frozen at byte.MaxValue without wrapping to 0.
        var first = await service.LoginAsync(child.AccountId, "0000", NewClient());
        first.Should().BeOfType<ChildLoginResult.InvalidCredentials>();

        for (var i = 0; i < 6; i++)
        {
            var res = await service.LoginAsync(child.AccountId, "0000", NewClient());
            res.Should().BeOfType<ChildLoginResult.PermanentlyLocked>();
        }

        await using var verifyDb = _fixture.CreateContext();
        var reloaded = await verifyDb.Children.SingleAsync(c => c.Id == child.Id);
        reloaded.UnsuccessfulLoginAttempts.Should().Be(byte.MaxValue);
        reloaded.IsPermanentlyLocked.Should().BeTrue();
    }

    private sealed class StubTokenIssuer : IChildTokenIssuer
    {
        public ChildToken Issue(Guid childId, Guid householdId, Guid securityStamp) =>
            new("stub-token", DateTimeOffset.UtcNow.AddDays(Constants.Child.TokenLifetimeDays));
    }
}
