using FluentAssertions;
using Microsoft.Playwright;

namespace PocketMoney.Client.Test.E2E;

/// <summary>
/// Error handling & security tests (UI Spec §6, SRS NFR-4):
/// - 404 Not Found page & SPA fallback
/// - Unauthenticated route redirects
/// - Default real Firebase JS loading (when Test Auth is off)
/// - Session persistence across reload & auto-redirect from /
/// - Parent idle lock overlay, wrong/right PIN unlock, and Sign out escape hatch
/// </summary>
[Collection("Playwright")]
[Trait("Category", "E2E")]
public class ErrorHandlingAndSecurityTests
{
    private readonly PlaywrightFixture _pw;

    public ErrorHandlingAndSecurityTests(PlaywrightFixture pw) => _pw = pw;

    [Fact(DisplayName = "E1: Unknown routes show Not Found page")]
    public async Task NotFound_Page_Renders()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);

        await _pw.GotoAsync(page, "/nonexistent-page-xyz");

        var bodyText = await page.InnerTextAsync("body");
        bodyText.Should().ContainAny("Not Found", "not exist", "Sorry");
    }

    [Fact(DisplayName = "E2: SPA fallback serves index.html for unknown routes")]
    public async Task NotFound_IsSpaFallback()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);

        var response = await page.GotoAsync($"{_pw.BaseUrl}/this-does-not-exist",
            new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 30000 });

        response!.Status.Should().Be(200, "SPA must serve index.html for unknown routes");
    }

    [Fact(DisplayName = "E3: Direct access to /parent without auth redirects to login")]
    public async Task Unauthenticated_Redirects_Parent()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);

        await _pw.GotoAsync(page, "/parent");
        await page.WaitForURLAsync("**/login/parent", new() { Timeout = 15000 });

        page.Url.Should().Contain("/login/parent", "must redirect unauthenticated parent access");
    }

    [Fact(DisplayName = "E4: Direct access to /parent/children/{id} without auth redirects")]
    public async Task Unauthenticated_Redirects_ChildDetail()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);

        await _pw.GotoAsync(page, $"/parent/children/{Guid.NewGuid()}");
        await page.WaitForURLAsync("**/login/parent", new() { Timeout = 15000 });

        page.Url.Should().Contain("/login/parent", "must redirect unauthenticated child detail access");
    }

    [Fact(DisplayName = "E5: App shows correct page title")]
    public async Task App_HasCorrectTitle()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);

        await _pw.GotoAsync(page, "/");

        var title = await page.TitleAsync();
        title.Should().Be("Pocket Money");
    }

    [Fact(DisplayName = "E6: Default (non-test-auth) client loads Firebase JS without errors")]
    public async Task LandingPage_FirebaseJsLoads()
    {
        // Explicitly disable Test Auth interception to verify the default production/manual JS boot path.
        await using var ctx = await _pw.NewContextAsync(enableTestAuth: false);
        var page = await PlaywrightFixture.NewPageAsync(ctx);

        var firebaseErrors = new List<string>();
        page.Console += (_, e) =>
        {
            if (e.Type == "error") firebaseErrors.Add(e.Text);
        };

        await _pw.GotoAsync(page, "/");

        var hasFirebaseSdk = await page.EvaluateAsync<bool>(
            "() => typeof window.firebase !== 'undefined'");
        var hasPmFirebase = await page.EvaluateAsync<bool>(
            "() => typeof window.pmFirebase !== 'undefined'");

        hasFirebaseSdk.Should().BeTrue("Firebase compat SDK must be loaded");
        hasPmFirebase.Should().BeTrue("window.pmFirebase must be exposed for Blazor JSInterop");

        var fbErrors = firebaseErrors
            .Where(e => e.Contains("Firebase", StringComparison.OrdinalIgnoreCase)
                     || e.Contains("auth", StringComparison.OrdinalIgnoreCase))
            .ToList();

        fbErrors.Should().BeEmpty(
            $"Firebase must load without errors, but got: {string.Join("; ", fbErrors)}");
    }

    [Fact(DisplayName = "E7: Stored parent session auto-redirects from / to /parent")]
    public async Task StoredSession_AutoRedirects()
    {
        await using var session = await _pw.NewSignedInParentPageAsync();

        await _pw.GotoAsync(session.Page, "/");
        await session.Page.WaitForURLAsync("**/parent", new() { Timeout = 15000 });

        session.Page.Url.Should().Contain("/parent",
            "stored parent session must auto-redirect to dashboard from landing");
    }

    [Fact(DisplayName = "E8: Page refresh on /parent preserves parent session")]
    public async Task Dashboard_Refresh_PreservesSession()
    {
        await using var session = await _pw.NewSignedInParentPageAsync(householdName: "Reload Family");

        await session.Page.ReloadAsync(new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 30000 });
        await PlaywrightFixture.WaitForBlazorReadyAsync(session.Page);
        await PlaywrightFixture.WaitForParentDashboardLoadedAsync(session.Page);

        session.Page.Url.Should().Contain("/parent", "page refresh must preserve parent session");
        (await session.Page.InnerTextAsync("body")).Should().Contain("Reload Family");
    }

    [Fact(DisplayName = "E9: Stale pm_parent_locked flag without an active session shows no overlay")]
    public async Task StaleParentLockFlag_WithoutSession_ShowsNoOverlayAndIsScrubbed()
    {
        await using var ctx = await _pw.NewContextAsync();
        await ctx.AddInitScriptAsync("""
            (() => {
                if (!sessionStorage.getItem('seeded_stale_lock')) {
                    localStorage.setItem('pm_parent_locked', 'true');
                    sessionStorage.setItem('seeded_stale_lock', '1');
                }
            })()
            """);
        var page = await PlaywrightFixture.NewPageAsync(ctx);

        await _pw.GotoAsync(page, "/login/child");
        (await page.Locator(".pm-idle-overlay").CountAsync()).Should().Be(0,
            "child login must never render the parent idle-lock overlay");

        await _pw.GotoAsync(page, "/");
        (await page.Locator(".pm-idle-overlay").CountAsync()).Should().Be(0,
            "landing page without a parent session must never render the parent idle-lock overlay");

        var flagAfterLanding = await page.EvaluateAsync<string?>(
            "() => localStorage.getItem('pm_parent_locked')");
        flagAfterLanding.Should().BeNull("RestoreSessionAsync must scrub stale pm_parent_locked flags");
    }

    [Fact(DisplayName = "E10: Parent idle lock engages on timeout, survives /, rejects wrong PIN, unlocks with right PIN, and Sign out clears it")]
    public async Task ParentIdleLock_EngagesSurvivesLandingUnlockAndSignOutWork()
    {
        await using var session = await _pw.NewSignedInParentPageAsync(
            parentPin: "2580",
            idleTimeoutSecondsOverride: 2);

        var page = session.Page;

        // 1. Wait past the 2s override without generating user activity.
        await page.WaitForSelectorAsync(".pm-idle-overlay", new() { Timeout = 10000 });
        (await page.InnerTextAsync(".pm-idle-overlay")).Should().Contain("Parent Locked");

        var persisted = await page.EvaluateAsync<string?>(
            "() => localStorage.getItem('pm_parent_locked')");
        persisted.Should().Be("true", "engaging the idle lock must persist pm_parent_locked");

        // 2. Navigating to / must NOT bypass the lock (C3).
        await _pw.GotoAsync(page, "/");
        await page.WaitForSelectorAsync(".pm-idle-overlay", new() { Timeout = 10000 });
        page.Url.Should().Contain("/parent");

        // 3. Wrong Parent PIN shows error and keeps overlay active.
        var overlayPinPad = page.Locator(".pm-idle-overlay .pm-pinpad");
        await PlaywrightFixture.TapPinPadAsync(page, "0000", overlayPinPad);
        await page.Locator(".pm-idle-overlay:has-text('Wrong PIN. Try again.')").WaitForAsync(new() { Timeout = 10000 });

        // 4. Correct Parent PIN unlocks the overlay.
        await PlaywrightFixture.TapPinPadAsync(page, "2580", overlayPinPad);
        await page.Locator(".pm-idle-overlay").WaitForAsync(new() { State = WaitForSelectorState.Detached, Timeout = 15000 });
        (await page.EvaluateAsync<string?>("() => localStorage.getItem('pm_parent_locked')")).Should().BeNull();

        // 5. Wait for lock again, then verify Sign out escape hatch clears the lock and returns to /.
        await page.WaitForSelectorAsync(".pm-idle-overlay", new() { Timeout = 10000 });
        await page.Locator(".pm-idle-overlay button:has-text('Sign out')").ClickAsync();
        await page.Locator("text=I'm a Parent").WaitForAsync(new() { Timeout = 15000 });

        (await page.Locator(".pm-idle-overlay").CountAsync()).Should().Be(0);
        page.Url.Should().NotContain("/parent");
        (await page.EvaluateAsync<string?>("() => localStorage.getItem('pm_parent_locked')")).Should().BeNull();
    }
}
