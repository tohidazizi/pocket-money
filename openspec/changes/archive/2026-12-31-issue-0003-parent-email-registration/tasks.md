# Tasks

## 1. Firebase Auth Registration Bridge

- [x] 1.1 Implement `pmFirebase.createAccountWithEmail(email, password)` in `src/Presentation/PocketMoney.Client/wwwroot/firebase-auth.js` (calling `auth.createUserWithEmailAndPassword` + best-effort `sendEmailVerification()`, with `testAuth` delegation) and `FirebaseAuthService.CreateAccountWithEmailAsync` in `src/Presentation/PocketMoney.Client/Services/FirebaseAuthService.cs`; verify `PocketMoney.Client` compiles cleanly with `dotnet build src/Presentation/PocketMoney.Client/PocketMoney.Client.csproj`.

## 2. Parent Login Inline Mode Switch (Proposal A) and Unit Tests

- [x] 2.1 Update `src/Presentation/PocketMoney.Client/Pages/ParentLogin.razor` to support inline toggling between **Sign in** (default) and **Create account** modes—updating heading, primary submit button, **Confirm password** field with visibility toggle, verification-email helper note, client validation (required fields, minimum 6-character password, matching confirm password), Firebase registration error mappings (`auth/email-already-in-use`, `auth/weak-password`), and `?invite=TOKEN` preservation across mode switches.
- [x] 2.2 Add bUnit unit tests in `tests/PocketMoney.Client.Test/Unit/` covering mode toggle rendering, `?invite=` preservation, short/mismatched password validation, and `CreateAccountWithEmailAsync` error mapping (`auth/email-already-in-use`, `auth/weak-password`), and verify they pass via `dotnet test tests/PocketMoney.Client.Test/PocketMoney.Client.Test.csproj --filter "Category!=E2E"`.

## 3. End-to-End and Solution Verification

- [x] 3.1 Add Playwright E2E coverage in `tests/PocketMoney.Client.Test/E2E/ParentLoginTests.cs` for switching to **Create account** mode, validating mismatched passwords, preserving `?invite=TOKEN`, and completing registration via test-auth mode; verify existing and new tests pass.
- [x] 3.2 Run full solution build, non-E2E test suite (`dotnet test PocketMoney.slnx --filter "Category!=E2E"`), and `openspec validate --all --strict` to confirm zero regressions.

## Workflow follow-up

- Archive the change (`openspec archive issue-0003-parent-email-registration`) once reviewed and tested, which syncs `client-ui-and-navigation/spec.md` and closes GitHub issue #3.
