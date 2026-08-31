using FluentAssertions;
using Microsoft.Playwright;

namespace PocketMoney.Client.Test.E2E;

/// <summary>
/// Responsive design tests (UI Spec §2, NFR-2).
/// Auth-requiring tests skip gracefully when PM_TEST_PASSWORD is not set.
/// </summary>
[Collection("Playwright")]
public class ResponsiveDesignTests
{
    private readonly PlaywrightFixture _pw;
    public ResponsiveDesignTests(PlaywrightFixture pw) => _pw = pw;
    private static bool SkipAuth() => !FirebaseAuthHelper.IsAuthAvailable();

    [Fact(DisplayName = "R1: Mobile viewport shows bottom navigation")]
    public async Task Mobile_HasBottomNavigation()
    {
        if (SkipAuth()) return;
        var page = await _pw.NewParentDashboardAsync();
        await page!.SetViewportSizeAsync(375, 812);
        await page.ReloadAsync(new() { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });
        await page.WaitForTimeoutAsync(3000);
        var bottomNav = page.Locator(".pm-bottom-nav");
        (await bottomNav.IsVisibleAsync()).Should().BeTrue("mobile viewport must show bottom navigation");
    }

    [Fact(DisplayName = "R2: Desktop viewport shows navigation rail")]
    public async Task Desktop_HasNavigationRail()
    {
        if (SkipAuth()) return;
        var page = await _pw.NewParentDashboardAsync();
        await page!.SetViewportSizeAsync(1280, 900);
        var navRail = page.Locator(".pm-rail");
        (await navRail.IsVisibleAsync()).Should().BeTrue("desktop viewport must show navigation rail");
    }

    [Fact(DisplayName = "R3: Landing page is responsive at mobile width")]
    public async Task LandingPage_Mobile_RendersCorrectly()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await ctx.NewPageAsync();
        await page.SetViewportSizeAsync(375, 812);
        await page.GotoAsync(_pw.BaseUrl, new() { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });
        await page.WaitForTimeoutAsync(5000);
        var bodyText = await page.InnerTextAsync("body");
        bodyText.Should().Contain("Pocket Money");
        bodyText.Should().Contain("I'm a Kid");
        bodyText.Should().Contain("I'm a Parent");
    }

    [Fact(DisplayName = "R4: Tablet viewport (≥ 768px) shows nav rail")]
    public async Task Tablet_HasNavRail()
    {
        if (SkipAuth()) return;
        var page = await _pw.NewParentDashboardAsync();
        await page!.SetViewportSizeAsync(768, 1024);
        await page.ReloadAsync(new() { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });
        await page.WaitForTimeoutAsync(3000);
        var navRail = page.Locator(".pm-rail");
        (await navRail.IsVisibleAsync()).Should().BeTrue("tablet viewport must show navigation rail");
    }
}