using FluentAssertions;
using Microsoft.Playwright;

namespace PocketMoney.Client.Test.E2E;

/// <summary>
/// Child drill-down & transaction tests (UI Spec §7.4, SRS FR-P5, FR-P6, FR-P7).
/// Every test provisions an onboarded parent with a real child and asserts unconditionally.
/// </summary>
[Collection("Playwright")]
[Trait("Category", "E2E")]
public class TransactionAndAccountTests
{
    private readonly PlaywrightFixture _pw;

    public TransactionAndAccountTests(PlaywrightFixture pw) => _pw = pw;

    private static async Task OpenFirstChildDrillDownAsync(IPage page, string childName)
    {
        var card = page.Locator($".pm-child-card:has-text('{childName}')");
        await card.WaitForAsync(new() { Timeout = 15000 });
        await card.ClickAsync();
        await page.WaitForURLAsync("**/parent/children/*", new() { Timeout = 15000 });
        await page.Locator(".pm-balance-hero").WaitForAsync(new() { Timeout = 15000 });
    }

    [Fact(DisplayName = "T1: Child drill-down page loads with balance and ledger section")]
    public async Task ChildDrillDown_Loads()
    {
        await using var session = await _pw.NewSignedInParentPageAsync(withChild: true, childName: "Eli");
        await OpenFirstChildDrillDownAsync(session.Page, "Eli");

        var drillDownText = await session.Page.InnerTextAsync("body");
        drillDownText.Should().Contain("Eli");
        drillDownText.Should().Contain("Current balance");
        drillDownText.Should().Contain("Ledger");
    }

    [Fact(DisplayName = "T2: Child detail shows all 4 action buttons")]
    public async Task ChildDrillDown_HasActionButtons()
    {
        await using var session = await _pw.NewSignedInParentPageAsync(withChild: true, childName: "Ava");
        await OpenFirstChildDrillDownAsync(session.Page, "Ava");

        var actionsText = await session.Page.InnerTextAsync("body");
        actionsText.Should().Contain("Log transaction");
        actionsText.Should().Contain("Change currency");
        actionsText.Should().Contain("Lock");
        actionsText.Should().Contain("Reset PIN");
    }

    [Fact(DisplayName = "T3: Log CREDIT and DEBIT transactions update balance and ledger")]
    public async Task ChildDrillDown_LogCreditAndDebit_UpdatesBalanceAndLedger()
    {
        await using var session = await _pw.NewSignedInParentPageAsync(
            currencyKey: "USD", withChild: true, childName: "Max");
        await OpenFirstChildDrillDownAsync(session.Page, "Max");

        // 1. Log CREDIT of $20.00
        await session.Page.Locator("button:has-text('Log transaction')").ClickAsync();
        var dialog = session.Page.Locator(".mud-dialog");
        await dialog.WaitForAsync(new() { Timeout = 10000 });

        var creditAmount = dialog.Locator("input").First;
        await creditAmount.FillAsync("20");
        await creditAmount.BlurAsync();
        var creditReason = dialog.Locator("textarea");
        await creditReason.FillAsync("Birthday gift");
        await creditReason.BlurAsync();
        await dialog.Locator("button:has-text('Log credit')").ClickAsync();
        await dialog.WaitForAsync(new() { State = WaitForSelectorState.Detached, Timeout = 15000 });

        await session.Page.Locator("text=Birthday gift").WaitForAsync(new() { Timeout = 15000 });
        (await session.Page.Locator(".pm-balance-hero").InnerTextAsync()).Should().Contain("20.00");

        // 2. Log DEBIT of $5.50
        await session.Page.Locator("button:has-text('Log transaction')").ClickAsync();
        await dialog.WaitForAsync(new() { Timeout = 10000 });

        await dialog.Locator("text=Debit").ClickAsync();
        var debitAmount = dialog.Locator("input").First;
        await debitAmount.FillAsync("5.50");
        await debitAmount.BlurAsync();
        var debitReason = dialog.Locator("textarea");
        await debitReason.FillAsync("Comic book");
        await debitReason.BlurAsync();
        await dialog.Locator("button:has-text('Log debit')").ClickAsync();
        await dialog.WaitForAsync(new() { State = WaitForSelectorState.Detached, Timeout = 15000 });

        await session.Page.Locator("text=Comic book").WaitForAsync(new() { Timeout = 15000 });
        (await session.Page.Locator(".pm-balance-hero").InnerTextAsync()).Should().Contain("14.50");
    }

    [Fact(DisplayName = "T4: Change currency dialog warns about numerical carry-over and updates currency")]
    public async Task ChildDrillDown_ChangeCurrency_DialogWarnsAndUpdates()
    {
        await using var session = await _pw.NewSignedInParentPageAsync(
            currencyKey: "USD", withChild: true, childName: "Ruby");
        await OpenFirstChildDrillDownAsync(session.Page, "Ruby");

        await session.Page.Locator("button:has-text('Change currency')").ClickAsync();
        var dialog = session.Page.Locator(".mud-dialog");
        await dialog.WaitForAsync(new() { Timeout = 10000 });

        var dialogText = await dialog.InnerTextAsync();
        dialogText.Should().Contain("numerically");
        dialogText.Should().Contain("no exchange rate");

        // Open MudSelect and choose EUR
        await dialog.Locator(".mud-select").First.ClickAsync();
        var eurOption = session.Page.GetByRole(AriaRole.Option, new() { Name = "€ EUR — Euro", Exact = true });
        await eurOption.WaitForAsync(new() { Timeout = 10000 });
        await eurOption.ClickAsync();

        await dialog.Locator("button:has-text('Change currency')").ClickAsync();
        await dialog.WaitForAsync(new() { State = WaitForSelectorState.Detached, Timeout = 15000 });

        await session.Page.Locator(".pm-balance-hero:has-text('EUR')").WaitForAsync(new() { Timeout = 15000 });
    }

    [Fact(DisplayName = "T5: Lock and unlock child updates lock state in UI")]
    public async Task ChildDrillDown_LockAndUnlock_TogglesState()
    {
        await using var session = await _pw.NewSignedInParentPageAsync(withChild: true, childName: "Ivy");
        await OpenFirstChildDrillDownAsync(session.Page, "Ivy");

        // Lock
        await session.Page.Locator("button:has-text('Lock')").ClickAsync();
        var confirmDialog = session.Page.Locator(".mud-dialog");
        await confirmDialog.WaitForAsync(new() { Timeout = 10000 });
        await confirmDialog.GetByRole(AriaRole.Button, new() { Name = "lock", Exact = true }).ClickAsync();
        await confirmDialog.WaitForAsync(new() { State = WaitForSelectorState.Detached, Timeout = 15000 });

        await session.Page.Locator("button:has-text('Unlock')").WaitForAsync(new() { Timeout = 15000 });

        // Unlock
        await session.Page.Locator("button:has-text('Unlock')").ClickAsync();
        await confirmDialog.WaitForAsync(new() { Timeout = 10000 });
        await confirmDialog.GetByRole(AriaRole.Button, new() { Name = "unlock", Exact = true }).ClickAsync();
        await confirmDialog.WaitForAsync(new() { State = WaitForSelectorState.Detached, Timeout = 15000 });

        await session.Page.Locator("button:has-text('Lock')").WaitForAsync(new() { Timeout = 15000 });
    }

    [Fact(DisplayName = "T6: Reset PIN dialog updates child PIN so new PIN works on /login/child")]
    public async Task ChildDrillDown_ResetPin_NewPinAllowsChildLogin()
    {
        await _pw.Api.ResetIpBanAsync();
        await using var session = await _pw.NewSignedInParentPageAsync(withChild: true, childName: "Finn");
        var child = session.Child!;
        var newPin = child.InitialPin == "7391" ? "2468" : "7391";

        await OpenFirstChildDrillDownAsync(session.Page, "Finn");

        await session.Page.Locator("button:has-text('Reset PIN')").ClickAsync();
        var dialog = session.Page.Locator(".mud-dialog");
        await dialog.WaitForAsync(new() { Timeout = 10000 });

        var pads = dialog.Locator(".pm-pinpad");
        await PlaywrightFixture.TapPinPadAsync(session.Page, newPin, pads.Nth(0));
        await PlaywrightFixture.TapPinPadAsync(session.Page, newPin, pads.Nth(1));
        await dialog.WaitForAsync(new() { State = WaitForSelectorState.Detached, Timeout = 15000 });

        // Verify the new PIN works on /login/child in a fresh browser context.
        await using var childCtx = await _pw.NewContextAsync();
        var childPage = await PlaywrightFixture.NewPageAsync(childCtx);
        await _pw.SubmitChildLoginAsync(childPage, child.AccountId, newPin);
        await childPage.WaitForURLAsync("**/child", new() { Timeout = 25000 });
        await childPage.Locator(".pm-balance-hero").WaitForAsync(new() { Timeout = 15000 });
        (await childPage.InnerTextAsync("body")).Should().Contain("Finn's money");
    }

    [Fact(DisplayName = "T7: Dashboard child card displays account ID, balance, and currency")]
    public async Task Dashboard_ChildCards_ShowBalanceAndCurrency()
    {
        await using var session = await _pw.NewSignedInParentPageAsync(
            currencyKey: "USD", withChild: true, childName: "Ella");
        await _pw.Api.CreateTransactionAsync(
            session.Account!.IdToken, session.Child!.Id, "CREDIT", 12.25m, "Chores");

        await session.Page.ReloadAsync(new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 30000 });
        await PlaywrightFixture.WaitForBlazorReadyAsync(session.Page);
        await PlaywrightFixture.WaitForParentDashboardLoadedAsync(session.Page);

        var card = session.Page.Locator(".pm-child-card:has-text('Ella')");
        await card.WaitForAsync(new() { Timeout = 15000 });
        var cardText = await card.InnerTextAsync();
        cardText.Should().Contain("Ella");
        cardText.Should().Contain(session.Child.AccountId);
        cardText.Should().Contain("12.25");
        cardText.Should().Contain("USD");
    }
}
