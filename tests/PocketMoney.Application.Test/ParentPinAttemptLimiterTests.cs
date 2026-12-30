using FluentAssertions;
using PocketMoney.Application;
using PocketMoney.Global;
using Xunit;

namespace PocketMoney.Application.Test;

/// <summary>
/// Unit tests for <see cref="ParentPinAttemptLimiter"/> (code review v01.1.0 M9).
/// </summary>
public class ParentPinAttemptLimiterTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Reaching_max_attempts_triggers_cooldown_per_parent_without_affecting_other_parents()
    {
        var limiter = new ParentPinAttemptLimiter();

        for (var i = 1; i < Constants.Parent.MaxPinVerifyAttempts; i++)
        {
            limiter.RecordFailure("parent-a", T0).Should().BeNull();
        }

        var lockedUntil = limiter.RecordFailure("parent-a", T0);
        lockedUntil.Should().Be(T0.AddMinutes(Constants.Parent.PinVerifyCooldownMinutes));
        limiter.GetLockedUntil("parent-a", T0.AddMinutes(1)).Should().Be(lockedUntil);
        limiter.GetLockedUntil("parent-b", T0).Should().BeNull("cooldowns are scoped per parent UID");
    }

    [Fact]
    public void Cooldown_expires_after_configured_minutes_and_starts_a_fresh_window()
    {
        var limiter = new ParentPinAttemptLimiter();
        for (var i = 0; i < Constants.Parent.MaxPinVerifyAttempts; i++)
            limiter.RecordFailure("parent-a", T0);

        var afterCooldown = T0.AddMinutes(Constants.Parent.PinVerifyCooldownMinutes + 1);
        limiter.GetLockedUntil("parent-a", afterCooldown).Should().BeNull();

        // A single new failure after cooldown does not immediately re-lock.
        limiter.RecordFailure("parent-a", afterCooldown).Should().BeNull();
    }

    [Fact]
    public void Reset_clears_accumulated_failures_and_active_cooldown()
    {
        var limiter = new ParentPinAttemptLimiter();
        for (var i = 0; i < Constants.Parent.MaxPinVerifyAttempts; i++)
            limiter.RecordFailure("parent-a", T0);

        limiter.Reset("parent-a");

        limiter.GetLockedUntil("parent-a", T0).Should().BeNull();
        limiter.RecordFailure("parent-a", T0).Should().BeNull();
    }
}
