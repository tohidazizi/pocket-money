using FluentAssertions;
using PocketMoney.Application;
using PocketMoney.Domain.Entities;
using PocketMoney.Global;
using Xunit;

namespace PocketMoney.Application.Test;

/// <summary>
/// Unit tests for <see cref="ChildAuthService.ApplyLockoutLadder"/> (C2).
/// </summary>
public class LockoutLadderTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 16, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Standard_ladder_progresses_5m_15m_permanent()
    {
        var child = new Child();

        for (var i = 0; i < 3; i++)
            ChildAuthService.ApplyLockoutLadder(child, Now);
        child.UnsuccessfulLoginAttempts.Should().Be(3);
        child.LockedUntil.Should().Be(Now.AddMinutes(Constants.Lockout.FirstLockoutMinutes));

        for (var i = 0; i < 3; i++)
            ChildAuthService.ApplyLockoutLadder(child, Now);
        child.UnsuccessfulLoginAttempts.Should().Be(6);
        child.LockedUntil.Should().Be(Now.AddMinutes(Constants.Lockout.SecondLockoutMinutes));

        for (var i = 0; i < 3; i++)
            ChildAuthService.ApplyLockoutLadder(child, Now);
        child.UnsuccessfulLoginAttempts.Should().Be(9);
        child.IsPermanentlyLocked.Should().BeTrue("9 cumulative failures lock the child permanently");
    }

    [Fact]
    public void Manual_parent_lock_is_never_shortened_by_failure_tiers()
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
        }
    }

    [Fact]
    public void Longer_existing_timed_lock_is_never_shortened()
    {
        var existing = Now.AddMinutes(30);
        var child = new Child
        {
            LockedUntil = existing,
            UnsuccessfulLoginAttempts = 2, // next failure hits tier 1 (5 min)
        };

        ChildAuthService.ApplyLockoutLadder(child, Now);

        child.UnsuccessfulLoginAttempts.Should().Be(3);
        child.LockedUntil.Should().Be(existing,
            "tier 1 (5 min) is shorter than the lock already in effect");
    }

    [Fact]
    public void Failure_counter_saturates_at_byte_max_without_wrapping()
    {
        var child = new Child
        {
            LockedUntil = DateTimeOffset.MaxValue,
            UnsuccessfulLoginAttempts = byte.MaxValue - 1,
        };

        for (var i = 0; i < 20; i++)
            ChildAuthService.ApplyLockoutLadder(child, Now);

        child.UnsuccessfulLoginAttempts.Should().Be(byte.MaxValue,
            "the byte counter must saturate instead of wrapping back to 0");
        child.IsPermanentlyLocked.Should().BeTrue(
            "a saturated counter must never replay tier 1 and overwrite a permanent lock");
    }
}
