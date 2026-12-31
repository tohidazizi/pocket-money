using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Services;
using PocketMoney.Client.Pages;
using PocketMoney.Client.Services;
using Xunit;

namespace PocketMoney.Client.Test.Unit;

/// <summary>
/// bUnit component tests for Proposal A parent email/password sign-in and
/// account registration on <see cref="ParentLogin"/> (GitHub issue #3).
/// </summary>
public class ParentLoginUnitTests
{
    private static BunitContext CreateContext(string relativeUri = "/login/parent")
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        ctx.Services.AddSingleton(new ApiEndpoints());
        ctx.Services.AddScoped<SessionStore>();
        ctx.Services.AddScoped<FirebaseAuthService>();
        ctx.Services.AddScoped<InactivityTimerService>();
        ctx.Services.AddScoped<AppState>();

        var nav = ctx.Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo(nav.ToAbsoluteUri(relativeUri).ToString());
        return ctx;
    }

    private static void SwitchToCreateAccountMode(IRenderedComponent<ParentLogin> cut)
    {
        var toggleBtn = cut.FindAll("button")
            .Single(b => b.TextContent.Contains("Create account", StringComparison.OrdinalIgnoreCase));
        toggleBtn.Click();
    }

    [Fact]
    public async Task ParentLogin_defaults_to_sign_in_and_toggles_to_create_account_preserving_invite()
    {
        await using var ctx = CreateContext("/login/parent?invite=inv-token-42");
        var cut = ctx.Render<ParentLogin>();
        var state = ctx.Services.GetRequiredService<AppState>();

        cut.Markup.Should().Contain("Parent Login");
        cut.Markup.Should().Contain("You're joining via an invitation");
        cut.Markup.Should().NotContain("Confirm password");
        state.PendingInviteToken.Should().Be("inv-token-42");

        // Toggle to Create account mode
        SwitchToCreateAccountMode(cut);

        cut.Markup.Should().Contain("Create Parent Account");
        cut.Markup.Should().Contain("Confirm password");
        cut.Markup.Should().Contain("verification email");
        cut.Markup.Should().Contain("You're joining via an invitation");
        cut.Markup.Should().Contain("Already have an account?");
        state.PendingInviteToken.Should().Be("inv-token-42");

        // Toggle back to Sign in mode
        var backToSignIn = cut.FindAll("button")
            .Single(b => b.TextContent.Trim().Equals("Sign in", StringComparison.OrdinalIgnoreCase));
        backToSignIn.Click();

        cut.Markup.Should().Contain("Parent Login");
        cut.Markup.Should().NotContain("Confirm password");
        cut.Markup.Should().Contain("You're joining via an invitation");
        state.PendingInviteToken.Should().Be("inv-token-42");
    }

    [Fact]
    public async Task CreateAccount_rejects_short_password_without_calling_firebase()
    {
        await using var ctx = CreateContext();
        var cut = ctx.Render<ParentLogin>();
        SwitchToCreateAccountMode(cut);

        var inputs = cut.FindAll("input");
        inputs.Should().HaveCount(3);
        inputs[0].Change("parent@example.com");
        inputs[1].Change("12345");
        inputs[2].Change("12345");

        var submitBtn = cut.FindAll("button")
            .Single(b => b.TextContent.Trim().Equals("Create account", StringComparison.OrdinalIgnoreCase));
        submitBtn.Click();

        cut.Markup.Should().Contain("Password must be at least 6 characters.");
        ctx.JSInterop.Invocations.Should().NotContain(i => i.Identifier == "pmFirebase.createAccountWithEmail");
    }

    [Fact]
    public async Task CreateAccount_rejects_mismatched_passwords_without_calling_firebase()
    {
        await using var ctx = CreateContext();
        var cut = ctx.Render<ParentLogin>();
        SwitchToCreateAccountMode(cut);

        var inputs = cut.FindAll("input");
        inputs.Should().HaveCount(3);
        inputs[0].Change("parent@example.com");
        inputs[1].Change("secret123");
        inputs[2].Change("different123");

        var submitBtn = cut.FindAll("button")
            .Single(b => b.TextContent.Trim().Equals("Create account", StringComparison.OrdinalIgnoreCase));
        submitBtn.Click();

        cut.Markup.Should().Contain("Passwords do not match.");
        ctx.JSInterop.Invocations.Should().NotContain(i => i.Identifier == "pmFirebase.createAccountWithEmail");
    }

    [Theory]
    [InlineData("Firebase: Error (auth/email-already-in-use).", "An account with this email already exists. Try signing in instead.")]
    [InlineData("Firebase: Error (auth/weak-password).", "Password must be at least 6 characters.")]
    public async Task CreateAccount_maps_firebase_registration_errors_to_friendly_messages(
        string firebaseMessage,
        string expectedUiError)
    {
        await using var ctx = CreateContext();
        ctx.JSInterop
            .Setup<FirebaseAuthService.FirebaseUser>("pmFirebase.createAccountWithEmail", _ => true)
            .SetException(new JSException(firebaseMessage));

        var cut = ctx.Render<ParentLogin>();
        SwitchToCreateAccountMode(cut);

        var inputs = cut.FindAll("input");
        inputs[0].Change("existing@example.com");
        inputs[1].Change("secret123");
        inputs[2].Change("secret123");

        var submitBtn = cut.FindAll("button")
            .Single(b => b.TextContent.Trim().Equals("Create account", StringComparison.OrdinalIgnoreCase));
        submitBtn.Click();

        cut.Markup.Should().Contain(expectedUiError);
    }

    [Fact]
    public async Task CreateAccount_success_creates_firebase_user_and_navigates_to_parent_dashboard()
    {
        await using var ctx = CreateContext();
        ctx.JSInterop
            .Setup<FirebaseAuthService.FirebaseUser>("pmFirebase.createAccountWithEmail", _ => true)
            .SetResult(new FirebaseAuthService.FirebaseUser("uid-new-1", null, "newparent@example.com"));
        ctx.JSInterop
            .Setup<string?>("pmFirebase.getIdToken", _ => true)
            .SetResult("fake-firebase-id-token");

        var cut = ctx.Render<ParentLogin>();
        SwitchToCreateAccountMode(cut);

        var inputs = cut.FindAll("input");
        inputs[0].Change("  newparent@example.com  ");
        inputs[1].Change("secret123");
        inputs[2].Change("secret123");

        var submitBtn = cut.FindAll("button")
            .Single(b => b.TextContent.Trim().Equals("Create account", StringComparison.OrdinalIgnoreCase));
        submitBtn.Click();

        ctx.JSInterop.Invocations.Should().Contain(i =>
            i.Identifier == "pmFirebase.createAccountWithEmail"
            && i.Arguments.Count == 2
            && Equals(i.Arguments[0], "newparent@example.com")
            && Equals(i.Arguments[1], "secret123"));

        var state = ctx.Services.GetRequiredService<AppState>();
        state.Current.Should().Be(AppState.SessionKind.Parent);

        var nav = ctx.Services.GetRequiredService<NavigationManager>();
        nav.Uri.Should().EndWith("/parent");
    }
}
