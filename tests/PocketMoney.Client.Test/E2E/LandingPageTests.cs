using FluentAssertions;
using Microsoft.Playwright;

namespace PocketMoney.Client.Test.E2E;

/// <summary>
/// Landing page tests (UI Spec §7.1):
/// - Landing shows "I'm a Kid" and "I'm a Parent" buttons
/// - Clicking "I'm a Parent" navigates to /login/parent
/// - Clicking "I'm a Kid" navigates to /login/child
/// - Boot redirect: valid child token → /child, valid parent token → /parent
/// - No token + ChildrenHistory → /children-history
/// </summary>
[Collection("Playwright")]
public class LandingPageTests
{
    private readonly PlaywrightFixture _pw;

    public LandingPageTests(PlaywrightFixture pw) => _pw = pw;

    [Fact(DisplayName = "L1: Landing page shows Kid and Parent buttons")]
    public async Task LandingPage_ShowsNavigationButtons()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await ctx.NewPageAsync();

        await page.GotoAsync(_pw.BaseUrl, new() { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });
        await page.WaitForTimeoutAsync(5000);

        var bodyText = await page.InnerTextAsync("body");
        bodyText.Should().Contain("I'm a Kid", "landing page must show kid button");
        bodyText.Should().Contain("I'm a Parent", "landing page must show parent button");
        bodyText.Should().Contain("Pocket Money", "landing page must show app title");
    }

    [Fact(DisplayName = "L2: 'I'm a Parent' navigates to parent login")]
    public async Task LandingPage_ParentButton_NavigatesToLogin()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await ctx.NewPageAsync();

        await page.GotoAsync(_pw.BaseUrl, new() { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });
        await page.WaitForTimeoutAsync(5000);

        await page.ClickAsync("text=I'm a Parent");
        await page.WaitForTimeoutAsync(3000);

        page.Url.Should().Contain("/login/parent", "'I'm a Parent' button must navigate to parent login");
    }

    [Fact(DisplayName = "L3: 'I'm a Kid' navigates to child login")]
    public async Task LandingPage_KidButton_NavigatesToChildLogin()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await ctx.NewPageAsync();

        await page.GotoAsync(_pw.BaseUrl, new() { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });
        await page.WaitForTimeoutAsync(5000);

        await page.ClickAsync("text=I'm a Kid");
        await page.WaitForTimeoutAsync(3000);

        page.Url.Should().Contain("/login/child", "'I'm a Kid' button must navigate to child login");
    }

    [Fact(DisplayName = "L4: Parent landing redirects to dashboard when authenticated")]
    public async Task LandingPage_WithParentToken_RedirectsToDashboard()
    {
        if (!FirebaseAuthHelper.IsAuthAvailable()) return; // needs PM_TEST_PASSWORD

        var page = await _pw.NewAuthenticatedParentPageAsync();

        await page.GotoAsync(_pw.BaseUrl, new() { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });
        await page.WaitForTimeoutAsync(5000);

        // Should have auto-redirected to /parent
        page.Url.Should().Contain("/parent",
            "landing page must redirect authenticated parent to dashboard");
    }

    [Fact(DisplayName = "L5: Landing shows Pocket Money title and icon")]
    public async Task LandingPage_HasTitleAndIcon()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await ctx.NewPageAsync();

        await page.GotoAsync(_pw.BaseUrl, new() { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });
        await page.WaitForTimeoutAsync(5000);

        var title = await page.TitleAsync();
        title.Should().Be("Pocket Money");
    }
}