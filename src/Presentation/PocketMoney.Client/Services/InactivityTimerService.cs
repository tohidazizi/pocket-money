using Microsoft.JSInterop;
using PocketMoney.Global;

namespace PocketMoney.Client.Services;

/// <summary>
/// Parent inactivity lock (FR-P6, SDS §6.1): a client-side route guard.
/// After <see cref="Constants.ParentInactivityLockMs"/> (or the configured
/// <see cref="ApiEndpoints.ParentIdleTimeoutMs"/> override) without activity
/// the parent surface locks and the Parent PIN Unlock Modal appears. Unlock is
/// the ONLY purpose of the Parent Lock PIN (UI Spec §4).
/// </summary>
public sealed class InactivityTimerService : IAsyncDisposable
{
    private readonly IJSRuntime _js;
    private readonly int _timeoutMs;
    private DotNetObjectReference<InactivityTimerService>? _self;
    private Timer? _timer;
    private bool _started;
    private int _remainingMs;

    public event Action? OnInactivityTimeout;

    /// <summary>Milliseconds remaining; used by the countdown chip (&lt; 2:01 shown).</summary>
    public event Action<int>? OnTicking;

    public bool IsRunning => _started;

    public InactivityTimerService(IJSRuntime js, ApiEndpoints? endpoints = null)
    {
        _js = js;
        var configured = endpoints?.ParentIdleTimeoutMs ?? Constants.ParentInactivityLockMs;
        _timeoutMs = configured > 0 ? configured : Constants.ParentInactivityLockMs;
    }

    public async Task StartAsync()
    {
        if (_started) return;
        _started = true;
        _self = DotNetObjectReference.Create(this);
        try
        {
            await _js.InvokeVoidAsync("pmInterop.startActivityTracking", _self);
        }
        catch (Exception)
        {
            // Activity tracking unavailable (e.g. disconnected host); timer still arms.
        }
        ResetTimer();
    }

    public async Task StopAsync()
    {
        _timer?.Dispose();
        _timer = null;
        if (!_started) return;
        _started = false;
        try
        {
            await _js.InvokeVoidAsync("pmInterop.stopActivityTracking");
        }
        catch (Exception)
        {
            // Ignore JSDisconnectedException or teardown errors.
        }
        _self?.Dispose();
        _self = null;
    }

    public void ResetTimer()
    {
        if (!_started) return;
        _timer?.Dispose();
        _remainingMs = _timeoutMs;
        var interval = Math.Clamp(_timeoutMs, 25, 1000);
        _timer = new Timer(Tick, interval, interval, interval);
    }

    private void Tick(object? state)
    {
        if (!_started) return;
        var step = (int)state!;
        _remainingMs -= step;
        if (_remainingMs <= 0)
        {
            _timer?.Dispose();
            _timer = null;
            OnInactivityTimeout?.Invoke();
            return;
        }
        OnTicking?.Invoke(_remainingMs);
    }

    [JSInvokable]
    public void OnUserActivity() => ResetTimer();

    public async ValueTask DisposeAsync() => await StopAsync();
}
