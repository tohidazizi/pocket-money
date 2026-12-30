using Microsoft.AspNetCore.SignalR.Client;

namespace PocketMoney.Client.Services;

/// <summary>
/// Real-time ledger push client (SDS §7.2): connects to /hubs/ledger with
/// the child's JWT, joins child_{id} (and re-joins on automatic reconnect, M1),
/// and surfaces OnBalanceUpdated events.
/// </summary>
public sealed class LedgerHubService : IAsyncDisposable
{
    private readonly ApiEndpoints _endpoints;
    private HubConnection? _connection;

    public LedgerHubService(ApiEndpoints endpoints) => _endpoints = endpoints;

    /// <summary>(newBalance, payloadJson) after a committed CREDIT/DEBIT or currency change.</summary>
    public event Action<decimal, string>? OnBalanceUpdated;

    public async Task StartAsync(string childToken, Guid childId)
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
            _connection = null;
        }

        var groupId = childId.ToString("D");

        _connection = new HubConnectionBuilder()
            .WithUrl(_endpoints.LedgerHub, options =>
            {
                options.AccessTokenProvider = () => Task.FromResult<string?>(childToken);
            })
            .WithAutomaticReconnect()
            .Build();

        _connection.On<decimal, System.Text.Json.JsonElement>("OnBalanceUpdated", (balance, payload) =>
            OnBalanceUpdated?.Invoke(balance, payload.GetRawText()));

        // M1: Group memberships are tied to ConnectionId on the server, so an
        // automatic reconnect gets a new ConnectionId and must rejoin child_{id}.
        _connection.Reconnected += async _ =>
        {
            if (_connection is { State: HubConnectionState.Connected })
            {
                try
                {
                    await _connection.InvokeAsync("JoinChildGroup", groupId);
                }
                catch
                {
                    // Best-effort; if token stamp rotated, next API load triggers 401 re-login.
                }
            }
        };

        await _connection.StartAsync();
        await _connection.InvokeAsync("JoinChildGroup", groupId);
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
            _connection = null;
        }
    }
}
