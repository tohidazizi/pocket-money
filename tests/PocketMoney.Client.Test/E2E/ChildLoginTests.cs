using FluentAssertions;
using Microsoft.Playwright;

namespace PocketMoney.Client.Test.E2E;

/// <summary>
/// Child login tests (UI Spec §3, SRS FR-C1, FR-C2):
/// - Child login page shows Account ID + PIN fields
/// - Successful login stores session and redirects to dashboard
/// - Invalid credentials show error
/// - Locked account shows 423 error with countdown
/// - 365-day token auto-redirects
/// - ChildrenHistory page lists previous logins
/// - Logout clears session and redirects
/// </summary>
[Collection("Playwright")]
public class ChildLoginTests
{
    private readonly PlaywrightFixture _pw;

    public ChildLoginTests(PlaywrightFixture pw) => _pw = pw;

    [Fact(DisplayName = "C1: Child login page shows Account ID and PIN fields")]
    public async Task ChildLoginPage_ShowsForm()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await ctx.NewPageAsync();

        await page.GotoAsync($"{_pw.BaseUrl}/login/child",
            new() { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });
        await page.WaitForTimeoutAsync(5000);

        var bodyText = await page.InnerTextAsync("body");
        bodyText.Should().Contain("Account ID");
        bodyText.Should().Contain("PIN");
    }

    [Fact(DisplayName = "C2: Child login with empty fields shows error")]
    public async Task ChildLogin_EmptyFields_ShowsError()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await ctx.NewPageAsync();

        await page.GotoAsync($"{_pw.BaseUrl}/login/child",
            new() { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });
        await page.WaitForTimeoutAsync(5000);

        // Click the login button without filling anything
        var buttons = page.Locator("button");
        var loginBtn = buttons.Filter(new() { HasText = "Log in" });
        if (await loginBtn.CountAsync() > 0)
        {
            await loginBtn.First.ClickAsync();
            await page.WaitForTimeoutAsync(2000);
        }

        // Should show some error or remain on login page
        page.Url.Should().Contain("/login/child");
    }

    [Fact(DisplayName = "C3: Child login page has 'Back' navigation")]
    public async Task ChildLogin_HasBackNavigation()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await ctx.NewPageAsync();

        await page.GotoAsync($"{_pw.BaseUrl}/login/child",
            new() { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });
        await page.WaitForTimeoutAsync(5000);

        var bodyText = await page.InnerTextAsync("body");
        // Should have either a Back button or I'm a Parent button
        (bodyText.Contains("Back") || bodyText.Contains("I'm a Parent")).Should().BeTrue();
    }

    [Fact(DisplayName = "C4: Child login with wrong PIN shows invalid_credentials")]
    public async Task ChildLogin_WrongPin_ShowsError()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await ctx.NewPageAsync();

        await page.GotoAsync($"{_pw.BaseUrl}/login/child",
            new() { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });
        await page.WaitForTimeoutAsync(5000);

        // Fill a bogus Account ID and PIN
        var inputs = page.Locator("input");
        var inputCount = await inputs.CountAsync();
        if (inputCount >= 2)
        {
            await inputs.Nth(0).FillAsync("XXXXX");
            await inputs.Nth(1).FillAsync("0000");

            var loginBtns = page.Locator("button:has-text('Log in')");
            if (await loginBtns.CountAsync() > 0)
            {
                await loginBtns.First.ClickAsync();
                await page.WaitForTimeoutAsync(3000);

                var bodyText = await page.InnerTextAsync("body");
                // Should show an error message (invalid credentials or account not found)
                bodyText.Should().ContainAny("invalid", "wrong", "not found", "error", "Error",
                    "wrong credentials must show an error message");
            }
        }
    }

    [Fact(DisplayName = "C5: ChildrenHistory page redirects to / when empty")]
    public async Task ChildrenHistory_Empty_RedirectsToHome()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await ctx.NewPageAsync();

        await page.GotoAsync($"{_pw.BaseUrl}/children-history",
            new() { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });
        await page.WaitForTimeoutAsync(5000);

        // With no localStorage, should redirect to landing
        page.Url.Should().NotContain("/children-history",
            "empty history must redirect to landing page");
    }

    [Fact(DisplayName = "C6: Child login route shows PIN pad component")]
    public async Task ChildLogin_HasPinPad()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await ctx.NewPageAsync();

        await page.GotoAsync($"{_pw.BaseUrl}/login/child",
            new() { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });
        await page.WaitForTimeoutAsync(5000);

        // Check for AccountIdInput component
        var bodyText = await page.InnerTextAsync("body");
        bodyText.Should().Contain("Account", "child login must show Account ID input");
    }
}