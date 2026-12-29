using PocketMoney.Application.Model.Children;
using PocketMoney.Application.Model.Households;

namespace PocketMoney.Client.Services;

/// <summary>
/// Central client state + navigation coordinator. One active session at a
/// time (UI Spec §3.4). Pages read/write through here and listen to
/// <see cref="StateChanged"/> for re-render.
/// </summary>
public sealed class AppState : IDisposable
{
    private readonly SessionStore _sessions;
    private readonly FirebaseAuthService _firebase;
    private readonly InactivityTimerService _inactivity;
    private bool _restored;

    public AppState(SessionStore sessions, FirebaseAuthService firebase, InactivityTimerService inactivity)
    {
        _sessions = sessions;
        _firebase = firebase;
        _inactivity = inactivity;
        _inactivity.OnInactivityTimeout += HandleInactivityTimeout;
    }

    public event Action? StateChanged;
    private void Notify() => StateChanged?.Invoke();

    private void HandleInactivityTimeout()
    {
        if (Current != SessionKind.Parent) return;
        _ = LockParentAsync();
    }

    // ------------------------------------------------------------------
    // Session
    // ------------------------------------------------------------------
    public enum SessionKind { None, Parent, Child }

    public SessionKind Current { get; private set; } = SessionKind.None;

    /// <summary>Parent Firebase ID token (fresh per call via Firebase SDK).</summary>
    public async Task<string?> ParentTokenAsync()
    {
        if (Current != SessionKind.Parent) return null;
        return await _firebase.GetIdTokenAsync();
    }

    /// <summary>Child 365-day JWT (from login response).</summary>
    public string? ChildToken { get; private set; }

    /// <summary>The logged-in child's profile (from /children/me).</summary>
    public ChildMeResponse? ChildProfile { get; private set; }

    /// <summary>The logged-in child's account id (for history upserts).</summary>
    public string? ChildAccountId { get; private set; }

    /// <summary>Parent landing payload, refreshed after mutations.</summary>
    public HouseholdResponse? Household { get; private set; }

    /// <summary>Parent idle-lock modal open (FR-P6, C3).</summary>
    public bool IsParentLocked { get; private set; }

    /// <summary>Invitation token carried via ?invite= on the login URL.</summary>
    public string? PendingInviteToken { get; set; }

    // ------------------------------------------------------------------
    // Actions
    // ------------------------------------------------------------------

    /// <summary>
    /// Idempotently restores the stored session on cold-loaded/reloaded routes
    /// (such as <c>/parent</c>, <c>/parent/children/{id}</c>, or <c>/child</c>).
    /// </summary>
    public async Task EnsureRestoredAsync()
    {
        if (!_restored)
            await RestoreSessionAsync();
    }

    /// <summary>
    /// Restores a session after boot (FR-C2 automatic re-entry). Honours a
    /// persisted parent idle-lock flag (<c>pm_parent_locked</c>, C3) so
    /// navigating to <c>/</c> cannot bypass the lock, and scrubs any stale
    /// lock flag when there is no active parent session.
    /// </summary>
    public async Task RestoreSessionAsync()
    {
        _restored = true;
        var session = await _sessions.GetAsync();
        if (session is null)
        {
            Current = SessionKind.None;
            IsParentLocked = false;
            await _sessions.SetParentLockedAsync(false);
            await _inactivity.StopAsync();
            Notify();
            return;
        }

        if (session.Role == SessionStore.Session.RoleChild)
        {
            ChildToken = session.Token;
            Current = SessionKind.Child;
            IsParentLocked = false;
            await _sessions.SetParentLockedAsync(false);
            await _inactivity.StopAsync();
        }
        else
        {
            // Parent: Firebase SDK is the source of truth; re-establish if
            // it still has a signed-in user, otherwise drop the stale entry.
            var uid = await _firebase.GetIdTokenAsync();
            if (uid is not null)
            {
                Current = SessionKind.Parent;
                IsParentLocked = await _sessions.GetParentLockedAsync();
                await _inactivity.StartAsync();
            }
            else
            {
                Current = SessionKind.None;
                IsParentLocked = false;
                await _sessions.ClearAsync();
                await _inactivity.StopAsync();
            }
        }
        Notify();
    }

    public async Task ChildLoginSucceededAsync(ChildLoginResponse login)
    {
        _restored = true;
        // Child login clears any stored parent session and stops the parent idle timer (UI Spec §3.4, C3).
        await _inactivity.StopAsync();
        await _firebase.SignOutAsync();
        ChildToken = login.Token;
        ChildAccountId = login.Child.AccountId;
        ChildProfile = null;
        Household = null;
        IsParentLocked = false;
        Current = SessionKind.Child;
        await _sessions.SetChildAsync(login.Token);
        Notify();
    }

    public async Task ParentLoginSucceededAsync()
    {
        _restored = true;
        // Parent login clears any stored child session (UI Spec §3.4) and any
        // persisted idle-lock (fresh credential sign-in proves identity — C3).
        ChildToken = null;
        ChildProfile = null;
        ChildAccountId = null;
        IsParentLocked = false;
        Current = SessionKind.Parent;
        await _sessions.SetParentLockedAsync(false);
        var token = await _firebase.GetIdTokenAsync();
        if (token is not null)
            await _sessions.SetParentAsync(token);
        await _inactivity.StartAsync();
        _inactivity.ResetTimer();
        Notify();
    }

    public async Task LogoutAsync()
    {
        _restored = true;
        await _inactivity.StopAsync();
        if (Current == SessionKind.Parent)
            await _firebase.SignOutAsync();
        ChildToken = null;
        ChildProfile = null;
        ChildAccountId = null;
        Household = null;
        IsParentLocked = false;
        Current = SessionKind.None;
        await _sessions.ClearAsync();
        Notify();
    }

    public void SetChildProfile(ChildMeResponse profile) { ChildProfile = profile; Notify(); }
    public void SetHousehold(HouseholdResponse household) { Household = household; Notify(); }

    public async Task LockParentAsync()
    {
        if (Current != SessionKind.Parent) return;
        IsParentLocked = true;
        await _sessions.SetParentLockedAsync(true);
        Notify();
    }

    public async Task UnlockParentAsync()
    {
        IsParentLocked = false;
        await _sessions.SetParentLockedAsync(false);
        _inactivity.ResetTimer();
        Notify();
    }

    public void LockParent() => _ = LockParentAsync();
    public void UnlockParent() => _ = UnlockParentAsync();

    public void Dispose() => _inactivity.OnInactivityTimeout -= HandleInactivityTimeout;
}
