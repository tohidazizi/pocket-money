using FluentAssertions;
using Microsoft.Playwright;

namespace PocketMoney.Client.Test.E2E;

/// <summary>
/// Responsive design tests (UI Spec §2, NFR-2).
/// </summary>
[Collection("Playwright")]
[Trait("Category", "E2E")]
public class ResponsiveDesignTests
{
    private readonly PlaywrightFixture _pw;

    public ResponsiveDesignTests(PlaywrightFixture pw) => _pw = pw;

    [Fact(DisplayName = "R1: Mobile viewport (< 768px) shows bottom navigation")]
    public async Task Mobile_HasBottomNavigation()
    {
        await using var session = await _pw.NewSignedInParentPageAsync();

        await session.Page.SetViewportSizeAsync(375, 812);
        await session.Page.ReloadAsync(new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 30000 });
        await PlaywrightFixture.WaitForBlazorReadyAsync(session.Page);
        await PlaywrightFixture.WaitForParentDashboardLoadedAsync(session.Page);

        var bottomNav = session.Page.Locator(".pm-bottom-nav");
        await bottomNav.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 15000 });
        (await bottomNav.IsVisibleAsync()).Should().BeTrue("mobile viewport must show bottom navigation");
    }

    [Fact(DisplayName = "R2: Desktop viewport shows navigation rail")]
    public async Task Desktop_HasNavigationRail()
    {
        await using var session = await _pw.NewSignedInParentPageAsync();

        await session.Page.SetViewportSizeAsync(1280, 900);
        var navRail = session.Page.Locator(".pm-rail");
        await navRail.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 15000 });
        (await navRail.IsVisibleAsync()).Should().BeTrue("desktop viewport must show navigation rail");
    }

    [Fact(DisplayName = "R3: Landing page is responsive at mobile width")]
    public async Task LandingPage_Mobile_RendersCorrectly()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);
        await page.SetViewportSizeAsync(375, 812);
        await _pw.GotoAsync(page, "/");

        var bodyText = await page.InnerTextAsync("body");
        bodyText.Should().Contain("Pocket Money");
        bodyText.Should().Contain("I'm a Kid");
        bodyText.Should().Contain("I'm a Parent");
    }

    [Fact(DisplayName = "R4: Tablet viewport (≥ 768px) shows navigation rail")]
    public async Task Tablet_HasNavRail()
    {
        await using var session = await _pw.NewSignedInParentPageAsync();

        await session.Page.SetViewportSizeAsync(768, 1024);
        await session.Page.ReloadAsync(new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 30000 });
        await PlaywrightFixture.WaitForBlazorReadyAsync(session.Page);
        await PlaywrightFixture.WaitForParentDashboardLoadedAsync(session.Page);

        var navRail = session.Page.Locator(".pm-rail");
        await navRail.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 15000 });
        (await navRail.IsVisibleAsync()).Should().BeTrue("tablet viewport must show navigation rail");
    }
}
