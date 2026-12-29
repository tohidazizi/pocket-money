using FluentAssertions;
using Microsoft.Playwright;

namespace PocketMoney.Client.Test.E2E;

/// <summary>
/// Post-login child dashboard & security tests (FR-C2, FR-C3, UI Spec §3.3).
/// </summary>
[Collection("Playwright")]
[Trait("Category", "E2E")]
public class ChildDashboardTests
{
    private readonly PlaywrightFixture _pw;

    public ChildDashboardTests(PlaywrightFixture pw) => _pw = pw;

    [Fact(DisplayName = "CD1: Child dashboard shows balance, currency, and parent-logged transactions")]
    public async Task ChildDashboard_ShowsBalanceAndTransactions()
    {
        await using var session = await _pw.NewSignedInChildPageAsync(
            childName: "Luna",
            currencyKey: "USD",
            initialCreditAmount: 15.50m,
            initialCreditReason: "Weekly allowance");

        await session.Page.Locator("text=Weekly allowance").WaitForAsync(new() { Timeout = 15000 });

        var bodyText = await session.Page.InnerTextAsync("body");
        bodyText.Should().Contain("Luna's money");
        bodyText.Should().Contain("15.50");
        bodyText.Should().Contain("My activity");
        bodyText.Should().Contain("Weekly allowance");
    }

    [Fact(DisplayName = "CD2: Session separation — child dashboard has no parent controls")]
    public async Task ChildDashboard_HasNoParentControls()
    {
        await using var session = await _pw.NewSignedInChildPageAsync(childName: "Milo");

        (await session.Page.Locator("[aria-label='Household menu']").CountAsync()).Should().Be(0);
        (await session.Page.Locator("button:has-text('Add child')").CountAsync()).Should().Be(0);
        (await session.Page.InnerTextAsync("body")).Should().NotContain("I'm a Parent");
    }

    [Fact(DisplayName = "CD3: Page reload on /child preserves child session")]
    public async Task ChildDashboard_Reload_PreservesSession()
    {
        await using var session = await _pw.NewSignedInChildPageAsync(childName: "Zoe");

        await session.Page.ReloadAsync(new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 30000 });
        await PlaywrightFixture.WaitForBlazorReadyAsync(session.Page);
        await session.Page.Locator(".pm-balance-hero").WaitForAsync(new() { Timeout = 15000 });

        session.Page.Url.Should().Contain("/child", "reloading /child must preserve the child session");
        (await session.Page.InnerTextAsync("body")).Should().Contain("Zoe's money");
    }

    [Fact(DisplayName = "CD4: Unauthenticated direct access to /child redirects to landing")]
    public async Task ChildDashboard_Unauthenticated_RedirectsToLanding()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);

        await _pw.GotoAsync(page, "/child");
        await page.Locator("text=I'm a Kid").WaitForAsync(new() { Timeout = 15000 });

        page.Url.Should().NotContain("/child");
    }

    [Fact(DisplayName = "CD5: Parent PIN reset revokes active child session (401 redirects to /login/child)")]
    public async Task ChildDashboard_AfterParentResetsPin_ReloadRedirectsToChildLogin()
    {
        await using var session = await _pw.NewSignedInChildPageAsync(childName: "Owen");

        // Parent resets PIN → rotates child security stamp server-side.
        var newPin = session.Child.InitialPin == "4321" ? "5678" : "4321";
        await _pw.Api.ResetChildPinAsync(session.Parent.IdToken, session.Child.Id, newPin);

        // Reloading /child calls GET /children/me with old JWT → 401 security_stamp_mismatch → /login/child.
        await session.Page.ReloadAsync(new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 30000 });
        await PlaywrightFixture.WaitForBlazorReadyAsync(session.Page);
        await session.Page.WaitForURLAsync("**/login/child", new() { Timeout = 20000 });

        session.Page.Url.Should().Contain("/login/child",
            "revoked child session must redirect to child login");
    }
}
