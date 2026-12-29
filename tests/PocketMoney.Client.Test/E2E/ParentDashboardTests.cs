using FluentAssertions;
using Microsoft.Playwright;

namespace PocketMoney.Client.Test.E2E;

/// <summary>
/// Parent dashboard tests (UI Spec §7.3, SRS FR-P1–P8).
/// All tests sign in through the real /login/parent UI via non-Prod Test Auth.
/// </summary>
[Collection("Playwright")]
[Trait("Category", "E2E")]
public class ParentDashboardTests
{
    private readonly PlaywrightFixture _pw;

    public ParentDashboardTests(PlaywrightFixture pw) => _pw = pw;

    [Fact(DisplayName = "D1: Parent dashboard loads with household data")]
    public async Task ParentDashboard_LoadsHouseholdData()
    {
        await using var session = await _pw.NewSignedInParentPageAsync(householdName: "Maple Household");

        var bodyText = await session.Page.InnerTextAsync("body");
        bodyText.Should().Contain("Maple Household", "dashboard must show the household name");
        bodyText.Should().Contain("Children");
    }

    [Fact(DisplayName = "D2: Parent dashboard shows empty state when no children and child cards when children exist")]
    public async Task ParentDashboard_ShowsEmptyStateAndChildCards()
    {
        await using (var emptySession = await _pw.NewSignedInParentPageAsync(withChild: false))
        {
            var emptyText = await emptySession.Page.InnerTextAsync("body");
            emptyText.Should().Contain("No children yet");
            emptyText.Should().Contain("Add your first child");
        }

        await using (var populatedSession = await _pw.NewSignedInParentPageAsync(withChild: true, childName: "Clara"))
        {
            var card = populatedSession.Page.Locator(".pm-child-card");
            await card.First.WaitForAsync(new() { Timeout = 15000 });
            (await card.First.InnerTextAsync()).Should().Contain("Clara");
        }
    }

    [Fact(DisplayName = "D3: Parent dashboard shows gear menu")]
    public async Task ParentDashboard_HasGearMenu()
    {
        await using var session = await _pw.NewSignedInParentPageAsync();

        var menuBtn = session.Page.Locator("[aria-label='Household menu']");
        await menuBtn.WaitForAsync(new() { Timeout = 15000 });
        (await menuBtn.IsVisibleAsync()).Should().BeTrue("household settings menu must be visible");
    }

    [Fact(DisplayName = "D4: Gear menu opens household settings dialog and saves changes")]
    public async Task ParentDashboard_GearMenu_OpensAndSavesSettings()
    {
        await using var session = await _pw.NewSignedInParentPageAsync(householdName: "Old Name");

        var menuBtn = session.Page.Locator("button[aria-label='Household menu']");
        await menuBtn.WaitForAsync(new() { Timeout = 15000 });
        await menuBtn.ClickAsync(new() { Force = true });
        var settingsItem = session.Page.Locator(".mud-popover-open .mud-menu-item:has-text('Household settings')");
        await settingsItem.WaitForAsync(new() { Timeout = 10000 });
        await settingsItem.ClickAsync();

        var dialog = session.Page.Locator(".mud-dialog");
        await dialog.WaitForAsync(new() { Timeout = 10000 });
        var dialogText = await dialog.InnerTextAsync();
        dialogText.Should().Contain("Household name");
        dialogText.Should().Contain("Default currency");

        var nameInput = dialog.Locator("input").First;
        await nameInput.FillAsync("Renamed Family");
        await nameInput.BlurAsync();
        await dialog.Locator("button:has-text('Save')").ClickAsync();
        await dialog.WaitForAsync(new() { State = WaitForSelectorState.Detached, Timeout = 15000 });

        await session.Page.Locator("text=Renamed Family").WaitForAsync(new() { Timeout = 15000 });
        (await session.Page.InnerTextAsync("body")).Should().Contain("Renamed Family");
    }

    [Fact(DisplayName = "D5: Dashboard shows navigation rail with Home link")]
    public async Task ParentDashboard_HasNavRail()
    {
        await using var session = await _pw.NewSignedInParentPageAsync();

        var navLinks = session.Page.Locator("nav a, .pm-rail a");
        await navLinks.First.WaitForAsync(new() { Timeout = 15000 });
        (await navLinks.CountAsync()).Should().BePositive("parent nav rail must have navigation links");
    }

    [Fact(DisplayName = "D6: Dashboard shows logout button in app bar")]
    public async Task ParentDashboard_HasLogoutButton()
    {
        await using var session = await _pw.NewSignedInParentPageAsync();

        var logoutBtn = session.Page.Locator("[aria-label='Log out']");
        await logoutBtn.WaitForAsync(new() { Timeout = 15000 });
        (await logoutBtn.IsVisibleAsync()).Should().BeTrue("logout button must be visible in app bar");
    }

    [Fact(DisplayName = "D7: Logout clears session and returns to landing")]
    public async Task ParentDashboard_Logout_ReturnsToLanding()
    {
        await using var session = await _pw.NewSignedInParentPageAsync();

        await session.Page.Locator("[aria-label='Log out']").ClickAsync();
        await session.Page.Locator("text=I'm a Parent").WaitForAsync(new() { Timeout = 15000 });

        session.Page.Url.Should().NotContain("/parent", "after logout must navigate away from dashboard");
    }

    [Fact(DisplayName = "D8: Unauthenticated access to /parent redirects to login")]
    public async Task ParentDashboard_Unauthenticated_Redirects()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);

        await _pw.GotoAsync(page, "/parent");
        await page.WaitForURLAsync("**/login/parent", new() { Timeout = 15000 });

        page.Url.Should().Contain("/login/parent", "unauthenticated access must redirect to parent login");
    }

    [Fact(DisplayName = "D9: Dashboard shows 'Add child' button")]
    public async Task ParentDashboard_HasAddChildButton()
    {
        await using var session = await _pw.NewSignedInParentPageAsync();

        var addChildBtn = session.Page.Locator("button:has-text('Add child')");
        await addChildBtn.WaitForAsync(new() { Timeout = 15000 });
        (await addChildBtn.IsVisibleAsync()).Should().BeTrue("'Add child' button must be visible");
    }

    [Fact(DisplayName = "D10: Add child dialog creates a new child and displays their card")]
    public async Task ParentDashboard_AddChild_CreatesChildCard()
    {
        await using var session = await _pw.NewSignedInParentPageAsync(withChild: false);

        await session.Page.Locator("button:has-text('Add child')").ClickAsync();
        var dialog = session.Page.Locator(".mud-dialog");
        await dialog.WaitForAsync(new() { Timeout = 10000 });

        var nameInput = dialog.Locator("input").First;
        await nameInput.FillAsync("Nora");
        await nameInput.BlurAsync();
        await dialog.Locator("button:has-text('Add child')").ClickAsync();
        await dialog.WaitForAsync(new() { State = WaitForSelectorState.Detached, Timeout = 15000 });

        var childCard = session.Page.Locator(".pm-child-card:has-text('Nora')");
        await childCard.WaitForAsync(new() { Timeout = 15000 });
        (await childCard.IsVisibleAsync()).Should().BeTrue("newly added child card must appear on dashboard");
    }
}
