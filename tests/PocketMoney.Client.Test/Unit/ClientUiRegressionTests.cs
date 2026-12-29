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
        });
    }
}
