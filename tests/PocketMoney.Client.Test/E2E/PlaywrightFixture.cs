using Microsoft.Playwright;

namespace PocketMoney.Client.Test.E2E;

/// <summary>
/// Shared Playwright browser fixture for all E2E tests.
/// One browser instance per test collection; each test gets its own context+page.
/// </summary>
public class PlaywrightFixture : IAsyncLifetime
{
    private IPlaywright? _playwright;
    private IBrowser? _browser;

    public IBrowser Browser => _browser ?? throw new InvalidOperationException("Fixture not initialized");

    public string BaseUrl { get; set; } =
        Environment.GetEnvironmentVariable("POCKETMONEY_E2E_BASE_URL")?.TrimEnd('/') ?? "http://localhost:5117";

    public async Task InitializeAsync()
    {
        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = false,
            Args = ["--no-sandbox", "--disable-gpu"]
        });
    }

    public async Task DisposeAsync()
    {
        if (_browser is not null) await _browser.DisposeAsync();
        _playwright?.Dispose();
    }

    /// <summary>
    /// Creates a fresh browser context with a clean state (no localStorage, no cookies).
    /// </summary>
    public async Task<IBrowserContext> NewContextAsync()
    {
        return await Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 },
            IgnoreHTTPSErrors = true
        });
    }

    /// <summary>
    /// Creates a page that is already authenticated as a parent.
    /// The Firebase ID token is injected into localStorage so the Blazor app
    /// sees an active session on load. Returns null when credentials are not configured.
    /// </summary>
    public async Task<IPage?> NewAuthenticatedParentPageAsync()
    {
        if (!FirebaseAuthHelper.IsAuthAvailable())
            return null;

        var token = await FirebaseAuthHelper.GetParentTokenAsync();

        var context = await NewContextAsync();

        // Inject the parent session into localStorage before navigating.
        // The Blazor app reads pm_session on the landing page and auto-redirects.
        await context.AddInitScriptAsync($$"""
            (() => {
                const session = JSON.stringify({ role: 'parent', token: '{{token}}' });
                localStorage.setItem('pm_session', session);
            })()
            """);

        var page = await context.NewPageAsync();

        // Capture console errors for debugging.
        page.Console += (_, e) =>
        {
            if (e.Type == "error")
                Console.WriteLine($"[BROWSER ERROR] {e.Text}");
        };

        page.PageError += (_, e) =>
        {
            Console.WriteLine($"[PAGE ERROR] {e}");
        };

        return page;
    }

    /// <summary>
    /// Navigates to the parent dashboard and waits for it to load.
    /// </summary>
    public async Task<IPage> GotoParentDashboardAsync(IPage page)
    {
        await page.GotoAsync($"{BaseUrl}/parent", new() { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });
        // Wait for Blazor WASM to render the dashboard
        await page.WaitForTimeoutAsync(5000);
        return page;
    }

    /// <summary>
    /// Navigates to the parent dashboard (authenticated), returning a ready page.
    /// Returns null when credentials are not configured.
    /// </summary>
    public async Task<IPage?> NewParentDashboardAsync()
    {
        var page = await NewAuthenticatedParentPageAsync();
        if (page is null) return null;
        await GotoParentDashboardAsync(page);
        return page;
    }

    /// <summary>
    /// Navigates to a child's detail page (authenticated parent).
    /// </summary>
    public async Task<IPage> GotoChildDetailAsync(IPage page, Guid childId)
    {
        await page.GotoAsync($"{BaseUrl}/parent/children/{childId}",
            new() { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });
        await page.WaitForTimeoutAsync(3000);
        return page;
    }
}

/// <summary>
/// Collection fixture: all E2E tests share one Playwright browser instance.
/// </summary>
[CollectionDefinition("Playwright")]
public class PlaywrightCollection : ICollectionFixture<PlaywrightFixture> { }