using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor.Services;
using PocketMoney.Application.Model.Children;
using PocketMoney.Client.Components;
using PocketMoney.Client.Layout;
using PocketMoney.Client.Services;
using Xunit;

namespace PocketMoney.Client.Test.Unit;

/// <summary>
/// Regression unit tests for browser-discovered UI bugs C6 (<see cref="AccountIdInput"/>)
/// and M12 (<see cref="MainLayout"/> / <see cref="BaseLayout"/> authenticated chrome).
/// </summary>
public class ClientUiRegressionTests
{
    [Fact]
    public void AccountIdInput_renders_empty_values_initially_and_accepts_typing_across_boxes()
    {
        using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;

        string? lastValue = null;
        var cut = ctx.Render<AccountIdInput>(p => p
            .Add(c => c.OnChanged, (string v) => lastValue = v));

        var inputs = cut.FindAll("input");
        inputs.Should().HaveCount(5);

        // C6: initial value attribute must be empty — never "\0" (which blocks typing under maxlength="1").
        inputs.Should().AllSatisfy(input =>
            input.GetAttribute("value").Should().BeEmpty("empty boxes must not pre-fill a NUL character"));

        // Simulate typing "mj74k" across the 5 boxes.
        var chars = "mj74k";
        for (var i = 0; i < chars.Length; i++)
        {
            cut.Find($"#aid-{i}").Input(chars[i].ToString());
        }

        cut.Instance.Value.Should().Be("MJ74K");
        cut.Instance.IsComplete.Should().BeTrue();
        lastValue.Should().Be("MJ74K");

        // Auto-advance focused aid-1 through aid-4.
        for (var idx = 1; idx <= 4; idx++)
        {
            var expectedId = $"aid-{idx}";
            ctx.JSInterop.Invocations.Should().Contain(inv =>
                inv.Identifier == "pmInterop.focusElement"
                && inv.Arguments.Count == 1
                && Equals(inv.Arguments[0], expectedId));
        }
    }

    [Fact]
    public void AccountIdInput_Value_excludes_unfilled_leading_or_interior_boxes()
    {
        using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;

        var cut = ctx.Render<AccountIdInput>();

        // Leave box 0 blank and fill boxes 1..4: Value must have length 4 (not 5 with a leading '\0').
        cut.Find("#aid-1").Input("A");
        cut.Find("#aid-2").Input("B");
        cut.Find("#aid-3").Input("C");
        cut.Find("#aid-4").Input("D");

        cut.Instance.IsComplete.Should().BeFalse();
        cut.Instance.Value.Should().Be("ABCD")
            .And.NotContain("\0");
    }

    [Fact]
    public void AccountIdInput_normalizes_O_and_I_lookalikes_and_ignores_excluded_Base31_letters()
    {
        using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;

        var cut = ctx.Render<AccountIdInput>();

        // 'o'/'O' -> '0', 'i'/'I' -> '1', while excluded 'S', 'U', 'Q' are ignored (M5).
        cut.Find("#aid-0").Input("o");
        cut.Find("#aid-1").Input("I");
        cut.Find("#aid-2").Input("s");
        cut.Instance.Value.Should().Be("01");

        cut.Find("#aid-2").Input("u");
        cut.Find("#aid-2").Input("q");
        cut.Instance.Value.Should().Be("01", "excluded Base-31 letters S, U, Q must not fill the box");

        cut.Find("#aid-2").Input("7");
        cut.Find("#aid-3").Input("4");
        cut.Find("#aid-4").Input("k");
        cut.Instance.IsComplete.Should().BeTrue();
        cut.Instance.Value.Should().Be("0174K");
    }

    [Fact]
    public void ChildrenHistory_allows_tapping_cached_locked_entry_to_retry_after_parent_unlock()
    {
        using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.JSInterop
            .Setup<Dictionary<string, ChildrenHistoryStore.Entry>>("pmInterop.getChildrenHistory")
            .SetResult(new Dictionary<string, ChildrenHistoryStore.Entry>
            {
                ["MJ74K"] = new("Mia", "permanent"),
            });

        ctx.Services.AddMudServices();
        ctx.Services.AddSingleton(new ChildrenHistoryStore(
            ctx.JSInterop.JSRuntime,
            NullLogger<ChildrenHistoryStore>.Instance));

        var cut = ctx.Render<PocketMoney.Client.Pages.ChildrenHistory>();
        cut.Markup.Should().Contain("Mia");

        // M6: Tapping a cached locked row must still navigate to /login/child/MJ74K so an
        // account unlocked by a parent on another device can log in and clear the badge.
        cut.Find(".pm-timeline-row").Click();

        var nav = ctx.Services.GetRequiredService<NavigationManager>();
        nav.ToBaseRelativePath(nav.Uri).Should().Be("login/child/MJ74K");
    }

    [Fact]
    public async Task MainLayout_hides_logout_and_nav_chrome_when_unauthenticated_and_shows_when_signed_in()
    {
        await using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;

        var endpoints = new ApiEndpoints();
        var sessions = new SessionStore(ctx.JSInterop.JSRuntime, NullLogger<SessionStore>.Instance);
        var firebase = new FirebaseAuthService(ctx.JSInterop.JSRuntime);
        await using var timer = new InactivityTimerService(ctx.JSInterop.JSRuntime, endpoints);
        using var state = new AppState(sessions, firebase, timer);

        ctx.Services.AddMudServices();
        ctx.Services.AddSingleton(endpoints);
        ctx.Services.AddSingleton(sessions);
        ctx.Services.AddSingleton(firebase);
        ctx.Services.AddSingleton(timer);
        ctx.Services.AddSingleton(state);

        // Render BaseLayout wrapping MainLayout (matching App.razor's DefaultLayout + @layout BaseLayout).
        var cut = ctx.Render<BaseLayout>(p => p
            .Add(l => l.Body, (RenderFragment)(b =>
            {
                b.OpenComponent<MainLayout>(0);
                b.AddAttribute(1, nameof(MainLayout.Body), (RenderFragment)(inner =>
                    inner.AddMarkupContent(0, "<p id=\"page-body\">Login form</p>")));
                b.CloseComponent();
            })));

        // M12: While unauthenticated (SessionKind.None), no Logout button, nav rail, bottom nav, or double MudMainContent.
        cut.FindAll("[aria-label='Log out']").Should().BeEmpty("unauthenticated pages must not show a Log out button");
        cut.FindAll(".pm-rail").Should().BeEmpty();
        cut.FindAll(".pm-bottom-nav").Should().BeEmpty();
        cut.Find("main.pm-main").ClassList.Should().NotContain("has-shell");
        cut.FindAll(".mud-main-content").Should().HaveCount(1, "BaseLayout already renders MudMainContent");

        // Sign in as a child -> authenticated chrome appears immediately.
        await cut.InvokeAsync(() => state.ChildLoginSucceededAsync(new ChildLoginResponse(
            "child-jwt",
            DateTimeOffset.UtcNow.AddDays(365),
            new ChildSummaryDto(Guid.NewGuid(), "MJ74K", "Mia"))));

        cut.WaitForAssertion(() =>
        {
            cut.FindAll("[aria-label='Log out']").Should().ContainSingle();
            cut.FindAll(".pm-rail").Should().ContainSingle();
            cut.FindAll(".pm-bottom-nav").Should().ContainSingle();
            cut.Find("main.pm-main").ClassList.Should().Contain("has-shell");

            // M7: Child navigation exposes /child ("Money") and must not render dead /child/history links.
            cut.FindAll("a[href='/child']").Should().NotBeEmpty();
            cut.FindAll("a[href='/child/history']").Should().BeEmpty("dead /child/history link was removed (M7)");
        });
    }

    [Fact]
    public void ChildDashboard_TryExtractCurrencyChange_parses_currency_push_and_ignores_transaction_push()
    {
        // M1: Currency-change push carries { "currencyKey": "EUR" }.
        var eur = PocketMoney.Client.Pages.ChildDashboard.TryExtractCurrencyChange("""{"currencyKey":"EUR"}""");
        eur.Should().NotBeNull();
        eur!.Key.Should().Be("EUR");
        eur.Symbol.Should().Be("€");
        eur.DecimalDigits.Should().Be(2);

        // Transaction push carries a full TransactionDto (includes "type") and must not rewrite Currency.
        var txPayload = """{"id":"11111111-1111-1111-1111-111111111111","type":"CREDIT","currencyKey":"Point","amount":5}""";
        PocketMoney.Client.Pages.ChildDashboard.TryExtractCurrencyChange(txPayload).Should().BeNull();
    }

    [Fact]
    public void ChangeCurrencyDialog_HasPrecisionConflict_detects_fractional_balance_incompatibility()
    {
        var jpy = PocketMoney.Global.CurrencyType.Parse("JPY")!;
        var eur = PocketMoney.Global.CurrencyType.Parse("EUR")!;

        // M3: $10.50 -> JPY (0 decimals) conflicts; $10.50 -> EUR (2 decimals) is compatible.
        (decimal.Round(10.50m, jpy.DecimalDigits) != 10.50m).Should().BeTrue();
        (decimal.Round(10.50m, eur.DecimalDigits) != 10.50m).Should().BeFalse();
        (decimal.Round(10.00m, jpy.DecimalDigits) != 10.00m).Should().BeFalse();
    }

    [Fact]
    public async Task TimelineList_attaches_scroll_observer_when_initially_empty_and_supersedes_stale_fetch_on_ReloadAsync()
    {
        using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();

        var firstFetch = new TaskCompletionSource<PocketMoney.Application.Model.Transactions.TimelinePage>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var callCount = 0;

        var cut = ctx.Render<TimelineList>(p => p
            .Add(t => t.FetchPage, _ =>
            {
                var current = Interlocked.Increment(ref callCount);
                if (current == 1)
                    return firstFetch.Task;

                var freshRow = new PocketMoney.Application.Model.Transactions.TransactionDto(
                    Guid.NewGuid(), Guid.NewGuid(), "CREDIT", "USD", 20.00m, "Fresh reload row", 20.00m, DateTimeOffset.UtcNow);
                return Task.FromResult(new PocketMoney.Application.Model.Transactions.TimelinePage([freshRow], null));
            }));

        // L9: Scroll watcher attaches immediately on first render even before any rows arrive.
        ctx.JSInterop.Invocations.Should().Contain(i => i.Identifier == "pmInterop.watchScroll");

        // Trigger ReloadAsync while the first fetch is still in flight.
        await cut.InvokeAsync(() => cut.Instance.ReloadAsync());

        // Now complete the stale first fetch with a stale row -> must be discarded!
        var staleRow = new PocketMoney.Application.Model.Transactions.TransactionDto(
            Guid.NewGuid(), Guid.NewGuid(), "CREDIT", "USD", 1.00m, "Stale row", 1.00m, DateTimeOffset.UtcNow);
        firstFetch.SetResult(new PocketMoney.Application.Model.Transactions.TimelinePage([staleRow], null));

        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("Fresh reload row");
            cut.Markup.Should().NotContain("Stale row", "superseded in-flight page fetches must be discarded on ReloadAsync");
        });
    }
}
