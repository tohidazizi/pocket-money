using FluentAssertions;
using Microsoft.Playwright;

namespace PocketMoney.Client.Test.E2E;

/// <summary>
/// Parent login page tests (UI Spec §7.2):
/// - Login page shows email/password fields and Google button
/// - Email/password sign-in works (requires valid credentials)
/// - Google sign-in button is present
/// - Invalid credentials show error
/// - Invitation token parameter is carried through
/// - Post-login redirects to dashboard
/// </summary>
[Collection("Playwright")]
public class ParentLoginTests
{
    private readonly PlaywrightFixture _pw;

    public ParentLoginTests(PlaywrightFixture pw) => _pw = pw;

    /// <summary>Navigates to parent login and waits for WASM + Google Fonts.</summary>
    private static async Task GotoLoginAsync(IPage page)
    {
        await page.GotoAsync("https://client-production-ba8c.up.railway.app/login/parent",
            new() { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });
        await page.WaitForTimeoutAsync(8000);
        await page.EvaluateAsync("() => document.fonts.ready");
    }

    [Fact(DisplayName = "P1: Parent login page shows form fields")]
    public async Task ParentLoginPage_ShowsForm()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await ctx.NewPageAsync();
        await GotoLoginAsync(page);

        var bodyText = await page.InnerTextAsync("body");
        bodyText.Should().Contain("Parent Login");
        bodyText.Should().Contain("Email");
        bodyText.Should().Contain("Password");
        bodyText.Should().Contain("Continue with Google");
        bodyText.Should().Contain("Sign in");
    }

    [Fact(DisplayName = "P2: Empty email and password show validation error")]
    public async Task ParentLogin_EmptyFields_ShowsError()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await ctx.NewPageAsync();
        await GotoLoginAsync(page);

        await page.Locator("button:has-text('Sign in')").ClickAsync(new() { Force = true });
        await page.WaitForTimeoutAsync(2000);

        var bodyText = await page.InnerTextAsync("body");
        bodyText.Should().Contain("Enter your email and password",
            "empty form must show inline validation");
    }

    [Fact(DisplayName = "P3: Missing password shows validation error")]
    public async Task ParentLogin_EmailOnly_ShowsError()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await ctx.NewPageAsync();
        await GotoLoginAsync(page);

        var emailInput = page.Locator("input[type=email]");
        await emailInput.FillAsync("test@example.com");

        await page.Locator("button:has-text('Sign in')").ClickAsync(new() { Force = true });
        await page.WaitForTimeoutAsync(2000);

        var bodyText = await page.InnerTextAsync("body");
        bodyText.Should().Contain("Enter your email and password");
    }

    [Fact(DisplayName = "P4: Login page has 'Back' button that returns to landing")]
    public async Task ParentLogin_BackButton_ReturnsToLanding()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await ctx.NewPageAsync();
        await GotoLoginAsync(page);

        // MudBlazor text buttons can be unstable to Playwright's actionability
        // checks due to CSS transitions; force=true bypasses the stability gate.
        await page.Locator("button:has-text('Back')").ClickAsync(new() { Force = true });
        await page.WaitForTimeoutAsync(2000);

        page.Url.Should().NotContain("/login",
            "'Back' button must navigate away from login page");
    }

    [Fact(DisplayName = "P5: Login page shows Google sign-in button")]
    public async Task ParentLogin_HasGoogleButton()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await ctx.NewPageAsync();
        await GotoLoginAsync(page);

        var googleBtn = page.Locator("button:has-text('Continue with Google')");
        (await googleBtn.IsVisibleAsync()).Should().BeTrue(
            "Google sign-in button must be visible");
    }

    [Fact(DisplayName = "P6: Login URL with ?invite=TOKEN shows invitation chip")]
    public async Task ParentLogin_WithInviteParam_ShowsChip()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await ctx.NewPageAsync();
        await GotoLoginAsync(page);

        // Navigate again with the invite param
        await page.GotoAsync($"{_pw.BaseUrl}/login/parent?invite=test-token-123",
            new() { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });
        await page.WaitForTimeoutAsync(8000);
        await page.EvaluateAsync("() => document.fonts.ready");

        var bodyText = await page.InnerTextAsync("body");
        bodyText.Should().Contain("invitation",
            "?invite= parameter must show invitation chip");
    }
}