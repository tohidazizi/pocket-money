using System.Text.Json;
using PocketMoney.Global;

namespace PocketMoney.Client.Services;

/// <summary>
/// Runtime configuration: API base URL and optional ops/test overrides. In dev
/// the client (5117) and API (5199) are separate origins — CORS on the API
/// permits the client. Production resolution: <c>pm-config.json</c> is served
/// next to the client bundle and can be rewritten per environment without
/// rebuilding the WASM binary. On any failure we fall back to
/// <see cref="DefaultBase"/> so a missing config never breaks local development.
/// </summary>
public sealed class ApiEndpoints
{
    public const string DefaultBase = "http://localhost:5156";
    private const string ConfigPath = "pm-config.json";

    public string BaseUrl { get; }

    /// <summary>
    /// Parent inactivity lock timeout in milliseconds (FR-P6, C3). Defaults to
    /// <see cref="Constants.ParentInactivityLockMs"/> (5 minutes); overridable
    /// via <c>parentIdleTimeoutSeconds</c> in <c>pm-config.json</c> for ops/E2E.
    /// </summary>
    public int ParentIdleTimeoutMs { get; }

    public ApiEndpoints()
        : this(DefaultBase)
    {
    }

    public ApiEndpoints(string baseUrl, int? parentIdleTimeoutMs = null)
    {
        BaseUrl = (string.IsNullOrWhiteSpace(baseUrl) ? DefaultBase : baseUrl).TrimEnd('/');
        ParentIdleTimeoutMs = parentIdleTimeoutMs is > 0
            ? parentIdleTimeoutMs.Value
            : Constants.ParentInactivityLockMs;
    }

    public string V1 => $"{BaseUrl}/api/v1";
    public string ChildLogin => $"{V1}/auth/child/login";
    public string Household => $"{V1}/household";
    public string HouseholdChildren => $"{V1}/household/children";
    public string HouseholdTransactions => $"{V1}/household/transactions";
    public string LedgerHub => $"{BaseUrl}/hubs/ledger";

    /// <summary>
    /// Resolves the API base at boot. Never throws — any failure falls back
    /// to <see cref="DefaultBase"/> so local development keeps working.
    /// </summary>
    public static async Task<ApiEndpoints> LoadAsync(HttpClient http)
    {
        try
        {
            using var response = await http.GetAsync(ConfigPath, HttpCompletionOption.ResponseHeadersRead);
            if (response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync();
                var config = JsonSerializer.Deserialize<PmConfig>(json, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                });
                if (config is not null)
                {
                    int? timeoutMs = config.ParentIdleTimeoutSeconds is > 0
                        ? checked(config.ParentIdleTimeoutSeconds.Value * 1000)
                        : null;
                    return new ApiEndpoints(config.ApiBase ?? DefaultBase, timeoutMs);
                }
            }
        }
        catch
        {
            // Missing/unparseable config — fall through to default.
        }

        return new ApiEndpoints(DefaultBase);
    }

    private sealed record PmConfig(string? ApiBase, int? ParentIdleTimeoutSeconds);
}
