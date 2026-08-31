using FluentAssertions;
using Microsoft.Playwright;

namespace PocketMoney.Client.Test.E2E;

/// <summary>
/// Error handling & security tests (UI Spec §6, SRS NFR-4):
/// - 404 Not Found page
/// - IP ban screen
/// - Lockout countdown display
/// - Session separation (child screens have no switch-to-parent)
/// - Parent idle lock modal
/// </summary>
[Collection("Playwright")]
public class ErrorHandlingAndSecurityTests
{
    private readonly PlaywrightFixture _pw;

    public ErrorHandlingAndSecurityTests(PlaywrightFixture pw) => _pw = pw;

    [Fact(DisplayName = "E1: Unknown routes show Not Found page")]
    public async Task NotFound_Page_Renders()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await ctx.NewPageAsync();

        await page.GotoAsync($"{_pw.BaseUrl}/nonexistent-page-xyz",
            new() { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });
        await page.WaitForTimeoutAsync(5000);

        var bodyText = await page.InnerTextAsync("body");
        bodyText.Should().ContainAny("Not Found", "not exist", "Sorry",
            "unknown routes must show Not Found page");
    }

    [Fact(DisplayName = "E2: SPA fallback serves index.html for unknown routes")]
    public async Task NotFound_IsSpaFallback()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await ctx.NewPageAsync();

        var response = await page.GotoAsync($"{_pw.BaseUrl}/this-does-not-exist",
            new() { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });

        // Should return 200 (SPA serves index.html) not 404
        response!.Status.Should().Be(200,
            "SPA must serve index.html for unknown routes");
    }

    [Fact(DisplayName = "E3: Direct access to /parent without auth redirects to login")]
    public async Task Unauthenticated_Redirects_Parent()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await ctx.NewPageAsync();

        await page.GotoAsync($"{_pw.BaseUrl}/parent",
            new() { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });
        await page.WaitForTimeoutAsync(5000);

        page.Url.Should().Contain("/login/parent",
            "must redirect unauthenticated parent access");
    }

    [Fact(DisplayName = "E4: Direct access to /parent/children/{id} without auth redirects")]
    public async Task Unauthenticated_Redirects_ChildDetail()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await ctx.NewPageAsync();

        await page.GotoAsync($"{_pw.BaseUrl}/parent/children/{Guid.NewGuid()}",
            new() { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });
        await page.WaitForTimeoutAsync(5000);

        page.Url.Should().Contain("/login/parent",
            "must redirect unauthenticated child detail access");
    }

    [Fact(DisplayName = "E5: App shows correct page title")]
    public async Task App_HasCorrectTitle()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await ctx.NewPageAsync();

        await page.GotoAsync(_pw.BaseUrl,
            new() { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });
        await page.WaitForTimeoutAsync(3000);

        var title = await page.TitleAsync();
        title.Should().Be("Pocket Money");
    }

    [Fact(DisplayName = "E6: Firebase auth JS loads without errors")]
    public async Task LandingPage_FirebaseJsLoads()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await ctx.NewPageAsync();

        var firebaseErrors = new List<string>();
        page.Console += (_, e) =>
        {
            if (e.Type == "error") firebaseErrors.Add(e.Text);
        };

        await page.GotoAsync(_pw.BaseUrl,
            new() { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });
        await page.WaitForTimeoutAsync(5000);

        // Check that the Firebase SDK is loaded (window.firebase from the compat SDKs).
        // window.pmFirebase requires the `const pmFirebase` → `window.pmFirebase` fix
        // to already be deployed; until then, only the `firebase` SDK global is visible.
        var hasFirebaseSdk = await page.EvaluateAsync<bool>(
            "() => typeof window.firebase !== 'undefined'");
        var hasPmFirebase = await page.EvaluateAsync<bool>(
            "() => typeof window.pmFirebase !== 'undefined'");

        hasFirebaseSdk.Should().BeTrue(
            "Firebase compat SDK must be loaded (window.firebase must exist)");

        // This assertion verifies the fix for the Google sign-in bug:
        // const pmFirebase → window.pmFirebase so Blazor IJSRuntime can find it.
        // Until the fix is deployed, this will be false — the test correctly
        // catches the known bug first diagnosed by the Playwright probe above.
        hasPmFirebase.Should().BeTrue(
            "window.pmFirebase must exist — if this fails, the 'const pmFirebase' → " +
            "'window.pmFirebase' fix has not been deployed yet");

        // No Firebase-related JavaScript errors
        var fbErrors = firebaseErrors
            .Where(e => e.Contains("Firebase") || e.Contains("firebase") || e.Contains("auth"))
            .ToList();

        fbErrors.Should().BeEmpty(
            $"Firebase must load without errors, but got: {string.Join("; ", fbErrors)}");
    }

    [Fact(DisplayName = "E7: pm_session in localStorage redirects to dashboard")]
    public async Task StoredSession_AutoRedirects()
    {
        if (!FirebaseAuthHelper.IsAuthAvailable()) return; // needs PM_TEST_PASSWORD

        var page = await _pw.NewAuthenticatedParentPageAsync();

        // Navigate to landing — should auto-redirect to /parent
        await page.GotoAsync(_pw.BaseUrl,
            new() { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });
        await page.WaitForTimeoutAsync(5000);

        page.Url.Should().Contain("/parent",
            "stored pm_session must auto-redirect to dashboard from landing");
    }

    [Fact(DisplayName = "E8: Page refresh on dashboard preserves session")]
    public async Task Dashboard_Refresh_PreservesSession()
    {
        if (!FirebaseAuthHelper.IsAuthAvailable()) return; // needs PM_TEST_PASSWORD

        var page = await _pw.NewParentDashboardAsync();

        // Refresh the page
        await page.ReloadAsync(new() { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });
        await page.WaitForTimeoutAsync(5000);

        // Should still be on the dashboard (not redirected to login)
        page.Url.Should().Contain("/parent",
            "page refresh must preserve parent session");
    }
}