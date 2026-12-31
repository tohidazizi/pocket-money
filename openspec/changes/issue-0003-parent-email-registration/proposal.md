# Proposal

**GitHub Issue:** https://github.com/tohidazizi/pocket-money/issues/3

## Why

The parent login page (`/login/parent`) currently supports Firebase email/password sign-in (`signInWithEmailAndPassword`) and Google popup sign-in, but provides no way for a new parent to register an email/password account from the client UI. Auto-creating accounts on failed sign-in is unsafe due to Firebase Email Enumeration Protection (`auth/invalid-credential`) and risks silently creating empty households when returning parents mistype their email; explicit Sign In and Create Account modes solve this cleanly with minimal UI change.

## What Changes

- Add an inline mode switch on `/login/parent` ([ParentLogin.razor](file:///c:/Workspace/pocket-money/src/Presentation/PocketMoney.Client/Pages/ParentLogin.razor)) toggling between **Sign in** (default) and **Create account** views:
  - **Sign in view (default):** Retains the existing `Parent Login` heading, Email and Password fields, single **Sign in** button, **Continue with Google** button, **Back** button, and adds a footer link (`Don't have an account? Create account`) to switch modes.
  - **Create account view:** Updates the heading to `Create Parent Account`, displays a **Confirm password** field with visibility toggle and match validation (minimum 6 characters), shows a concise helper note that a verification email will be sent for invited households, replaces the primary submit button with **Create account**, and flips the footer link to `Already have an account? Sign in`.
  - Switching modes clears transient error and confirm-password state while preserving the typed email and any `?invite=TOKEN` invitation context.
- Add Firebase email/password registration support to the JS interop bridge:
  - `pmFirebase.createAccountWithEmail(email, password)` in [firebase-auth.js](file:///c:/Workspace/pocket-money/src/Presentation/PocketMoney.Client/wwwroot/firebase-auth.js) calling `auth.createUserWithEmailAndPassword(email, password)` and triggering best-effort `cred.user.sendEmailVerification()` (with non-Production `testAuth` fallback routing through the test parent-login endpoint).
  - `FirebaseAuthService.CreateAccountWithEmailAsync(string email, string password)` in [FirebaseAuthService.cs](file:///c:/Workspace/pocket-money/src/Presentation/PocketMoney.Client/Services/FirebaseAuthService.cs).
  - Friendly Firebase registration error mappings (`auth/email-already-in-use`, `auth/weak-password`).
- Add bUnit and Playwright E2E test coverage for mode toggling, validation (empty fields, short password, mismatched confirm password), invitation preservation, and successful registration flow.

## Capabilities

### New Capabilities

_(None — extends the existing client UI capability.)_

### Modified Capabilities

- `client-ui-and-navigation`: Add explicit parent email/password account registration mode on `/login/parent` alongside existing sign-in, Google sign-in, and `?invite=` handling.

## Impact

- **Client Presentation (`PocketMoney.Client`):**
  - `src/Presentation/PocketMoney.Client/Pages/ParentLogin.razor`
  - `src/Presentation/PocketMoney.Client/Services/FirebaseAuthService.cs`
  - `src/Presentation/PocketMoney.Client/wwwroot/firebase-auth.js`
- **Tests (`PocketMoney.Client.Test`):**
  - `tests/PocketMoney.Client.Test/Unit/ClientUiRegressionTests.cs` (or dedicated `ParentLoginUnitTests.cs`)
  - `tests/PocketMoney.Client.Test/E2E/ParentLoginTests.cs`
- **Backend / API / Persistence:** No backend API or database schema changes required; newly created Firebase accounts automatically flow through existing `GET /api/v1/household` auto-registration and invitation verification rules.
