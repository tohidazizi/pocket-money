using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using PocketMoney.Application.Model.Children;
using PocketMoney.Application.Model.Households;
using PocketMoney.Application.Model.Transactions;

namespace PocketMoney.Client.Test.E2E;

/// <summary>
/// HTTP helper for E2E test setup and teardown against the non-Production API
/// (<c>/api/v1/test/*</c>) plus real PocketMoney API seeding endpoints.
/// </summary>
public sealed class TestAuthClient : IDisposable
{
    private const string SecretHeaderName = "X-Test-Auth-Secret";
    private const string DefaultDevSecret = "local-dev-test-auth-secret";
    private const string DefaultPassword = "TestPass123!";
    private const string DefaultApiBase = "http://localhost:5156";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly HttpClient _http;

    public string ApiBaseUrl { get; }
    public string Secret { get; }
    public string ParentPassword { get; }

    public sealed record TestParentLoginResult(
        string Uid,
        string Email,
        string DisplayName,
        string IdToken,
        DateTimeOffset ExpiresAt);

    public sealed record TestParentAccount(
        string Email,
        string Password,
        string Uid,
        string IdToken,
        Guid HouseholdId,
        string ParentPin);

    public sealed record CreatedTestInvitation(Guid InvitationId, string Token, DateTimeOffset ExpiresAt);

    private TestAuthClient(string apiBaseUrl, string secret, string parentPassword)
    {
        ApiBaseUrl = apiBaseUrl.TrimEnd('/');
        Secret = secret;
        ParentPassword = parentPassword;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        // Avoid reusing keep-alive sockets across xUnit fixture/test threads on Windows.
        _http.DefaultRequestHeaders.ConnectionClose = true;
    }

    public static async Task<TestAuthClient> CreateAsync(string clientBaseUrl)
    {
        var apiBase = Environment.GetEnvironmentVariable("POCKETMONEY_E2E_API_URL")?.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(apiBase))
        {
            try
            {
                using var probe = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                var json = await probe.GetStringAsync($"{clientBaseUrl.TrimEnd('/')}/pm-config.json");
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("apiBase", out var prop) && prop.GetString() is { Length: > 0 } s)
                    apiBase = s.TrimEnd('/');
            }
            catch
            {
                // Fall back to default local API base.
            }
        }

        var secret = Environment.GetEnvironmentVariable("PM_TEST_AUTH_SECRET");
        if (string.IsNullOrWhiteSpace(secret))
            secret = DefaultDevSecret;

        var password = Environment.GetEnvironmentVariable("PM_TEST_AUTH_PASSWORD");
        if (string.IsNullOrWhiteSpace(password))
            password = DefaultPassword;

        return new TestAuthClient(apiBase ?? DefaultApiBase, secret, password);
    }

    public async Task<TestParentLoginResult> ParentLoginAsync(
        string email,
        string? password = null,
        string? uid = null,
        string? displayName = null,
        bool? emailVerified = null)
    {
        using var req = CreateTestRequest(HttpMethod.Post, "/api/v1/test/auth/parent-login", new
        {
            email,
            password = password ?? ParentPassword,
            uid,
            displayName,
            emailVerified,
        });

        using var resp = await _http.SendAsync(req);
        var body = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"Test parent login failed ({(int)resp.StatusCode} {resp.StatusCode}) against {ApiBaseUrl}. " +
                $"Ensure PocketMoney.Api is running in Development/Test/Testing/Staging with TestAuth:Enabled=true. Body: {body}");
        }

        return JsonSerializer.Deserialize<TestParentLoginResult>(body, Json)
            ?? throw new InvalidOperationException("Empty response from test parent login.");
    }

    /// <summary>
    /// Provisions a freshly onboarded household (household name, default currency,
    /// and Parent Lock PIN) via the real PocketMoney API so post-login tests start
    /// without first-run onboarding modals blocking the dashboard.
    /// </summary>
    public async Task<TestParentAccount> EnsureOnboardedParentAsync(
        string email,
        string householdName = "Test Family",
        string currencyKey = "USD",
        string parentPin = "2580")
    {
        var login = await ParentLoginAsync(email);

        var household = await SendAuthedAsync<HouseholdResponse>(
            HttpMethod.Get, "/api/v1/household", login.IdToken);

        await SendAuthedNoContentAsync(
            HttpMethod.Put, "/api/v1/household/settings", login.IdToken,
            new UpdateHouseholdSettingsRequest(householdName, currencyKey));

        var me = household.Parents.FirstOrDefault(p => p.Id == login.Uid);
        if (me is not { HasPin: true })
        {
            await SendAuthedNoContentAsync(
                HttpMethod.Put, "/api/v1/household/parents/me/pin", login.IdToken,
                new SetParentPinRequest(null, parentPin));
        }

        return new TestParentAccount(email, ParentPassword, login.Uid, login.IdToken, household.Id, parentPin);
    }

    public Task<CreateChildResponse> CreateChildAsync(string parentToken, string displayName = "Mia") =>
        SendAuthedAsync<CreateChildResponse>(
            HttpMethod.Post, "/api/v1/household/children", parentToken,
            new CreateChildRequest(displayName));

    public Task<TransactionDto> CreateTransactionAsync(
        string parentToken, Guid childId, string type, decimal amount, string reason) =>
        SendAuthedAsync<TransactionDto>(
            HttpMethod.Post, "/api/v1/household/transactions", parentToken,
            new CreateTransactionRequest(childId, type, amount, reason));

    public Task<InvitationResponse> CreateInvitationAsync(string parentToken, string invitedEmail) =>
        SendAuthedAsync<InvitationResponse>(
            HttpMethod.Post, "/api/v1/household/invitations", parentToken,
            new CreateInvitationRequest(invitedEmail));

    public async Task<CreatedTestInvitation> CreateInvitationTokenAsync(string ownerEmail, string invitedEmail)
    {
        using var req = CreateTestRequest(HttpMethod.Post, "/api/v1/test/invitations/create", new
        {
            ownerEmail,
            invitedEmail,
        });
        using var resp = await _http.SendAsync(req);
        var body = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"CreateTestInvitation failed ({resp.StatusCode}): {body}");

        return JsonSerializer.Deserialize<CreatedTestInvitation>(body, Json)!;
    }

    public Task SetChildLockAsync(string parentToken, Guid childId, bool locked) =>
        SendAuthedNoContentAsync(
            HttpMethod.Put, $"/api/v1/household/children/{childId}/lock", parentToken,
            new SetChildLockRequest(locked));

    public Task ResetChildPinAsync(string parentToken, Guid childId, string newPin) =>
        SendAuthedNoContentAsync(
            HttpMethod.Put, $"/api/v1/household/children/{childId}/pin", parentToken,
            new ResetChildPinRequest(newPin));

    public async Task ResetIpBanAsync()
    {
        using var req = CreateTestRequest(HttpMethod.Post, "/api/v1/test/auth/reset-ip-ban", new { });
        using var resp = await _http.SendAsync(req);
        var body = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"ResetIpBan failed ({resp.StatusCode}): {body}");
        }
    }

    public async Task CleanupHouseholdAsync(string email)
    {
        try
        {
            using var req = CreateTestRequest(HttpMethod.Post, "/api/v1/test/cleanup", new { email });
            using var _ = await _http.SendAsync(req);
        }
        catch
        {
            // Best-effort teardown cleanup.
        }
    }

    private HttpRequestMessage CreateTestRequest(HttpMethod method, string path, object body)
    {
        var req = new HttpRequestMessage(method, $"{ApiBaseUrl}{path}")
        {
            Content = JsonContent.Create(body, options: Json),
        };
        req.Headers.Add(SecretHeaderName, Secret);
        return req;
    }

    private async Task<T> SendAuthedAsync<T>(HttpMethod method, string path, string bearer, object? body = null)
    {
        using var req = new HttpRequestMessage(method, $"{ApiBaseUrl}{path}");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        if (body is not null)
            req.Content = JsonContent.Create(body, options: Json);

        using var resp = await _http.SendAsync(req);
        var text = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"{method} {path} failed ({resp.StatusCode}): {text}");

        return JsonSerializer.Deserialize<T>(text, Json)!;
    }

    private async Task SendAuthedNoContentAsync(HttpMethod method, string path, string bearer, object? body = null)
    {
        using var req = new HttpRequestMessage(method, $"{ApiBaseUrl}{path}");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        if (body is not null)
            req.Content = JsonContent.Create(body, options: Json);

        using var resp = await _http.SendAsync(req);
        if (!resp.IsSuccessStatusCode)
        {
            var text = await resp.Content.ReadAsStringAsync();
            throw new InvalidOperationException($"{method} {path} failed ({resp.StatusCode}): {text}");
        }
    }

    public void Dispose() => _http.Dispose();
}
