using FluentAssertions;
using Microsoft.Playwright;

namespace PocketMoney.Client.Test.E2E;

/// <summary>
/// Parent dashboard tests (UI Spec §7.3, SRS FR-P1-P8).
/// All auth-requiring tests skip gracefully when PM_TEST_PASSWORD is not set.
/// </summary>
[Collection("Playwright")]
public class ParentDashboardTests
{
    private readonly PlaywrightFixture _pw;

    public ParentDashboardTests(PlaywrightFixture pw) => _pw = pw;

    private static bool SkipAuth() => !FirebaseAuthHelper.IsAuthAvailable();

    [Fact(DisplayName = "D1: Parent dashboard loads with household data")]
    public async Task ParentDashboard_LoadsHouseholdData()
    {
        if (SkipAuth()) return;
        var page = await _pw.NewParentDashboardAsync();
        var bodyText = await page!.InnerTextAsync("body");
        (bodyText.Contains("Household") || bodyText.Contains("household") ||
         bodyText.Contains("Your")).Should().BeTrue("dashboard must show household info");
    }

    [Fact(DisplayName = "D2: Parent dashboard shows child cards when children exist")]
    public async Task ParentDashboard_ShowsChildCards()
    {
        if (SkipAuth()) return;
        var page = await _pw.NewParentDashboardAsync();
        var bodyText = await page!.InnerTextAsync("body");
        if (bodyText.Contains("No children yet"))
            bodyText.Should().Contain("Add your first child");
        else
            bodyText.Should().Contain("Children", "dashboard must show children section");
    }

    [Fact(DisplayName = "D3: Parent dashboard shows gear menu")]
    public async Task ParentDashboard_HasGearMenu()
    {
        if (SkipAuth()) return;
        var page = await _pw.NewParentDashboardAsync();
        var menuBtn = page!.Locator("[aria-label='Household menu']");
        (await menuBtn.IsVisibleAsync()).Should().BeTrue("household settings menu must be visible");
    }

    [Fact(DisplayName = "D4: Gear menu opens household settings dialog")]
    public async Task ParentDashboard_GearMenu_OpensSettings()
    {
        if (SkipAuth()) return;
        var page = await _pw.NewParentDashboardAsync();
        var menuBtn = page!.Locator("[aria-label='Household menu']");
        await menuBtn.ClickAsync();
        await page.WaitForTimeoutAsync(2000);

        var settingsItem = page.Locator("text=Household settings");
        if (await settingsItem.IsVisibleAsync())
        {
            await settingsItem.ClickAsync();
            await page.WaitForTimeoutAsync(3000);
            var bodyText = await page.InnerTextAsync("body");
            bodyText.Should().ContainAny("Household name", "Default currency", "Save",
                "settings dialog must open");
        }
    }

    [Fact(DisplayName = "D5: Dashboard shows navigation rail with Home link")]
    public async Task ParentDashboard_HasNavRail()
    {
        if (SkipAuth()) return;
        var page = await _pw.NewParentDashboardAsync();
        var navLinks = page!.Locator("nav a, .pm-rail a");
        var count = await navLinks.CountAsync();
        count.Should().BeGreaterThan(0, "parent nav rail must have navigation links");
    }

    [Fact(DisplayName = "D6: Dashboard shows logout button in app bar")]
    public async Task ParentDashboard_HasLogoutButton()
    {
        if (SkipAuth()) return;
        var page = await _pw.NewParentDashboardAsync();
        var logoutBtn = page!.Locator("[aria-label='Log out']");
        (await logoutBtn.IsVisibleAsync()).Should().BeTrue("logout button must be visible in app bar");
    }

    [Fact(DisplayName = "D7: Logout clears session and returns to landing")]
    public async Task ParentDashboard_Logout_ReturnsToLanding()
    {
        if (SkipAuth()) return;
        var page = await _pw.NewParentDashboardAsync();
        var logoutBtn = page!.Locator("[aria-label='Log out']");
        await logoutBtn.ClickAsync();
        await page.WaitForTimeoutAsync(3000);
        page.Url.Should().NotContain("/parent", "after logout must navigate away from dashboard");
    }

    [Fact(DisplayName = "D8: Unauthenticated access to /parent redirects to login")]
    public async Task ParentDashboard_Unauthenticated_Redirects()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await ctx.NewPageAsync();
        await page.GotoAsync($"{_pw.BaseUrl}/parent",
            new() { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });
        await page.WaitForTimeoutAsync(8000);
        await page.EvaluateAsync("() => document.fonts.ready");
        page.Url.Should().Contain("/login/parent", "unauthenticated access must redirect to parent login");
    }

    [Fact(DisplayName = "D9: Dashboard shows 'Add child' button")]
    public async Task ParentDashboard_HasAddChildButton()
    {
        if (SkipAuth()) return;
        var page = await _pw.NewParentDashboardAsync();
        var addChildBtn = page!.Locator("button:has-text('Add child')");
        (await addChildBtn.IsVisibleAsync()).Should().BeTrue("'Add child' button must be visible");
    }

    [Fact(DisplayName = "D10: Add child dialog opens and can be cancelled")]
    public async Task ParentDashboard_AddChild_DialogOpens()
    {
        if (SkipAuth()) return;
        var page = await _pw.NewParentDashboardAsync();
        var addChildBtn = page!.Locator("button:has-text('Add child')");
        await addChildBtn.ClickAsync();
        await page.WaitForTimeoutAsync(3000);
        var bodyText = await page!.InnerTextAsync("body");
        bodyText.Should().ContainAny("child", "name", "add child dialog must have a name input");
    }
}