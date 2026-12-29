using Microsoft.JSInterop;

namespace PocketMoney.Client.Services;

/// <summary>
/// ChildrenHistory Storage (UI Spec §3.1): localStorage map
/// <c>{ AccountID: { name, lockedUntil } }</c> of previously logged-in
/// children. Lock state is cached from 423 login responses (§3.1
/// clarification — no other lock-state source exists). A convenience list —
/// retained across parent sessions (§3.4).
/// </summary>
public sealed class ChildrenHistoryStore
{
    private readonly IJSRuntime _js;
    private readonly ILogger<ChildrenHistoryStore> _logger;

    public ChildrenHistoryStore(IJSRuntime js, ILogger<ChildrenHistoryStore> logger) => (_js, _logger) = (js, logger);

    public sealed record Entry(
        [property: System.Text.Json.Serialization.JsonPropertyName("name")] string Name,
        [property: System.Text.Json.Serialization.JsonPropertyName("lockedUntil")] string? LockedUntil)
    {
        /// <summary>"permanent" or a parseable ISO timestamp (already-pruned if expired).</summary>
        public bool IsLocked =>
            LockedUntil == "permanent"
            || (LockedUntil is not null && DateTimeOffset.TryParse(LockedUntil, out _));
        public bool IsPermanent => LockedUntil == "permanent";
    }

    /// <summary>Entries in stored order (insertion order preserved by JS objects).</summary>
    public async Task<Dictionary<string, Entry>> GetAsync()
    {
        try
        {
            return await _js.InvokeAsync<Dictionary<string, Entry>>("pmInterop.getChildrenHistory");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to retrieve children history from localStorage");
            return [];
        }
    }

    public async Task UpsertAsync(string accountId, string displayName, string? lockedUntil = null)
    {
        try
        {
            await _js.InvokeVoidAsync("pmInterop.upsertChildrenHistory", accountId, displayName, lockedUntil);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to upsert child into history");
        }
    }

    /// <summary>Caches lock state after a 423 login attempt (UI Spec §3.1).</summary>
    public async Task SetLockedAsync(string accountId, string lockedUntil)
    {
        try
        {
            await _js.InvokeVoidAsync("pmInterop.setChildLocked", accountId, lockedUntil);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to set child lock state");
        }
    }

    public async Task RemoveAsync(string accountId)
    {
        try
        {
            await _js.InvokeVoidAsync("pmInterop.removeChildFromHistory", accountId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to remove child from history");
        }
    }

    public async Task ClearAsync()
    {
        try
        {
            await _js.InvokeVoidAsync("pmInterop.clearChildrenHistory");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to clear children history");
        }
    }
}
