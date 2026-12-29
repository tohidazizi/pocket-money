using FluentAssertions;
using Microsoft.Playwright;

namespace PocketMoney.Client.Test.E2E;

/// <summary>
/// Landing page tests (UI Spec §7.1):
/// - Landing shows "I'm a Kid" and "I'm a Parent" buttons
/// - Clicking "I'm a Parent" navigates to /login/parent
/// - Clicking "I'm a Kid" navigates to /login/child
/// - Boot redirect: valid parent session → /parent, valid child session → /child
/// </summary>
[Collection("Playwright")]
[Trait("Category", "E2E")]
public class LandingPageTests
{
    private readonly PlaywrightFixture _pw;

    public LandingPageTests(PlaywrightFixture pw) => _pw = pw;

    [Fact(DisplayName = "L1: Landing page shows Kid and Parent buttons")]
    public async Task LandingPage_ShowsNavigationButtons()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);

        await _pw.GotoAsync(page, "/");

        var bodyText = await page.InnerTextAsync("body");
        bodyText.Should().Contain("I'm a Kid", "landing page must show kid button");
        bodyText.Should().Contain("I'm a Parent", "landing page must show parent button");
        bodyText.Should().Contain("Pocket Money", "landing page must show app title");
    }

    [Fact(DisplayName = "L2: 'I'm a Parent' navigates to parent login")]
    public async Task LandingPage_ParentButton_NavigatesToLogin()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);

        await _pw.GotoAsync(page, "/");
        await page.Locator("button:has-text(\"I'm a Parent\")").ClickAsync();
        await page.WaitForURLAsync("**/login/parent", new() { Timeout = 15000 });

        page.Url.Should().Contain("/login/parent", "'I'm a Parent' button must navigate to parent login");
    }

    [Fact(DisplayName = "L3: 'I'm a Kid' navigates to child login")]
    public async Task LandingPage_KidButton_NavigatesToChildLogin()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);

        await _pw.GotoAsync(page, "/");
        await page.Locator("button:has-text(\"I'm a Kid\")").ClickAsync();
        await page.WaitForURLAsync("**/login/child", new() { Timeout = 15000 });

        page.Url.Should().Contain("/login/child", "'I'm a Kid' button must navigate to child login");
    }

    [Fact(DisplayName = "L4: Parent landing auto-redirects to /parent when authenticated")]
    public async Task LandingPage_WithParentSession_RedirectsToDashboard()
    {
        await using var session = await _pw.NewSignedInParentPageAsync();

        await _pw.GotoAsync(session.Page, "/");
        await session.Page.WaitForURLAsync("**/parent", new() { Timeout = 15000 });

        session.Page.Url.Should().Contain("/parent",
            "landing page must redirect an authenticated parent to the dashboard");
    }

    [Fact(DisplayName = "L5: Landing shows Pocket Money title")]
    public async Task LandingPage_HasTitle()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);

        await _pw.GotoAsync(page, "/");

        var title = await page.TitleAsync();
        title.Should().Be("Pocket Money");
    }

    [Fact(DisplayName = "L6: Child landing auto-redirects to /child when authenticated")]
    public async Task LandingPage_WithChildSession_RedirectsToChildDashboard()
    {
        await using var session = await _pw.NewSignedInChildPageAsync();

        await _pw.GotoAsync(session.Page, "/");
        await session.Page.WaitForURLAsync("**/child", new() { Timeout = 15000 });

        session.Page.Url.Should().Contain("/child",
            "landing page must redirect an authenticated child to the child dashboard");
    }
}
