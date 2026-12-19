using System.Net.Http.Json;
using System.Text.Json;

namespace PocketMoney.Client.Test.E2E;

/// <summary>
/// Gets a Firebase ID token for a test parent by signing in via the REST API.
/// Uses the API key from firebase-config.json at runtime.
/// </summary>
public static class FirebaseAuthHelper
{
    private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };

    private static string? _cachedApiKey;
    private static string? _cachedConfigPath;

    /// <summary>
    /// Path to the firebase-config.json file (defaults to the deployed client's URL).
    /// Override in test setup to point to a local file or alternative URL.
    /// </summary>
    public static string FirebaseConfigPath
    {
        get => _cachedConfigPath
            ?? Environment.GetEnvironmentVariable("POCKETMONEY_E2E_BASE_URL")?.TrimEnd('/') + "/firebase-config.json"
            ?? "http://localhost:5117/firebase-config.json";
        set => _cachedConfigPath = value;
    }

    /// <summary>
    /// Resolves the Firebase API key from the config file. Cached for the process lifetime.
    /// </summary>
    public static async Task<string> GetApiKeyAsync()
    {
        if (_cachedApiKey is not null) return _cachedApiKey;

        var resp = await _http.GetStringAsync(FirebaseConfigPath);
        using var doc = JsonDocument.Parse(resp);
        _cachedApiKey = doc.RootElement.GetProperty("apiKey").GetString()
            ?? throw new InvalidOperationException("Firebase config has no apiKey");
        return _cachedApiKey;
    }

    /// <summary>
    /// Signs in with email/password via the Firebase REST API and returns the ID token.
    /// </summary>
    public static async Task<string> SignInWithPasswordAsync(string email, string password)
    {
        var apiKey = await GetApiKeyAsync();
        var url = $"https://identitytoolkit.googleapis.com/v1/accounts:signInWithPassword?key={apiKey}";

        var payload = new { email, password, returnSecureToken = true };
        using var response = await _http.PostAsJsonAsync(url, payload);
        var body = await response.Content.ReadAsStringAsync();

        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Firebase sign-in failed ({response.StatusCode}): {body}");

        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("idToken").GetString()
            ?? throw new InvalidOperationException("Sign-in response had no idToken");
    }

    /// <summary>
    /// Gets test credentials from environment variables.
    /// Set PM_TEST_EMAIL and PM_TEST_PASSWORD before running tests.
    /// Returns null when credentials are not configured — callers should skip auth tests.
    /// </summary>
    public static (string Email, string Password)? TryGetTestCredentials()
    {
        var email = Environment.GetEnvironmentVariable("PM_TEST_EMAIL") ?? "tohidazizi@gmail.com";
        var password = Environment.GetEnvironmentVariable("PM_TEST_PASSWORD");
        if (string.IsNullOrWhiteSpace(password)) return null;
        return (email, password);
    }

    /// <summary>
    /// Whether authenticated tests can run (PM_TEST_PASSWORD is set).
    /// Auth-dependent tests check this and report Inconclusive when false.
    /// </summary>
    public static bool IsAuthAvailable() =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PM_TEST_PASSWORD"));

    /// <summary>
    /// Gets test credentials from environment variables.
    /// Throws if PM_TEST_PASSWORD is not set — use TryGetTestCredentials for graceful fallback.
    /// </summary>
    public static (string Email, string Password) GetTestCredentials()
    {
        var email = Environment.GetEnvironmentVariable("PM_TEST_EMAIL") ?? "tohidazizi@gmail.com";
        var password = Environment.GetEnvironmentVariable("PM_TEST_PASSWORD")
            ?? throw new InvalidOperationException(
                "PM_TEST_PASSWORD environment variable must be set for E2E tests");
        return (email, password);
    }

    /// <summary>
    /// Gets a signed-in parent ID token for E2E tests.
    /// </summary>
    public static async Task<string> GetParentTokenAsync()
    {
        var (email, password) = GetTestCredentials();
        return await SignInWithPasswordAsync(email, password);
    }
}