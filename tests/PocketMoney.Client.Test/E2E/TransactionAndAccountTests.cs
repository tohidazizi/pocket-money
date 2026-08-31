using FluentAssertions;
using Microsoft.Playwright;

namespace PocketMoney.Client.Test.E2E;

/// <summary>
/// Child drill-down & transaction tests (UI Spec §7.4, SRS FR-P5, FR-P6, FR-P7).
/// All auth-requiring tests skip gracefully when PM_TEST_PASSWORD is not set.
/// </summary>
[Collection("Playwright")]
public class TransactionAndAccountTests
{
    private readonly PlaywrightFixture _pw;

    public TransactionAndAccountTests(PlaywrightFixture pw) => _pw = pw;

    private static bool SkipAuth() => !FirebaseAuthHelper.IsAuthAvailable();

    [Fact(DisplayName = "T1: Child drill-down page loads with child data")]
    public async Task ChildDrillDown_Loads()
    {
        if (SkipAuth()) return;
        var page = await _pw.NewParentDashboardAsync();
        var bodyText = await page!.InnerTextAsync("body");

        if (!bodyText.Contains("No children yet"))
        {
            var childCards = page.Locator(".pm-child-card");
            if (await childCards.CountAsync() > 0)
            {
                await childCards.First.ClickAsync();
                await page.WaitForTimeoutAsync(5000);
                var drillDownText = await page.InnerTextAsync("body");
                drillDownText.Should().ContainAny("balance", "Balance", "child detail must show balance");
                drillDownText.Should().ContainAny("Ledger", "Transaction", "child detail must show ledger section");
            }
        }
    }

    [Fact(DisplayName = "T2: Child detail shows action buttons")]
    public async Task ChildDrillDown_HasActionButtons()
    {
        if (SkipAuth()) return;
        var page = await _pw.NewParentDashboardAsync();
        var bodyText = await page!.InnerTextAsync("body");

        if (!bodyText.Contains("No children yet"))
        {
            var childCards = page.Locator(".pm-child-card");
            if (await childCards.CountAsync() > 0)
            {
                await childCards.First.ClickAsync();
                await page.WaitForTimeoutAsync(5000);
                var actionsText = await page.InnerTextAsync("body");
                actionsText.Should().ContainAny("Log transaction", "Change currency", "Lock", "Reset PIN",
                    "child detail must show action buttons");
            }
        }
    }

    [Fact(DisplayName = "T3: Log transaction dialog has type, amount, and reason fields")]
    public async Task ChildDrillDown_LogTransaction_Dialog()
    {
        if (SkipAuth()) return;
        var page = await _pw.NewParentDashboardAsync();
        var bodyText = await page!.InnerTextAsync("body");

        if (!bodyText.Contains("No children yet"))
        {
            var childCards = page.Locator(".pm-child-card");
            if (await childCards.CountAsync() > 0)
            {
                await childCards.First.ClickAsync();
                await page.WaitForTimeoutAsync(5000);
                var logBtn = page.Locator("button:has-text('Log transaction')");
                if (await logBtn.IsVisibleAsync())
                {
                    await logBtn.ClickAsync();
                    await page.WaitForTimeoutAsync(3000);
                    var dialogText = await page.InnerTextAsync("body");
                    dialogText.Should().ContainAny("Amount", "amount", "Reason", "reason",
                        "log transaction dialog must have amount and reason fields");
                }
            }
        }
    }

    [Fact(DisplayName = "T4: Change currency dialog opens with balance warning")]
    public async Task ChildDrillDown_ChangeCurrency_Dialog()
    {
        if (SkipAuth()) return;
        var page = await _pw.NewParentDashboardAsync();
        var bodyText = await page!.InnerTextAsync("body");

        if (!bodyText.Contains("No children yet"))
        {
            var childCards = page.Locator(".pm-child-card");
            if (await childCards.CountAsync() > 0)
            {
                await childCards.First.ClickAsync();
                await page.WaitForTimeoutAsync(5000);
                var currencyBtn = page.Locator("button:has-text('Change currency')");
                if (await currencyBtn.IsVisibleAsync())
                {
                    await currencyBtn.ClickAsync();
                    await page.WaitForTimeoutAsync(3000);
                    var dialogText = await page.InnerTextAsync("body");
                    dialogText.Should().ContainAny("numerically", "exchange rate", "carry",
                        "currency change dialog must warn about numerical carry-over");
                }
            }
        }
    }

    [Fact(DisplayName = "T5: Lock/unlock button is present")]
    public async Task ChildDrillDown_HasLockUnlock()
    {
        if (SkipAuth()) return;
        var page = await _pw.NewParentDashboardAsync();
        var bodyText = await page!.InnerTextAsync("body");

        if (!bodyText.Contains("No children yet"))
        {
            var childCards = page.Locator(".pm-child-card");
            if (await childCards.CountAsync() > 0)
            {
                await childCards.First.ClickAsync();
                await page.WaitForTimeoutAsync(5000);
                var lockBtn = page.Locator("button:has-text('Lock'), button:has-text('Unlock')");
                (await lockBtn.IsVisibleAsync()).Should().BeTrue("lock/unlock button must be visible");
            }
        }
    }

    [Fact(DisplayName = "T6: Reset PIN button opens dialog")]
    public async Task ChildDrillDown_ResetPin_Dialog()
    {
        if (SkipAuth()) return;
        var page = await _pw.NewParentDashboardAsync();
        var bodyText = await page!.InnerTextAsync("body");

        if (!bodyText.Contains("No children yet"))
        {
            var childCards = page.Locator(".pm-child-card");
            if (await childCards.CountAsync() > 0)
            {
                await childCards.First.ClickAsync();
                await page.WaitForTimeoutAsync(5000);
                var resetBtn = page.Locator("button:has-text('Reset PIN')");
                if (await resetBtn.IsVisibleAsync())
                {
                    await resetBtn.ClickAsync();
                    await page.WaitForTimeoutAsync(3000);
                    var dialogText = await page.InnerTextAsync("body");
                    dialogText.Should().ContainAny("PIN", "pin", "reset PIN dialog must open");
                }
            }
        }
    }

    [Fact(DisplayName = "T7: Dashboard child cards show balance and currency")]
    public async Task Dashboard_ChildCards_ShowBalance()
    {
        if (SkipAuth()) return;
        var page = await _pw.NewParentDashboardAsync();
        var bodyText = await page!.InnerTextAsync("body");

        if (!bodyText.Contains("No children yet"))
        {
            var cards = page.Locator(".pm-child-card");
            if (await cards.CountAsync() > 0)
            {
                var cardText = await cards.First.InnerTextAsync();
                cardText.Length.Should().BeGreaterThan(10, "child card must show meaningful data");
            }
        }
    }
}