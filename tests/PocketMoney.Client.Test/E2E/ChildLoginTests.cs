using FluentAssertions;
using Microsoft.Playwright;

namespace PocketMoney.Client.Test.E2E;

/// <summary>
/// Child login tests (UI Spec §3, SRS FR-C1, FR-C2):
/// Covers both FAILED login scenarios (incomplete Account ID, unknown Account ID,
/// wrong PIN, 3-failure 423 lockout, parent-locked 423) and SUCCESSFUL login
/// scenarios (full Account ID + PinPad login, ChildrenHistory PIN-only re-login).
/// </summary>
[Collection("Playwright")]
[Trait("Category", "E2E")]
public class ChildLoginTests
{
    private readonly PlaywrightFixture _pw;

    public ChildLoginTests(PlaywrightFixture pw) => _pw = pw;

    [Fact(DisplayName = "C1: Child login page shows 5 Account ID boxes and PIN pad")]
    public async Task ChildLoginPage_ShowsAccountIdInputsAndPinPad()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);

        await _pw.GotoAsync(page, "/login/child");
        await page.Locator("#aid-0").WaitForAsync(new() { Timeout = 15000 });

        var bodyText = await page.InnerTextAsync("body");
        bodyText.Should().Contain("Kid Login");
        bodyText.Should().Contain("Account ID");

        (await page.Locator(".pm-aid-row input").CountAsync()).Should().Be(5);
        (await page.Locator(".pm-pinpad button").CountAsync()).Should().Be(12);
    }

    [Fact(DisplayName = "C2: Failed login — incomplete Account ID with 4 PIN taps shows validation error")]
    public async Task ChildLogin_IncompleteAccountId_ShowsValidationError()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);

        await _pw.GotoAsync(page, "/login/child");
        await PlaywrightFixture.EnterAccountIdAsync(page, "AB");
        await PlaywrightFixture.TapPinPadAsync(page, "1234");

        await page.Locator("text=Enter all 5 characters of your Account ID.").WaitForAsync(new() { Timeout = 10000 });
        page.Url.Should().Contain("/login/child");
    }

    [Fact(DisplayName = "C3: Child login page has 'Back' navigation to landing")]
    public async Task ChildLogin_BackButton_ReturnsToLanding()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);

        await _pw.GotoAsync(page, "/login/child");
        var backBtn = page.Locator("button:has-text('Back')");
        await backBtn.WaitForAsync(new() { Timeout = 15000 });
        await backBtn.ClickAsync(new() { Force = true });

        await page.Locator("text=I'm a Kid").WaitForAsync(new() { Timeout = 15000 });
        page.Url.Should().NotContain("/login/child");
    }

    [Fact(DisplayName = "C4: Failed login — unknown Account ID and PIN shows 'Wrong Account ID or PIN.'")]
    public async Task ChildLogin_UnknownAccount_ShowsInvalidCredentialsError()
    {
        await _pw.Api.ResetIpBanAsync();
        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);

        // Valid Base-31 characters (no O, I, S, U, Q) that do not match a child.
        await _pw.SubmitChildLoginAsync(page, "ZZZZZ", "0000");

        await page.Locator("text=Wrong Account ID or PIN.").WaitForAsync(new() { Timeout = 15000 });
        page.Url.Should().Contain("/login/child");
    }

    [Fact(DisplayName = "C5: ChildrenHistory page redirects to / when empty")]
    public async Task ChildrenHistory_Empty_RedirectsToHome()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);

        await _pw.GotoAsync(page, "/children-history");
        await page.Locator("text=I'm a Kid").WaitForAsync(new() { Timeout = 15000 });

        page.Url.Should().NotContain("/children-history",
            "empty history must redirect to landing page");
    }

    [Fact(DisplayName = "C6: Failed login — real child Account ID with wrong PIN shows 'Wrong Account ID or PIN.'")]
    public async Task ChildLogin_ValidAccountWrongPin_ShowsError()
    {
        await _pw.Api.ResetIpBanAsync();
        var parentEmail = _pw.NewUniqueEmail("child-wrongpin");
        var parent = await _pw.Api.EnsureOnboardedParentAsync(parentEmail);
        var child = await _pw.Api.CreateChildAsync(parent.IdToken, "Leo");
        var wrongPin = child.InitialPin == "9999" ? "0000" : "9999";

        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);

        await _pw.SubmitChildLoginAsync(page, child.AccountId, wrongPin);

        await page.Locator("text=Wrong Account ID or PIN.").WaitForAsync(new() { Timeout = 15000 });
        page.Url.Should().Contain("/login/child");
    }

    [Fact(DisplayName = "C7: Successful login — valid Account ID and PIN lands on /child dashboard")]
    public async Task ChildLogin_ValidCredentials_LandsOnChildDashboard()
    {
        await _pw.Api.ResetIpBanAsync();
        var parentEmail = _pw.NewUniqueEmail("child-ok");
        var parent = await _pw.Api.EnsureOnboardedParentAsync(parentEmail);
        var child = await _pw.Api.CreateChildAsync(parent.IdToken, "Aria");

        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);

        await _pw.SubmitChildLoginAsync(page, child.AccountId, child.InitialPin);
        await page.WaitForURLAsync("**/child", new() { Timeout = 25000 });
        await page.Locator(".pm-balance-hero").WaitForAsync(new() { Timeout = 15000 });

        var bodyText = await page.InnerTextAsync("body");
        bodyText.Should().Contain("Aria's money");
    }

    [Fact(DisplayName = "C8: Failed login — 3 wrong PINs trigger 423 lockout countdown")]
    public async Task ChildLogin_ThreeWrongPins_LocksAccountWithCountdown()
    {
        await _pw.Api.ResetIpBanAsync();
        try
        {
            var parentEmail = _pw.NewUniqueEmail("child-lockout");
            var parent = await _pw.Api.EnsureOnboardedParentAsync(parentEmail);
            var child = await _pw.Api.CreateChildAsync(parent.IdToken, "Noah");
            var wrongPin = child.InitialPin == "1111" ? "2222" : "1111";

            await using var ctx = await _pw.NewContextAsync();
            var page = await PlaywrightFixture.NewPageAsync(ctx);

            await _pw.GotoAsync(page, "/login/child");
            await PlaywrightFixture.EnterAccountIdAsync(page, child.AccountId);

            // 3 wrong attempts trigger tier 1 (5 min lockout); 4th attempt returns 423 Locked.
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                await PlaywrightFixture.TapPinPadAsync(page, wrongPin);
                await page.Locator("text=Wrong Account ID or PIN.").WaitForAsync(new() { Timeout = 15000 });
            }

            // Next attempt (even with correct PIN) must return 423 Account locked.
            await PlaywrightFixture.TapPinPadAsync(page, child.InitialPin);
            await page.Locator("text=Account locked. Try again in").WaitForAsync(new() { Timeout = 15000 });

            page.Url.Should().Contain("/login/child");
        }
        finally
        {
            await _pw.Api.ResetIpBanAsync();
        }
    }

    [Fact(DisplayName = "C9: Failed login — parent-locked child cannot log in even with correct PIN")]
    public async Task ChildLogin_ParentLockedAccount_ShowsPermanentLockError()
    {
        await _pw.Api.ResetIpBanAsync();
        try
        {
            var parentEmail = _pw.NewUniqueEmail("child-manlock");
            var parent = await _pw.Api.EnsureOnboardedParentAsync(parentEmail);
            var child = await _pw.Api.CreateChildAsync(parent.IdToken, "Maya");
            await _pw.Api.SetChildLockAsync(parent.IdToken, child.Id, locked: true);

            await using var ctx = await _pw.NewContextAsync();
            var page = await PlaywrightFixture.NewPageAsync(ctx);

            await _pw.SubmitChildLoginAsync(page, child.AccountId, child.InitialPin);
            await page.Locator("text=Account locked. Ask a parent to unlock it.").WaitForAsync(new() { Timeout = 15000 });

            page.Url.Should().Contain("/login/child");
        }
        finally
        {
            await _pw.Api.ResetIpBanAsync();
        }
    }

    [Fact(DisplayName = "C10: Successful re-login — logout populates /children-history and PIN-only login re-enters /child")]
    public async Task ChildLogin_ViaChildrenHistory_PinOnlyReLoginSucceeds()
    {
        await _pw.Api.ResetIpBanAsync();
        await using var session = await _pw.NewSignedInChildPageAsync(childName: "Sam");

        // Log out from child dashboard → "/" redirects to /children-history because history is populated.
        await session.Page.Locator("[aria-label='Log out']").ClickAsync();
        await session.Page.WaitForURLAsync("**/children-history", new() { Timeout = 15000 });

        var historyText = await session.Page.InnerTextAsync("body");
        historyText.Should().Contain("Who's logging in?");
        historyText.Should().Contain("Sam");
        historyText.Should().Contain(session.Child.AccountId);

        // Pick Sam → navigates to PIN-only /login/child/{accountId}
        await session.Page.Locator($".pm-timeline-row:has-text('Sam')").ClickAsync();
        await session.Page.WaitForURLAsync($"**/login/child/{session.Child.AccountId}", new() { Timeout = 15000 });
        (await session.Page.InnerTextAsync("body")).Should().Contain("Hi Sam!");

        // Account ID boxes must NOT render in PIN-only mode.
        (await session.Page.Locator("#aid-0").CountAsync()).Should().Be(0);

        await PlaywrightFixture.TapPinPadAsync(session.Page, session.Child.InitialPin);
        await session.Page.WaitForURLAsync("**/child", new() { Timeout = 25000 });
        await session.Page.Locator(".pm-balance-hero").WaitForAsync(new() { Timeout = 15000 });
        (await session.Page.InnerTextAsync("body")).Should().Contain("Sam's money");
    }
}
