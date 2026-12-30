using FluentAssertions;
using PocketMoney.Application;
using PocketMoney.Domain.Entities;
using PocketMoney.Global;
using Xunit;

namespace PocketMoney.Application.Test;

/// <summary>
/// Unit tests for <see cref="ChildAuthService.ApplyLockoutLadder"/> (C2, M4).
/// </summary>
public class LockoutLadderTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 16, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Standard_ladder_progresses_5m_15m_permanent_after_each_timed_lock_expires()
    {
        var child = new Child();
        var t0 = Now;

        for (var i = 0; i < 3; i++)
            ChildAuthService.ApplyLockoutLadder(child, t0);
        child.UnsuccessfulLoginAttempts.Should().Be(3);
        child.LockedUntil.Should().Be(t0.AddMinutes(Constants.Lockout.FirstLockoutMinutes));

        // Advance past the 5-minute lock so tier 2 can be reached (M4).
        var t1 = t0.AddMinutes(Constants.Lockout.FirstLockoutMinutes + 1);
        for (var i = 0; i < 3; i++)
            ChildAuthService.ApplyLockoutLadder(child, t1);
        child.UnsuccessfulLoginAttempts.Should().Be(6);
        child.LockedUntil.Should().Be(t1.AddMinutes(Constants.Lockout.SecondLockoutMinutes));

        // Advance past the 15-minute lock so tier 3 (permanent) can be reached (M4).
        var t2 = t1.AddMinutes(Constants.Lockout.SecondLockoutMinutes + 1);
        for (var i = 0; i < 3; i++)
            ChildAuthService.ApplyLockoutLadder(child, t2);
        child.UnsuccessfulLoginAttempts.Should().Be(9);
        child.IsPermanentlyLocked.Should().BeTrue("9 cumulative failures across expired tiers lock the child permanently");
    }

    [Fact]
    public void Attempts_during_active_timed_lock_do_not_advance_counter_or_escalate_tier()
    {
        var child = new Child();
        for (var i = 0; i < 3; i++)
            ChildAuthService.ApplyLockoutLadder(child, Now);

        var firstTierExpiry = Now.AddMinutes(Constants.Lockout.FirstLockoutMinutes);

        // Hammer 20 times while the 5-minute lock is still active (M4).
        for (var i = 0; i < 20; i++)
            ChildAuthService.ApplyLockoutLadder(child, Now.AddMinutes(2));

        child.UnsuccessfulLoginAttempts.Should().Be(3,
            "attempts against an already-locked account must not advance the lockout ladder");
        child.LockedUntil.Should().Be(firstTierExpiry);
        child.IsPermanentlyLocked.Should().BeFalse();
    }

    [Fact]
    public void Manual_parent_lock_is_never_shortened_or_incremented_by_failure_tiers()
    {
        // Parent manual lock sets LockedUntil = MaxValue without touching the failure counter.
        var child = new Child
        {
            LockedUntil = DateTimeOffset.MaxValue,
            UnsuccessfulLoginAttempts = 0,
        };

        for (var attempt = 1; attempt <= Constants.Lockout.PermanentLockThreshold; attempt++)
        {
            ChildAuthService.ApplyLockoutLadder(child, Now);

            child.IsPermanentlyLocked.Should().BeTrue(
                "attempt #{0} must not downgrade a parent's manual permanent lock", attempt);
            child.LockedUntil.Should().Be(DateTimeOffset.MaxValue);
            child.UnsuccessfulLoginAttempts.Should().Be(0);
        }
    }

    [Fact]
    public void Failure_counter_saturates_at_byte_max_without_wrapping_when_unlocked()
    {
        var child = new Child
        {
            LockedUntil = null,
            UnsuccessfulLoginAttempts = byte.MaxValue - 1,
        };

        ChildAuthService.ApplyLockoutLadder(child, Now);
        child.UnsuccessfulLoginAttempts.Should().Be(byte.MaxValue);
        child.IsPermanentlyLocked.Should().BeTrue();

        // Subsequent attempts stay frozen at byte.MaxValue + permanent lock without wrapping to 0.
        for (var i = 0; i < 20; i++)
            ChildAuthService.ApplyLockoutLadder(child, Now);

        child.UnsuccessfulLoginAttempts.Should().Be(byte.MaxValue,
            "the byte counter must saturate instead of wrapping back to 0");
        child.IsPermanentlyLocked.Should().BeTrue(
            "a saturated counter must never replay tier 1 and overwrite a permanent lock");
    }
}
