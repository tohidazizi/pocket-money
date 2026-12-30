using System.Text.Json;
using Microsoft.JSInterop;

namespace PocketMoney.Client.Services;

/// <summary>
/// Single active session rule (UI Spec §3.4): exactly one session exists —
/// either a parent (Firebase ID token) or a child (365-day child JWT).
/// Stored in localStorage under <c>pm_session</c> so a reload resumes the
/// correct surface (FR-C2 automatic re-entry).
/// </summary>
public sealed class SessionStore
{
    private readonly IJSRuntime _js;
    private readonly ILogger<SessionStore> _logger;
    private const string Key = "pm_session";
    public const string ParentLockedKey = "pm_parent_locked";

    public SessionStore(IJSRuntime js, ILogger<SessionStore> logger)
        => (_js, _logger) = (js, logger);

    public sealed record Session(string Role, string? Token = null)
    {
        public const string RoleParent = "parent";
        public const string RoleChild = "child";
    }

    public async Task<Session?> GetAsync()
    {
        _logger.LogDebug("Retrieving session from localStorage");

        string? raw;

        try
        {
            raw = await _js.InvokeAsync<string?>("pmInterop.getItem", Key);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to retrieve session from localStorage");
            return null;
        }

        if (string.IsNullOrEmpty(raw)) return null;

        try
        {
            return JsonSerializer.Deserialize<Session>(raw);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to deserialize session from localStorage: {Raw}", raw);
            return null;
        }
    }

    /// <summary>
    /// Marks the active browser session as a parent session without persisting
    /// the raw Firebase ID token in <c>localStorage</c> (L7 — Firebase SDK owns
    /// parent token storage in IndexedDB).
    /// </summary>
    public async Task SetParentAsync(string? _ = null)
    {
        try
        {
            await _js.InvokeVoidAsync("pmInterop.setItem", Key,
                JsonSerializer.Serialize(new Session(Session.RoleParent, null)));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to store parent session in localStorage");
        }
    }

    public async Task SetChildAsync(string childToken)
    {
        try
        {
            await _js.InvokeVoidAsync("pmInterop.setItem", Key,
                JsonSerializer.Serialize(new Session(Session.RoleChild, childToken)));
            await _js.InvokeVoidAsync("pmInterop.removeItem", ParentLockedKey);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to store child session in localStorage");
        }
    }

    public async Task ClearAsync()
    {
        try
        {
            await _js.InvokeVoidAsync("pmInterop.removeItem", Key);
            await _js.InvokeVoidAsync("pmInterop.removeItem", ParentLockedKey);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to clear session from localStorage");
        }
    }

    /// <summary>
    /// Reads the persisted parent idle-lock flag (<c>pm_parent_locked</c>, C3)
    /// so navigating to <c>/</c> or reloading cannot bypass an active lock.
    /// </summary>
    public async Task<bool> GetParentLockedAsync()
    {
        try
        {
            var raw = await _js.InvokeAsync<string?>("pmInterop.getItem", ParentLockedKey);
            return string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read parent lock state from localStorage");
            return false;
        }
    }

    /// <summary>Persists or clears the parent idle-lock flag (<c>pm_parent_locked</c>, C3).</summary>
    public async Task SetParentLockedAsync(bool locked)
    {
        try
        {
            if (locked)
                await _js.InvokeVoidAsync("pmInterop.setItem", ParentLockedKey, "true");
            else
                await _js.InvokeVoidAsync("pmInterop.removeItem", ParentLockedKey);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist parent lock state in localStorage");
        }
    }
}
