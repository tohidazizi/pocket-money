using Microsoft.EntityFrameworkCore;
using Npgsql;
using PocketMoney.Application.Contract;
using PocketMoney.Domain.Entities;
using PocketMoney.Global;
using PocketMoney.Persistence.Data;

namespace PocketMoney.Application;

/// <summary>
/// Child login (FR-C1) implementing SDS §3.3: attempt audit, IP ban ladder,
/// child lockout ladder, and 365-day token issue.
///
/// Security invariants (SDS §3.3, API Spec §2.1, code review v01.1.0 C2/M4/M5):
/// - Every attempt (valid, wrong PIN, unknown account, malformed, or against an
///   already-locked account) is recorded in <c>login_attempts</c>.
/// - Format-invalid inputs are audited without burning the shared-NAT IP ban
///   budget (M5).
/// - Attempts against an already-locked account still count toward the IP ban
///   so hammering triggers a ban, but do NOT advance the child's lockout ladder
///   while the lock is active (M4).
/// - Lock state is checked BEFORE PIN verification (API Spec §2.1) so a locked
///   account leaks no PIN-correctness signal, while unknown accounts run a
///   dummy PBKDF2 verification to equalize 401 response timing (M4).
/// </summary>
public sealed class ChildAuthService : IChildAuthService
{
    private static readonly string DummyPinHash = PinHasher.Hash("0000");

    private readonly PocketMoneyDbContext _db;
    private readonly IChildTokenIssuer _tokenIssuer;
    private readonly TimeProvider _time;

    public ChildAuthService(PocketMoneyDbContext db, IChildTokenIssuer tokenIssuer, TimeProvider time)
    {
        _db = db;
        _tokenIssuer = tokenIssuer;
        _time = time;
    }

    public async Task<ChildLoginResult> LoginAsync(string? accountId, string? pin, ClientInfo clientInfo, CancellationToken ct = default)
    {
        var now = _time.GetUtcNow();

        // Layer 1 (SDS §10): active IP ban short-circuits everything.
        var activeBan = await _db.IpBans
            .FirstOrDefaultAsync(b => b.IpAddress == clientInfo.IpAddress && b.BannedUntil > now, ct);
        if (activeBan is not null)
            return new ChildLoginResult.IpBanned(activeBan.BannedUntil);

        // SDS §9.2: trim inputs; accountId normalized to uppercase before lookup.
        // The RAW (pre-normalization) value is captured for audit: SDS §3.3
        // stores accountId verbatim, even if invalid.
        var rawAccountId = accountId?.Trim() ?? string.Empty;
        accountId = rawAccountId.ToUpperInvariant();
        pin = pin?.Trim();

        var formatValid = Base31Generator.IsValid(accountId)
            && pin is not null && pin.Length == 4 && pin.All(char.IsDigit);

        if (!formatValid)
        {
            // Invalid input is audited (SDS §3.3) without burning the shared IP-ban budget (M5).
            await HandleFailedLoginAsync(rawAccountId, clientInfo, child: null, now, countTowardIpBan: false, ct);
            return new ChildLoginResult.ValidationFailed("accountId must be a 5-character Base-31 code and pin must be exactly 4 digits.");
        }

        var child = await _db.Children.FirstOrDefaultAsync(c => c.AccountId == accountId, ct);
        if (child is null)
        {
            // Equalize CPU work with real PIN verification so timing cannot distinguish
            // unknown Base-31 Account IDs from wrong PINs (M4).
            _ = PinHasher.Verify(pin!, DummyPinHash);
            await HandleFailedLoginAsync(accountId!, clientInfo, child: null, now, countTowardIpBan: true, ct);
            return new ChildLoginResult.InvalidCredentials();
        }

        // Lock state BEFORE PIN verification — "a correct PIN would still fail
        // until the tier expires" (API Spec §2.1), and no PIN-correctness
        // signal may leak from a locked account. Attempts during an active lock
        // are audited and count toward the IP ban, without advancing the child
        // lockout tier (M4).
        if (child.IsPermanentlyLocked)
        {
            await HandleFailedLoginAsync(accountId!, clientInfo, child, now, countTowardIpBan: true, ct);
            return new ChildLoginResult.PermanentlyLocked();
        }
        if (child.LockedUntil is { } lockedUntil && lockedUntil > now)
        {
            await HandleFailedLoginAsync(accountId!, clientInfo, child, now, countTowardIpBan: true, ct);
            return new ChildLoginResult.Locked(lockedUntil);
        }

        if (!PinHasher.Verify(pin!, child.PinHash))
        {
            await HandleFailedLoginAsync(accountId!, clientInfo, child, now, countTowardIpBan: true, ct);
            return new ChildLoginResult.InvalidCredentials();
        }

        // Success: audited, counter reset (SDS §2.1 Lockout), token issued.
        _db.LoginAttempts.Add(new LoginAttempt
        {
            AccountId = accountId!,
            IpAddress = clientInfo.IpAddress,
            HttpRequestInfo = clientInfo.HttpRequestInfo,
            IsSuccessful = true,
            CreatedAt = now,
        });
        child.UnsuccessfulLoginAttempts = 0;
        child.LockedUntil = null;
        var token = _tokenIssuer.Issue(child.Id, child.HouseholdId, child.SecurityStamp);
        await _db.SaveChangesAsync(ct);

        return new ChildLoginResult.Success(token.Token, token.ExpiresAt, child.Id, child.AccountId, child.DisplayName);
    }

    /// <summary>SDS §3.3: audit + IP ban ladder + child lockout ladder.</summary>
    private async Task HandleFailedLoginAsync(
        string accountId,
        ClientInfo clientInfo,
        Child? child,
        DateTimeOffset now,
        bool countTowardIpBan,
        CancellationToken ct)
    {
        // 1. Log attempt (accountId stored verbatim, even if invalid — audit requirement).
        _db.LoginAttempts.Add(new LoginAttempt
        {
            AccountId = accountId,
            IpAddress = clientInfo.IpAddress,
            HttpRequestInfo = clientInfo.HttpRequestInfo,
            IsSuccessful = false,
            CreatedAt = now,
        });

        // 2. Check IP Ban threshold (NFR-4) for format-valid failures.
        if (countTowardIpBan)
        {
            var windowStart = now.AddHours(-Constants.IpBan.FailureWindowHours);
            var priorValidIpFailures = await _db.LoginAttempts
                .Where(l => l.IpAddress == clientInfo.IpAddress && !l.IsSuccessful && l.CreatedAt >= windowStart)
                .ToListAsync(ct);

            var validWindowFailures = priorValidIpFailures.Count(l => Base31Generator.IsValid(l.AccountId));

            if (validWindowFailures + 1 >= Constants.IpBan.FailureThreshold)
            {
                var existingBan = await _db.IpBans.FirstOrDefaultAsync(b => b.IpAddress == clientInfo.IpAddress, ct);

                // M5: decay BanCount back to 0 if the IP has remained clean for BanDecayDays
                // since its previous ban expired.
                var decayedPriorCount = existingBan is not null
                    && existingBan.BannedUntil.AddDays(Constants.IpBan.BanDecayDays) > now
                    ? existingBan.BanCount
                    : 0;
                var banCount = decayedPriorCount + 1;

                var bannedUntil = banCount switch
                {
                    1 => now.AddDays(Constants.IpBan.FirstBanDays),
                    2 => now.AddDays(Constants.IpBan.SecondBanDays),
                    _ => now.AddDays(Constants.IpBan.ThirdBanDays),
                };

                if (existingBan is not null)
                {
                    existingBan.BanCount = banCount;
                    existingBan.BannedUntil = bannedUntil;
                    existingBan.UpdatedAt = now;
                }
                else
                {
                    _db.IpBans.Add(new IpBan
                    {
                        IpAddress = clientInfo.IpAddress,
                        BanCount = banCount,
                        BannedUntil = bannedUntil,
                        CreatedAt = now,
                    });
                }
            }
        }

        // 3. Child-specific lockout ladder (NFR-4): 3 → 5 min, 6 → 15 min, 9 → permanent.
        if (child is not null)
            ApplyLockoutLadder(child, now);

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // L2: A concurrent failed attempt from the same IP inserted the IpBan
            // row first. Detach our duplicate Added IpBan so the LoginAttempt audit
            // row and Child ladder state still persist without a 500.
            foreach (var entry in _db.ChangeTracker.Entries<IpBan>()
                         .Where(e => e.State == EntityState.Added).ToList())
            {
                entry.State = EntityState.Detached;
            }

            await _db.SaveChangesAsync(ct);
        }
    }

    /// <summary>
    /// Advances the child lockout ladder by one failure when the account is NOT
    /// currently locked.
    ///
    /// C2 + M4 (code review v01.1.0) invariants:
    /// * While any lock is active (permanent/manual lock or unexpired timed tier),
    ///   the failure counter and lock timestamp are frozen (M4) — rapid hammering
    ///   during a 5-minute lock cannot escalate to a permanent lock, and a manual
    ///   lock is never shortened (C2).
    /// * The ladder only ever extends a lock (<c>newLockedUntil &gt; current</c>),
    ///   and the counter saturates at <see cref="byte.MaxValue"/> instead of wrapping.
    /// </summary>
    internal static void ApplyLockoutLadder(Child child, DateTimeOffset now)
    {
        if (ChildService.IsLocked(child, now))
            return;

        if (child.UnsuccessfulLoginAttempts < byte.MaxValue)
            child.UnsuccessfulLoginAttempts++;

        var failures = child.UnsuccessfulLoginAttempts;
        DateTimeOffset? tier = failures switch
        {
            >= Constants.Lockout.PermanentLockThreshold => DateTimeOffset.MaxValue,
            Constants.Lockout.MaxFailedAttemptsPerLockout * 2 => now.AddMinutes(Constants.Lockout.SecondLockoutMinutes),
            Constants.Lockout.MaxFailedAttemptsPerLockout => now.AddMinutes(Constants.Lockout.FirstLockoutMinutes),
            _ => null,
        };

        if (tier is { } newLockedUntil && (child.LockedUntil is not { } current || newLockedUntil > current))
            child.LockedUntil = newLockedUntil;
    }
}
