using FluentAssertions;
using Microsoft.Playwright;

namespace PocketMoney.Client.Test.E2E;

/// <summary>
/// Parent login page tests (UI Spec §7.2):
/// Covers both FAILED login scenarios (empty fields, missing password, wrong password,
/// unverified email matching pending invite) and SUCCESSFUL login scenarios
/// (fresh onboarding, onboarded parent, invitation-token join).
/// </summary>
[Collection("Playwright")]
[Trait("Category", "E2E")]
public class ParentLoginTests
{
    private readonly PlaywrightFixture _pw;

    public ParentLoginTests(PlaywrightFixture pw) => _pw = pw;

    [Fact(DisplayName = "P1: Parent login page shows form fields")]
    public async Task ParentLoginPage_ShowsForm()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);
        await _pw.GotoAsync(page, "/login/parent");
        await page.Locator("input[type=email]").WaitForAsync(new() { Timeout = 15000 });

        var bodyText = await page.InnerTextAsync("body");
        bodyText.Should().Contain("Parent Login");
        bodyText.Should().Contain("Email");
        bodyText.Should().Contain("Password");
        bodyText.Should().Contain("Continue with Google");
        bodyText.Should().Contain("Sign in");
    }

    [Fact(DisplayName = "P2: Failed login — empty email and password show validation error")]
    public async Task ParentLogin_EmptyFields_ShowsError()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);
        await _pw.GotoAsync(page, "/login/parent");
        await page.Locator("input[type=email]").WaitForAsync(new() { Timeout = 15000 });

        await page.Locator("button:has-text('Sign in')").ClickAsync(new() { Force = true });
        await page.Locator("text=Enter your email and password").WaitForAsync(new() { Timeout = 10000 });

        page.Url.Should().Contain("/login/parent");
    }

    [Fact(DisplayName = "P3: Failed login — missing password shows validation error")]
    public async Task ParentLogin_EmailOnly_ShowsError()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);
        await _pw.GotoAsync(page, "/login/parent");
        await page.Locator("input[type=email]").WaitForAsync(new() { Timeout = 15000 });

        await page.Locator("input[type=email]").FillAsync("test@example.com");
        await page.Locator("button:has-text('Sign in')").ClickAsync(new() { Force = true });
        await page.Locator("text=Enter your email and password").WaitForAsync(new() { Timeout = 10000 });

        page.Url.Should().Contain("/login/parent");
    }

    [Fact(DisplayName = "P4: Login page has 'Back' button that returns to landing")]
    public async Task ParentLogin_BackButton_ReturnsToLanding()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);
        await _pw.GotoAsync(page, "/login/parent");
        await page.Locator("button:has-text('Back')").WaitForAsync(new() { Timeout = 15000 });

        await page.Locator("button:has-text('Back')").ClickAsync(new() { Force = true });
        await page.Locator("text=I'm a Parent").WaitForAsync(new() { Timeout = 15000 });

        page.Url.Should().NotContain("/login", "'Back' button must navigate away from login page");
    }

    [Fact(DisplayName = "P5: Login page shows Google sign-in button")]
    public async Task ParentLogin_HasGoogleButton()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);
        await _pw.GotoAsync(page, "/login/parent");

        var googleBtn = page.Locator("button:has-text('Continue with Google')");
        await googleBtn.WaitForAsync(new() { Timeout = 15000 });
        (await googleBtn.IsVisibleAsync()).Should().BeTrue("Google sign-in button must be visible");
    }

    [Fact(DisplayName = "P6: Login URL with ?invite=TOKEN shows invitation chip")]
    public async Task ParentLogin_WithInviteParam_ShowsChip()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);
        await _pw.GotoAsync(page, "/login/parent?invite=test-token-123");

        await page.Locator("text=You're joining via an invitation").WaitForAsync(new() { Timeout = 15000 });
        var bodyText = await page.InnerTextAsync("body");
        bodyText.Should().Contain("invitation");
    }

    [Fact(DisplayName = "P7: Failed login — wrong password shows invalid credential error and stays on login")]
    public async Task ParentLogin_WrongPassword_ShowsErrorAndStaysOnLogin()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);
        var email = _pw.NewUniqueEmail("wrongpwd");

        await _pw.SubmitParentLoginAsync(page, email, "DefinitelyWrongPassword!");
        await page.Locator("text=Wrong email or password.").WaitForAsync(new() { Timeout = 15000 });

        page.Url.Should().Contain("/login/parent", "failed sign-in must keep user on parent login");
    }

    [Fact(DisplayName = "P8: Successful login — brand-new parent signs in and completes first-run onboarding")]
    public async Task ParentLogin_ValidCredentials_NewParentCompletesOnboarding()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);
        var email = _pw.NewUniqueEmail("onboard");

        await _pw.SubmitParentLoginAsync(page, email, _pw.Api.ParentPassword);
        await page.WaitForURLAsync("**/parent", new() { Timeout = 25000 });

        // First-run onboarding step 1: Household settings dialog (cannot cancel).
        var dialog = page.Locator(".mud-dialog");
        await dialog.WaitForAsync(new() { Timeout = 15000 });
        (await dialog.InnerTextAsync()).Should().Contain("Household settings");
        var nameInput = dialog.Locator("input").First;
        await nameInput.FillAsync("Azizi Household");
        await nameInput.BlurAsync();
        await dialog.Locator("button:has-text('Save')").ClickAsync();

        // First-run onboarding step 2: Set your Parent PIN dialog (two PIN pads).
        await page.Locator(".mud-dialog:has-text('Set your Parent PIN')").WaitForAsync(new() { Timeout = 15000 });
        var pinDialog = page.Locator(".mud-dialog");
        var pads = pinDialog.Locator(".pm-pinpad");
        await PlaywrightFixture.TapPinPadAsync(page, "2580", pads.Nth(0));
        await PlaywrightFixture.TapPinPadAsync(page, "2580", pads.Nth(1));

        await pinDialog.WaitForAsync(new() { State = WaitForSelectorState.Detached, Timeout = 15000 });
        await page.Locator("text=Azizi Household").WaitForAsync(new() { Timeout = 15000 });

        var bodyText = await page.InnerTextAsync("body");
        bodyText.Should().Contain("Azizi Household");
        bodyText.Should().Contain("No children yet");
    }

    [Fact(DisplayName = "P9: Successful login — invited second parent signs in via ?invite=TOKEN and joins household")]
    public async Task ParentLogin_WithValidInviteToken_JoinsInvitingHousehold()
    {
        var ownerEmail = _pw.NewUniqueEmail("invite-owner");
        await _pw.Api.EnsureOnboardedParentAsync(ownerEmail, "Shared Family", "USD", "2580");

        var secondParentEmail = _pw.NewUniqueEmail("invite-guest");
        var invitation = await _pw.Api.CreateInvitationTokenAsync(ownerEmail, secondParentEmail);

        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);

        await _pw.SubmitParentLoginAsync(page, secondParentEmail, _pw.Api.ParentPassword, invitation.Token);
        await page.WaitForURLAsync("**/parent", new() { Timeout = 25000 });

        // Second parent joins an already-named household, so only Parent PIN onboarding appears.
        var pinDialog = page.Locator(".mud-dialog:has-text('Set your Parent PIN')");
        await pinDialog.WaitForAsync(new() { Timeout = 15000 });
        var pads = pinDialog.Locator(".pm-pinpad");
        await PlaywrightFixture.TapPinPadAsync(page, "1357", pads.Nth(0));
        await PlaywrightFixture.TapPinPadAsync(page, "1357", pads.Nth(1));
        await pinDialog.WaitForAsync(new() { State = WaitForSelectorState.Detached, Timeout = 15000 });

        await page.Locator("text=Shared Family").WaitForAsync(new() { Timeout = 15000 });
        (await page.InnerTextAsync("body")).Should().Contain("Shared Family",
            "invited second parent must land in the owner's household");
    }

    [Fact(DisplayName = "P10: Failed household join — unverified email matching pending invite shows verification error")]
    public async Task ParentLogin_UnverifiedInvitedEmail_ShowsVerificationError()
    {
        var ownerEmail = _pw.NewUniqueEmail("unver-owner");
        var owner = await _pw.Api.EnsureOnboardedParentAsync(ownerEmail, "Protected Family", "USD", "2580");

        var unverifiedEmail = _pw.NewUniqueEmail("unverified+guest");
        await _pw.Api.CreateInvitationAsync(owner.IdToken, unverifiedEmail);

        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);

        await _pw.SubmitParentLoginAsync(page, unverifiedEmail, _pw.Api.ParentPassword);
        await page.WaitForURLAsync("**/parent", new() { Timeout = 25000 });
        await PlaywrightFixture.WaitForParentDashboardLoadedAsync(page);

        var bodyText = await page.InnerTextAsync("body");
        bodyText.Should().Contain("Verify your email address",
            "unverified invitee must be rejected by C1 and must not see Protected Family");
        bodyText.Should().NotContain("Protected Family");
    }

    [Fact(DisplayName = "P11: Create account mode preserves ?invite=TOKEN and rejects mismatched passwords")]
    public async Task ParentLogin_CreateAccountMode_PreservesInviteAndRejectsMismatch()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);
        await _pw.GotoAsync(page, "/login/parent?invite=test-token-456");
        await page.Locator("input[type=email]").WaitForAsync(new() { Timeout = 15000 });

        await page.Locator("button:has-text('Create account')").ClickAsync(new() { Force = true });
        await page.Locator("text=Create Parent Account").WaitForAsync(new() { Timeout = 10000 });

        var bodyText = await page.InnerTextAsync("body");
        bodyText.Should().Contain("You're joining via an invitation");
        bodyText.Should().Contain("Confirm password");

        var emailInput = page.Locator("input[type=email]");
        var passwordInputs = page.Locator("input[type=password]");
        await emailInput.FillAsync("newparent@example.com");
        await passwordInputs.Nth(0).FillAsync("secret123");
        await passwordInputs.Nth(1).FillAsync("mismatch123");
        await passwordInputs.Nth(1).BlurAsync();

        await page.Locator("button:has-text('Create account')").ClickAsync(new() { Force = true });
        await page.Locator("text=Passwords do not match.").WaitForAsync(new() { Timeout = 10000 });
        page.Url.Should().Contain("/login/parent");
    }

    [Fact(DisplayName = "P12: Create account mode rejects passwords shorter than 6 characters")]
    public async Task ParentLogin_CreateAccountMode_ShortPasswordShowsError()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);
        await _pw.GotoAsync(page, "/login/parent");
        await page.Locator("input[type=email]").WaitForAsync(new() { Timeout = 15000 });

        await page.Locator("button:has-text('Create account')").ClickAsync(new() { Force = true });
        await page.Locator("text=Create Parent Account").WaitForAsync(new() { Timeout = 10000 });

        var emailInput = page.Locator("input[type=email]");
        var passwordInputs = page.Locator("input[type=password]");
        await emailInput.FillAsync("shortpwd@example.com");
        await passwordInputs.Nth(0).FillAsync("12345");
        await passwordInputs.Nth(1).FillAsync("12345");
        await passwordInputs.Nth(1).BlurAsync();

        await page.Locator("button:has-text('Create account')").ClickAsync(new() { Force = true });
        await page.Locator("text=Password must be at least 6 characters.").WaitForAsync(new() { Timeout = 10000 });
        page.Url.Should().Contain("/login/parent");
    }

    [Fact(DisplayName = "P13: Successful registration — new parent creates account and reaches onboarding")]
    public async Task ParentLogin_CreateAccount_ValidCredentials_EntersOnboarding()
    {
        await using var ctx = await _pw.NewContextAsync();
        var page = await PlaywrightFixture.NewPageAsync(ctx);
        var email = _pw.NewUniqueEmail("register");

        await _pw.GotoAsync(page, "/login/parent");
        await page.Locator("input[type=email]").WaitForAsync(new() { Timeout = 15000 });

        await page.Locator("button:has-text('Create account')").ClickAsync(new() { Force = true });
        await page.Locator("text=Create Parent Account").WaitForAsync(new() { Timeout = 10000 });

        var emailInput = page.Locator("input[type=email]");
        var passwordInputs = page.Locator("input[type=password]");
        await emailInput.FillAsync(email);
        await passwordInputs.Nth(0).FillAsync(_pw.Api.ParentPassword);
        await passwordInputs.Nth(1).FillAsync(_pw.Api.ParentPassword);
        await passwordInputs.Nth(1).BlurAsync();

        await page.Locator("button:has-text('Create account')").ClickAsync(new() { Force = true });
        await page.WaitForURLAsync("**/parent", new() { Timeout = 25000 });

        var dialog = page.Locator(".mud-dialog");
        await dialog.WaitForAsync(new() { Timeout = 15000 });
        (await dialog.InnerTextAsync()).Should().Contain("Household settings");
    }
}
