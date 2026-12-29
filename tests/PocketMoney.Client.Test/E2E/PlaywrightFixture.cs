using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Playwright;
using PocketMoney.Application.Model.Children;

namespace PocketMoney.Client.Test.E2E;

/// <summary>
/// Shared Playwright browser fixture for all E2E tests.
/// Targets a running Local or Test/Staging client (<c>POCKETMONEY_E2E_BASE_URL</c>,
/// default <c>http://localhost:5117</c>) and enables non-Production Test Auth per
/// browser context via <c>pm-config.json</c> route interception.
/// </summary>
public sealed class PlaywrightFixture : IAsyncLifetime
{
    private readonly ConcurrentBag<string> _createdParentEmails = [];
    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private TestAuthClient? _api;

    public IBrowser Browser => _browser ?? throw new InvalidOperationException("Fixture not initialized");
    public TestAuthClient Api => _api ?? throw new InvalidOperationException("Fixture not initialized");

    public string BaseUrl { get; set; } =
        Environment.GetEnvironmentVariable("POCKETMONEY_E2E_BASE_URL")?.TrimEnd('/') ?? "http://localhost:5117";

    public async Task InitializeAsync()
    {
        var headlessEnv = Environment.GetEnvironmentVariable("POCKETMONEY_E2E_HEADLESS");
        var headless = !string.Equals(headlessEnv, "false", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(headlessEnv, "0", StringComparison.OrdinalIgnoreCase);

        _api = await TestAuthClient.CreateAsync(BaseUrl);
        await _api.ResetIpBanAsync();

        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = headless,
            Args = ["--no-sandbox", "--disable-gpu"],
        });
    }

    public async Task DisposeAsync()
    {
        if (_api is not null)
        {
            foreach (var email in _createdParentEmails.Distinct(StringComparer.OrdinalIgnoreCase))
                await _api.CleanupHouseholdAsync(email);

            try { await _api.ResetIpBanAsync(); } catch { /* best-effort */ }
            _api.Dispose();
        }

        if (_browser is not null) await _browser.DisposeAsync();
        _playwright?.Dispose();
    }

    public string NewUniqueEmail(string prefix = "e2e")
    {
        var email = $"{prefix}-{Guid.NewGuid():N}@test.local";
        _createdParentEmails.Add(email);
        return email;
    }

    public void TrackForCleanup(string email) => _createdParentEmails.Add(email);

    /// <summary>
    /// Creates a fresh browser context with clean storage. By default intercepts
    /// <c>pm-config.json</c> to activate non-Production Test Auth (preserving the
    /// target environment's real <c>apiBase</c>). Pass <c>enableTestAuth: false</c>
    /// to test the default real-Firebase boot path.
    /// </summary>
    public async Task<IBrowserContext> NewContextAsync(
        bool enableTestAuth = true,
        int? idleTimeoutSecondsOverride = null)
    {
        var context = await Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 },
            IgnoreHTTPSErrors = true,
        });

        if (enableTestAuth || idleTimeoutSecondsOverride.HasValue)
        {
            var hasExplicitApiUrl = !string.IsNullOrWhiteSpace(
                Environment.GetEnvironmentVariable("POCKETMONEY_E2E_API_URL"));

            await context.RouteAsync("**/pm-config.json", async route =>
            {
                var apiBase = Api.ApiBaseUrl;
                if (!hasExplicitApiUrl)
                {
                    try
                    {
                        var upstream = await route.FetchAsync();
                        using var doc = JsonDocument.Parse(await upstream.TextAsync());
                        if (doc.RootElement.TryGetProperty("apiBase", out var prop) && prop.GetString() is { Length: > 0 } s)
                            apiBase = s;
                    }
                    catch
                    {
                        // Fall back to resolved Api.ApiBaseUrl.
                    }
                }

                var payload = new Dictionary<string, object?> { ["apiBase"] = apiBase };
                if (idleTimeoutSecondsOverride is { } seconds)
                    payload["parentIdleTimeoutSeconds"] = seconds;
                if (enableTestAuth)
                {
                    payload["testAuth"] = new
                    {
                        enabled = true,
                        secret = Api.Secret,
                    };
                }

                await route.FulfillAsync(new()
                {
                    Status = 200,
                    ContentType = "application/json",
                    Body = JsonSerializer.Serialize(payload),
                });
            });
        }

        return context;
    }

    /// <summary>
    /// Opens a fresh page inside <paramref name="context"/> and wires console/error diagnostics.
    /// </summary>
    public static async Task<IPage> NewPageAsync(IBrowserContext context)
    {
        var page = await context.NewPageAsync();
        page.Console += (_, e) =>
        {
            if (e.Type == "error")
                Console.WriteLine($"[BROWSER ERROR] {e.Text}");
        };
        page.PageError += (_, e) => Console.WriteLine($"[PAGE ERROR] {e}");
        return page;
    }

    /// <summary>Navigates to <paramref name="relativePath"/> and waits for Blazor WASM boot to finish.</summary>
    public async Task GotoAsync(IPage page, string relativePath = "/")
    {
        var url = relativePath.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? relativePath
            : $"{BaseUrl}/{(relativePath.TrimStart('/'))}".TrimEnd('/');
        if (relativePath == "/") url = BaseUrl;

        await page.GotoAsync(url, new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 30000 });
        await WaitForBlazorReadyAsync(page);
    }

    /// <summary>Waits until Blazor WASM has replaced the initial loading screen.</summary>
    public static async Task WaitForBlazorReadyAsync(IPage page)
    {
        await page.Locator(".pm-loading").WaitForAsync(new()
        {
            State = WaitForSelectorState.Detached,
            Timeout = 25000,
        });
        await page.WaitForTimeoutAsync(200);
    }

    /// <summary>
    /// Fills and submits the real <c>/login/parent</c> form. Does not assert redirect so callers
    /// can verify both successful logins and failed credential errors.
    /// </summary>
    public async Task SubmitParentLoginAsync(
        IPage page,
        string email,
        string password,
        string? inviteToken = null)
    {
        var path = string.IsNullOrWhiteSpace(inviteToken)
            ? "/login/parent"
            : $"/login/parent?invite={Uri.EscapeDataString(inviteToken)}";

        await GotoAsync(page, path);
        await page.Locator("input[type=email]").WaitForAsync(new() { Timeout = 15000 });
        await page.Locator("input[type=email]").FillAsync(email);
        await page.Locator("input[type=password]").FillAsync(password);
        await page.Locator("button:has-text('Sign in')").ClickAsync(new() { Force = true });
    }

    /// <summary>
    /// Provisions an isolated test parent (and optional child), signs them in through
    /// the real <c>/login/parent</c> UI, and waits for <c>/parent</c> to finish loading.
    /// </summary>
    public async Task<ParentPageSession> NewSignedInParentPageAsync(
        bool onboarded = true,
        string householdName = "Test Family",
        string currencyKey = "USD",
        string parentPin = "2580",
        bool withChild = false,
        string childName = "Mia",
        int? idleTimeoutSecondsOverride = null)
    {
        var email = NewUniqueEmail("parent");
        TestAuthClient.TestParentAccount? account = null;
        CreateChildResponse? child = null;

        if (onboarded)
        {
            account = await Api.EnsureOnboardedParentAsync(email, householdName, currencyKey, parentPin);
            if (withChild)
                child = await Api.CreateChildAsync(account.IdToken, childName);
        }

        var context = await NewContextAsync(
            enableTestAuth: true,
            idleTimeoutSecondsOverride: idleTimeoutSecondsOverride);
        var page = await NewPageAsync(context);

        await SubmitParentLoginAsync(page, email, Api.ParentPassword);
        await page.WaitForURLAsync("**/parent", new() { Timeout = 25000 });
        await WaitForParentDashboardLoadedAsync(page);

        return new ParentPageSession(context, page, email, Api.ParentPassword, parentPin, account, child);
    }

    public static async Task WaitForParentDashboardLoadedAsync(IPage page)
    {
        await page.Locator("text=Loading your household…").WaitForAsync(new()
        {
            State = WaitForSelectorState.Detached,
            Timeout = 20000,
        });
        await page.WaitForTimeoutAsync(300);
    }

    /// <summary>Enters a 1-to-5 character Account ID into <c>#aid-0..4</c>.</summary>
    public static async Task EnterAccountIdAsync(IPage page, string accountId)
    {
        await page.Locator("#aid-0").WaitForAsync(new() { Timeout = 15000 });
        for (var i = 0; i < Math.Min(5, accountId.Length); i++)
        {
            var box = page.Locator($"#aid-{i}");
            await box.FillAsync(accountId[i].ToString());
        }
    }

    /// <summary>Taps digits on the <c>.pm-pinpad</c> component.</summary>
    public static async Task TapPinPadAsync(IPage page, string pin, ILocator? pinPadLocator = null)
    {
        var pad = pinPadLocator ?? page.Locator(".pm-pinpad").First;
        await pad.WaitForAsync(new() { Timeout = 15000 });
        foreach (var ch in pin)
        {
            await pad.Locator($"button:text-is('{ch}')").ClickAsync();
        }
    }

    /// <summary>
    /// Navigates to <c>/login/child</c>, enters Account ID and taps the 4-digit PIN.
    /// Does not assert redirect so callers can verify both successful and failed logins.
    /// </summary>
    public async Task SubmitChildLoginAsync(IPage page, string accountId, string pin)
    {
        await GotoAsync(page, "/login/child");
        await EnterAccountIdAsync(page, accountId);
        await TapPinPadAsync(page, pin);
    }

    /// <summary>
    /// Provisions an onboarded parent + child and logs the child in through the real
    /// <c>/login/child</c> UI, returning a ready <c>/child</c> dashboard page.
    /// </summary>
    public async Task<ChildPageSession> NewSignedInChildPageAsync(
        string childName = "Mia",
        string currencyKey = "USD",
        decimal? initialCreditAmount = null,
        string? initialCreditReason = null)
    {
        var email = NewUniqueEmail("child-owner");
        var parent = await Api.EnsureOnboardedParentAsync(email, "Kid Family", currencyKey, "2580");
        var child = await Api.CreateChildAsync(parent.IdToken, childName);

        if (initialCreditAmount is > 0)
        {
            await Api.CreateTransactionAsync(
                parent.IdToken,
                child.Id,
                "CREDIT",
                initialCreditAmount.Value,
                initialCreditReason ?? "Starting allowance");
        }

        var context = await NewContextAsync(enableTestAuth: true);
        var page = await NewPageAsync(context);

        await SubmitChildLoginAsync(page, child.AccountId, child.InitialPin);
        await page.WaitForURLAsync("**/child", new() { Timeout = 25000 });
        await page.Locator(".pm-balance-hero").WaitForAsync(new() { Timeout = 20000 });

        return new ChildPageSession(context, page, parent, child);
    }

    public sealed class ParentPageSession(
        IBrowserContext context,
        IPage page,
        string email,
        string password,
        string parentPin,
        TestAuthClient.TestParentAccount? account,
        CreateChildResponse? child) : IAsyncDisposable
    {
        public IBrowserContext Context { get; } = context;
        public IPage Page { get; } = page;
        public string Email { get; } = email;
        public string Password { get; } = password;
        public string ParentPin { get; } = parentPin;
        public TestAuthClient.TestParentAccount? Account { get; } = account;
        public CreateChildResponse? Child { get; } = child;

        public ValueTask DisposeAsync() => Context.DisposeAsync();
    }

    public sealed class ChildPageSession(
        IBrowserContext context,
        IPage page,
        TestAuthClient.TestParentAccount parent,
        CreateChildResponse child) : IAsyncDisposable
    {
        public IBrowserContext Context { get; } = context;
        public IPage Page { get; } = page;
        public TestAuthClient.TestParentAccount Parent { get; } = parent;
        public CreateChildResponse Child { get; } = child;

        public ValueTask DisposeAsync() => Context.DisposeAsync();
    }
}

/// <summary>
/// Collection fixture: all E2E tests share one Playwright browser instance.
/// </summary>
[CollectionDefinition("Playwright")]
public class PlaywrightCollection : ICollectionFixture<PlaywrightFixture> { }
