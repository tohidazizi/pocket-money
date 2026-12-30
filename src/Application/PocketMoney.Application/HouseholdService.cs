using Microsoft.EntityFrameworkCore;
using PocketMoney.Application.Contract;
using PocketMoney.Application.Model.Common;
using PocketMoney.Application.Model.Households;
using PocketMoney.Domain.Entities;
using PocketMoney.Global;
using PocketMoney.Persistence.Data;

namespace PocketMoney.Application;

/// <summary>
/// Household operations (API Spec §3, §4.1, SDS §7.1.2).
///
/// <see cref="GetOrCreateAsync"/> doubles as Auto-Registration: a household
/// has no creation endpoint — the first Firebase sign-in creates it, and an
/// invited parent's first sign-in joins the inviting household.
/// </summary>
public sealed class HouseholdService(
    PocketMoneyDbContext db,
    IAuditService audit,
    TimeProvider time,
    IParentPinAttemptLimiter? pinAttemptLimiter = null) : IHouseholdService
{
    private readonly IParentPinAttemptLimiter _pinLimiter = pinAttemptLimiter ?? new ParentPinAttemptLimiter();
    public async Task<GetHouseholdResult> GetOrCreateAsync(
        string firebaseUid, string? email, bool emailVerified, string ipAddress, CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        var parent = await db.Parents.FirstOrDefaultAsync(p => p.Id == firebaseUid, ct);

        if (parent is null)
        {
            var invitation = await FindPendingInvitationAsync(email, now, ct);

            // C1 (code review v01.1.0): an invitation is a grant of full parent
            // rights, so it is honoured ONLY for a Firebase-verified email.
            // An unverified caller whose address matches a pending invitation
            // is refused WITHOUT creating anything: auto-creating a household
            // would trap the legitimate invitee forever (one parent, one
            // household, ever — SDS §2.4).
            if (invitation is not null && !emailVerified)
                return new GetHouseholdResult.EmailNotVerified();

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            try
            {
                parent = await AutoRegisterAsync(firebaseUid, email, invitation, now, ipAddress, ct);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            catch (DbUpdateException)
            {
                // Concurrent auto-registration for the same Firebase UID: the
                // PK on parents.id rejects the second insert. Rollback, reload, and serve.
                await tx.RollbackAsync(CancellationToken.None);
                db.ChangeTracker.Clear();
                parent = await db.Parents.FirstAsync(p => p.Id == firebaseUid, ct);
            }
        }

        return new GetHouseholdResult.Ok(await BuildResponseAsync(parent.HouseholdId, firebaseUid, now, ct));
    }

    /// <summary>
    /// Oldest pending, unexpired invitation addressed to <paramref name="email"/>.
    /// Exact, case-insensitive equality — never a LIKE/ILIKE pattern, so `_`
    /// and `%` (legal in email local parts) cannot act as wildcards (C1).
    /// Invitation emails are stored trimmed + lowercased (InvitationService);
    /// lower() on the column keeps legacy mixed-case rows matching.
    /// </summary>
    private async Task<HouseholdInvitation?> FindPendingInvitationAsync(
        string? email, DateTimeOffset now, CancellationToken ct)
    {
        var normalized = email?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(normalized))
            return null;

        return await db.HouseholdInvitations
            .Where(i => !i.IsAccepted && i.ExpiresAt > now)
            .Where(i => i.InvitedEmail.ToLower() == normalized)
            .OrderBy(i => i.CreatedAt)
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>
    /// SDS §7.1.2 Auto-Registration:
    /// first parent → new household (owner); invited parent (verified email
    /// matches a pending invitation — checked by the caller) → joins the
    /// inviting household while it still has a free parent slot.
    /// </summary>
    private async Task<Parent> AutoRegisterAsync(
        string firebaseUid, string? email, HouseholdInvitation? invitation,
        DateTimeOffset now, string ipAddress, CancellationToken ct)
    {
        Household? invitedHousehold = null;

        if (invitation is not null)
        {
            // L2: Lock the inviting household row and re-check acceptance + parent cap
            // inside the transaction so concurrent auto-joins cannot exceed MaxParents.
            var lockedHousehold = await db.Households
                .FromSqlRaw("SELECT * FROM households WHERE id = {0} FOR UPDATE", invitation.HouseholdId)
                .SingleOrDefaultAsync(ct);

            await db.Entry(invitation).ReloadAsync(ct);
            if (lockedHousehold is not null && !invitation.IsAccepted && invitation.ExpiresAt > now)
            {
                var parentCount = await db.Parents.CountAsync(p => p.HouseholdId == invitation.HouseholdId, ct);
                if (parentCount < Constants.MaxParentsPerHousehold)
                {
                    invitation.IsAccepted = true;
                    invitedHousehold = lockedHousehold;
                }
            }
        }

        var household = invitedHousehold ?? new Household();
        if (invitedHousehold is null)
            db.Households.Add(household);

        var parent = new Parent
        {
            Id = firebaseUid,
            HouseholdId = household.Id,
            Email = email ?? string.Empty,
            CreatedAt = now,
        };
        db.Parents.Add(parent);

        if (invitedHousehold is not null)
            audit.Log(household.Id, firebaseUid, ActorType.Parent, AuditEventType.ParentJoined, ipAddress: ipAddress);

        return parent;
    }

    public async Task<UpdateSettingsResult> UpdateSettingsAsync(
        string firebaseUid, string? displayName, string? defaultCurrencyKey,
        string ipAddress, CancellationToken ct = default)
    {
        var parent = await db.Parents.FirstOrDefaultAsync(p => p.Id == firebaseUid, ct);
        if (parent is null)
            return new UpdateSettingsResult.ParentUnknown();

        displayName = displayName?.Trim();
        if (!string.IsNullOrEmpty(displayName) &&
            (displayName.Length > Constants.Household.DisplayNameMaxLength || !InputValidation.IsValidDisplayName(displayName)))
        {
            return new UpdateSettingsResult.ValidationFailed(
                $"displayName must be ≤ {Constants.Household.DisplayNameMaxLength} characters (letters, digits, space, -, ', .).");
        }

        defaultCurrencyKey = defaultCurrencyKey?.Trim();
        var currency = CurrencyType.Parse(defaultCurrencyKey ?? string.Empty);
        if (currency is null)
        {
            return new UpdateSettingsResult.ValidationFailed(
                "defaultCurrencyKey must be a supported currency key.");
        }

        var household = await db.Households.FirstAsync(h => h.Id == parent.HouseholdId, ct);
        household.DisplayName = string.IsNullOrEmpty(displayName) ? null : displayName;
        household.DefaultCurrencyKey = currency.Key;

        audit.Log(household.Id, firebaseUid, ActorType.Parent,
            AuditEventType.HouseholdSettingsUpdated,
            new { household.DisplayName, household.DefaultCurrencyKey }, ipAddress);

        await db.SaveChangesAsync(ct);
        return new UpdateSettingsResult.Ok(await BuildResponseAsync(household.Id, firebaseUid, time.GetUtcNow(), ct));
    }

    public async Task<DeleteHouseholdResult> DeleteAsync(
        string firebaseUid, string ipAddress, CancellationToken ct = default)
    {
        var parent = await db.Parents.AsNoTracking().FirstOrDefaultAsync(p => p.Id == firebaseUid, ct);
        if (parent is null)
            return new DeleteHouseholdResult.ParentUnknown();

        var householdId = parent.HouseholdId;

        // Owner = earliest Parent.CreatedAt in the household (SDS §2.3, API Spec §3.4).
        var ownerId = await db.Parents
            .Where(p => p.HouseholdId == householdId)
            .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)
            .Select(p => p.Id)
            .FirstOrDefaultAsync(ct);
        if (ownerId is null)
            return new DeleteHouseholdResult.ParentUnknown();
        if (ownerId != firebaseUid)
            return new DeleteHouseholdResult.OwnerOnly();

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // Audit row has no FK to households, so it survives the deletion
        // (FR-P1: audit_logs persist). Saved inside the explicit transaction
        // so the audit entry and physical subtree deletion commit atomically (C4).
        audit.Log(householdId, firebaseUid, ActorType.Parent, AuditEventType.HouseholdDeleted, ipAddress: ipAddress);
        await db.SaveChangesAsync(ct);

        // Physical deletion of the tenant subtree in explicit FK-safe order
        // (SDS §10, C4): children.creator_id -> parents and invitations ->
        // parents are ON DELETE RESTRICT, so dependents must be removed
        // before parents and the household row.
        await db.Transactions.Where(t => t.HouseholdId == householdId).ExecuteDeleteAsync(ct);
        await db.Children.Where(c => c.HouseholdId == householdId).ExecuteDeleteAsync(ct);
        await db.HouseholdInvitations.Where(i => i.HouseholdId == householdId).ExecuteDeleteAsync(ct);
        await db.Parents.Where(p => p.HouseholdId == householdId).ExecuteDeleteAsync(ct);
        await db.Households.Where(h => h.Id == householdId).ExecuteDeleteAsync(ct);

        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();

        return new DeleteHouseholdResult.Deleted();
    }

    public async Task<SetParentPinResult> SetMyPinAsync(
        string firebaseUid, string? currentPin, string? newPin,
        string ipAddress, CancellationToken ct = default)
    {
        var parent = await db.Parents.FirstOrDefaultAsync(p => p.Id == firebaseUid, ct);
        if (parent is null)
            return new SetParentPinResult.ParentUnknown();

        newPin = newPin?.Trim();
        currentPin = currentPin?.Trim();
        var hasPin = parent.ParentPinHash.Length > 0;

        if (!InputValidation.IsValidPin(newPin))
            return new SetParentPinResult.ValidationFailed("newPin must be exactly 4 digits.");

        // API Spec §4.1: currentPin absent on first-time set; supplied with
        // hasPin=false (or omitted with hasPin=true) is a 400.
        if (!hasPin && !string.IsNullOrEmpty(currentPin))
            return new SetParentPinResult.ValidationFailed("currentPin must be omitted on the first-time PIN set.");

        if (hasPin && string.IsNullOrEmpty(currentPin))
            return new SetParentPinResult.ValidationFailed("currentPin is required when a PIN is already set.");

        if (hasPin && !PinHasher.Verify(currentPin!, parent.ParentPinHash))
            return new SetParentPinResult.InvalidCredentials();

        parent.ParentPinHash = PinHasher.Hash(newPin!);
        audit.Log(parent.HouseholdId, firebaseUid, ActorType.Parent, AuditEventType.ParentPinChanged, ipAddress: ipAddress);
        await db.SaveChangesAsync(ct);
        _pinLimiter.Reset(firebaseUid);

        return new SetParentPinResult.Ok();
    }

    public async Task<VerifyParentPinResult> VerifyMyPinAsync(
        string firebaseUid, string? pin, string ipAddress, CancellationToken ct = default)
    {
        var parent = await db.Parents.AsNoTracking().FirstOrDefaultAsync(p => p.Id == firebaseUid, ct);
        if (parent is null)
            return new VerifyParentPinResult.ParentUnknown();

        var now = time.GetUtcNow();
        if (_pinLimiter.GetLockedUntil(firebaseUid, now) is { } activeLock)
            return new VerifyParentPinResult.Locked(activeLock);

        pin = pin?.Trim();
        if (!InputValidation.IsValidPin(pin))
            return new VerifyParentPinResult.ValidationFailed("pin must be exactly 4 digits.");

        if (parent.ParentPinHash.Length == 0)
            return new VerifyParentPinResult.PinNotSet();

        if (!PinHasher.Verify(pin!, parent.ParentPinHash))
        {
            if (_pinLimiter.RecordFailure(firebaseUid, now) is { } lockedUntil)
                return new VerifyParentPinResult.Locked(lockedUntil);

            return new VerifyParentPinResult.InvalidCredentials();
        }

        _pinLimiter.Reset(firebaseUid);
        return new VerifyParentPinResult.Ok();
    }

    // ------------------------------------------------------------------

    /// <summary>Assembles the GET /household payload (API Spec §3.2 shape).</summary>
    internal async Task<HouseholdResponse> BuildResponseAsync(
        Guid householdId, string callerUid, DateTimeOffset now, CancellationToken ct)
    {
        var household = await db.Households.FirstAsync(h => h.Id == householdId, ct);

        var parents = await db.Parents
            .Where(p => p.HouseholdId == householdId)
            .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)
            .ToListAsync(ct);

        // Owner = earliest Parent.CreatedAt (SDS §2.3); L8 guard against concurrent delete.
        var ownerId = parents.Count > 0 ? parents[0].Id : callerUid;

        var pendingInvitations = await db.HouseholdInvitations
            .Where(i => i.HouseholdId == householdId && !i.IsAccepted && i.ExpiresAt > now)
            .OrderBy(i => i.CreatedAt)
            .Select(i => new PendingInvitationDto(i.Id, i.InvitedEmail, i.ExpiresAt))
            .ToListAsync(ct);

        var children = await db.Children
            .Where(c => c.HouseholdId == householdId)
            .OrderBy(c => c.CreatedAt)
            .ToListAsync(ct);

        var fallbackCurrency = CurrencyType.Parse(CurrencyType.PointKey)!;
        var defaultCurrency = CurrencyType.Parse(household.DefaultCurrencyKey) ?? fallbackCurrency;

        return new HouseholdResponse(
            household.Id,
            household.DisplayName,
            CurrencyDto.From(defaultCurrency),
            Constants.MaxParentsPerHousehold,
            pendingInvitations,
            household.CreatedAt,
            parents.Select(p => new ParentDto(p.Id, p.DisplayName, p.Id == ownerId, p.ParentPinHash.Length > 0)).ToList(),
            children.Select(c =>
            {
                var timedLock = c.LockedUntil is { } until && !c.IsPermanentlyLocked && until > now;
                var childCurrency = CurrencyType.Parse(c.CurrencyKey) ?? fallbackCurrency;
                return new ChildSummaryDto(
                    c.Id, c.AccountId, c.DisplayName,
                    CurrencyDto.From(childCurrency),
                    c.CurrentBalance,
                    Locked: c.IsPermanentlyLocked || timedLock,
                    LockedUntil: timedLock ? c.LockedUntil : null);
            }).ToList());
    }
}
