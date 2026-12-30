using System.Collections.Concurrent;
using PocketMoney.Application.Contract;
using PocketMoney.Global;

namespace PocketMoney.Application;

/// <summary>
/// Thread-safe per-parent attempt limiter for Parent Lock PIN verification (M9).
/// Enforces a timed cooldown after <see cref="Constants.Parent.MaxPinVerifyAttempts"/>
/// consecutive wrong PIN attempts without mutating database rows or polluting
/// <c>audit_logs</c>.
/// </summary>
public sealed class ParentPinAttemptLimiter : IParentPinAttemptLimiter
{
    private sealed record AttemptState(int Failures, DateTimeOffset? LockedUntil);

    private readonly ConcurrentDictionary<string, AttemptState> _states = new(StringComparer.Ordinal);

    public DateTimeOffset? GetLockedUntil(string parentUid, DateTimeOffset now)
    {
        if (!_states.TryGetValue(parentUid, out var state))
            return null;

        if (state.LockedUntil is { } until)
        {
            if (until > now)
                return until;

            // Cooldown elapsed — clear stale state so the parent gets a fresh window.
            _states.TryRemove(new KeyValuePair<string, AttemptState>(parentUid, state));
        }

        return null;
    }

    public DateTimeOffset? RecordFailure(string parentUid, DateTimeOffset now)
    {
        var updated = _states.AddOrUpdate(
            parentUid,
            _ => BuildNextState(0, null, now),
            (_, current) =>
            {
                if (current.LockedUntil is { } existing && existing > now)
                    return current;

                // If a previous cooldown already expired, restart failure counting from 0.
                var baseFailures = current.LockedUntil is not null ? 0 : current.Failures;
                return BuildNextState(baseFailures, null, now);
            });

        return updated.LockedUntil is { } until && until > now ? until : null;
    }

    public void Reset(string parentUid) => _states.TryRemove(parentUid, out _);

    private static AttemptState BuildNextState(int priorFailures, DateTimeOffset? priorLock, DateTimeOffset now)
    {
        var failures = priorFailures + 1;
        if (failures >= Constants.Parent.MaxPinVerifyAttempts)
        {
            return new AttemptState(
                failures,
                now.AddMinutes(Constants.Parent.PinVerifyCooldownMinutes));
        }

        return new AttemptState(failures, priorLock);
    }
}
