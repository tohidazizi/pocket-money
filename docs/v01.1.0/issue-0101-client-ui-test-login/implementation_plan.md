# Implementation Plan: Non-Production Test Authentication & Reliable E2E UI Tests (`PocketMoney.Client.Test`)

> **Issue:** `issue-0101-client-ui-test-login`
> **Target Release:** v01.1.0

## Goal Description

UI integration tests in `PocketMoney.Client.Test` currently cannot get past either parent login or child login, and silently report **false passes**:

1. **Silent false passes**: Authenticated tests in `ParentDashboardTests`, `TransactionAndAccountTests`, `ResponsiveDesignTests`, `LandingPageTests` (`L4`), and `ErrorHandlingAndSecurityTests` (`E7`, `E8`, `E10`) exit early with `if (SkipAuth()) return;` whenever `PM_TEST_PASSWORD` is unset. Likewise, `TransactionAndAccountTests` and `ChildLoginTests` wrap assertions inside `if (...)` guards (for example, `ChildLoginTests` looks for a `"Log in"` button and a PIN `<input>`, neither of which exist because `ChildLogin.razor` uses five `<input id="aid-0..4">` boxes and a button-based `<PinPad>` that auto-submits on the 4th digit).
2. **Broken parent auth helper**: `PlaywrightFixture.NewAuthenticatedParentPageAsync()` injects `pm_session` into `localStorage`, but `AppState.RestoreSessionAsync()` checks Firebase IndexedDB (`pmFirebase.getIdToken()`) as the source of truth and immediately wipes `pm_session` when Firebase is not signed in. In addition, reloading `/parent`, `/parent/children/{id}`, or `/child` does not call `RestoreSessionAsync()` (code review item M8), causing reload tests (`E8`, `R1`, `R4`) to redirect back to login.
3. **Live Firebase dependency & missing child test setup**: Parent login depends on a real Firebase account (`PM_TEST_PASSWORD`), and child login tests have no seeded/created child account (`AccountId` + `PIN`) and no IP-ban reset mechanism across repeated runs.

This plan introduces a **strictly non-Production, server-gated Test Auth mechanism** across `PocketMoney.Authentication`, `PocketMoney.Api`, and `PocketMoney.Client`, fixes session restoration on reload, and rewrites the `PocketMoney.Client.Test` E2E suite so both **parent** and **child** flows — **both successful and failed login scenarios** — run end-to-end through the real login pages across **Local (`Development`)** and **Test (`Test` / `Testing` / `Staging`)** environments with **zero false passes** and **guaranteed rejection in `Production`**.

---

## Security & Environment Guardrails

### Defense-in-Depth Production Kill-Switch

Security is enforced strictly **server-side** in `PocketMoney.Api` / `PocketMoney.Authentication` (never trusting client-side checks):

1. **Explicit Environment Allowlist**: Test Auth can ONLY activate when `ASPNETCORE_ENVIRONMENT` is `Development`, `Test`, `Testing`, or `Staging`. Any other environment name (including `Production`) fails closed.
2. **Fail-Fast Production Guard**: If `ASPNETCORE_ENVIRONMENT=Production` and `TestAuth:Enabled=true` is accidentally configured, `PocketMoney.Api` **throws an `InvalidOperationException` on startup** rather than booting with a backdoor.
3. **Zero Production Registration**: When inactive (always in `Production`), neither the `TestFirebase` JWT scheme, the policy-scheme forwarding selector, nor the `/api/v1/test/*` endpoints are registered. Production accepts **only** Google JWKS-signed Firebase ID tokens and returns `404` on `/api/v1/test/*`.
4. **Shared Secret Header (`X-Test-Auth-Secret`)**: Even in allowed non-Prod environments (`Test`/`Testing`/`Staging`), all `/api/v1/test/*` endpoints require a constant-time-verified `X-Test-Auth-Secret` header so remote test environments are not open to unauthenticated internet callers.
5. **Manual Local Browsing Unchanged**: `wwwroot/pm-config.json` and `deploy/nginx/pm-config.template.json` keep `testAuth` **absent/disabled**; Playwright activates Test Auth per browser context via `pm-config.json` route interception. Opening `http://localhost:5117` manually still uses real Firebase Auth.

### Environment Variables for Deployed Test Environments (`Test` / `Testing` / `Staging`)

Local `Development` works out of the box via `appsettings.Development.json` defaults. For a deployed Test/Staging environment, configure on the API service:

- `ASPNETCORE_ENVIRONMENT=Testing` (or `Test` or `Staging`)
- `TestAuth__Enabled=true`
- `TestAuth__Secret=<strong-random-secret>`
- `TestAuth__SigningKey=<strong-32+-byte-random-key>`
- `TestAuth__ParentPassword=<test-parent-password>` (optional; defaults to `TestPass123!`)

And pass to the test runner (`dotnet test tests/PocketMoney.Client.Test --filter "Category=E2E"`):

- `POCKETMONEY_E2E_BASE_URL=https://<test-client-url>` (defaults to `http://localhost:5117`)
- `PM_TEST_AUTH_SECRET=<same-secret>` (defaults to `local-dev-test-auth-secret`)
- `PM_TEST_AUTH_PASSWORD=<same-password>` (defaults to `TestPass123!`)
- `POCKETMONEY_E2E_HEADLESS=false` (optional for local visual debugging; defaults to `true`)

---

## Architecture Overview

```mermaid
sequenceDiagram
    participant PW as Playwright E2E Test
    participant Client as Blazor WASM Client<br/>(firebase-auth.js)
    participant API as PocketMoney.Api<br/>(Non-Prod ONLY)
    participant Prod as PocketMoney.Api<br/>(Production)

    Note over PW,Client: Test context intercepts pm-config.json<br/>injecting testAuth: { enabled: true, secret }
    PW->>Client: Navigate to /login/parent, fill email & password, click Sign in
    Client->>API: POST /api/v1/test/auth/parent-login<br/>Header: X-Test-Auth-Secret
    alt Valid password
        API-->>Client: 200 OK { uid, email, displayName, idToken (HS256, iss=pocketmoney-test-auth) }
        Client->>Client: Persist pm_test_auth_session + pm_session
        Client->>API: GET /api/v1/household (Bearer test idToken)
        API-->>Client: 200 OK HouseholdResponse
    else Wrong password
        API-->>Client: 401 Unauthorized { code: "auth/invalid-credential" }
        Client-->>PW: Shows "Wrong email or password." on /login/parent
    end

    Note over Client,Prod: If pointed at Production:
    Client->>Prod: POST /api/v1/test/auth/parent-login
    Prod-->>Client: 404 Not Found (endpoint never mapped)
    Client->>Prod: GET /api/v1/household (Bearer test idToken)
    Prod-->>Client: 401 Unauthorized (Google JWKS only; TestFirebase never registered)
```

---

## Login Scenarios Covered (Both Success & Failure)

### Parent Login (`/login/parent`)
- **Failure scenarios**:
  - Empty email & password → inline validation `"Enter your email and password."`
  - Email without password → inline validation `"Enter your email and password."`
  - Wrong password against `/api/v1/test/auth/parent-login` → `"Wrong email or password."` and stays on `/login/parent`
  - Unverified email (`unverified+...@test.local`) matching a pending invitation → `403 email_not_verified` error message on `/parent` (does not join household)
  - Unauthenticated direct access to `/parent` and `/parent/children/{id}` → redirects to `/login/parent`
- **Success scenarios**:
  - Valid email + password → redirects to `/parent`, completes first-run onboarding (Household settings + Parent PIN setup), renders dashboard
  - Valid email + password with `?invite=TOKEN` → shows invitation chip, auto-accepts invitation on `/parent`, joins inviting household as second parent
  - Stored session survives full page reload on `/parent` and auto-redirects from `/` to `/parent`
  - Logout clears session and returns to `/`
  - Parent idle lock engages on timeout, survives reload / visiting `/`, rejects wrong Parent PIN, unlocks with correct Parent PIN, and supports Sign out escape hatch

### Child Login (`/login/child`, `/login/child/{accountId}`, `/children-history`)
- **Failure scenarios**:
  - Incomplete Account ID (< 5 chars) + 4 PIN taps → `"Enter all 5 characters of your Account ID."`
  - Unknown Account ID + 4 PIN taps → `"Wrong Account ID or PIN."`
  - Real child Account ID + wrong PIN → `"Wrong Account ID or PIN."`
  - 3 consecutive wrong PINs → `423 Account locked` with countdown timer
  - Parent-locked child attempting login with correct PIN → `423 Account locked. Ask a parent to unlock it.`
  - Revoked child session (after parent locks child or resets PIN) → reload on `/child` gets `401` and redirects to `/login/child`
  - Unauthenticated direct access to `/child` → redirects to `/`
- **Success scenarios**:
  - Valid 5-char Account ID (`#aid-0..4`) + 4-digit PIN via `<PinPad>` → redirects to `/child` showing name, balance, currency, and transactions
  - Stored child session survives full page reload on `/child` and auto-redirects from `/` to `/child`
  - Child logout clears session, populates `/children-history`, clicking child opens PIN-only `/login/child/{accountId}`, valid PIN re-enters `/child`

---

## Proposed Changes

### Component 1: `PocketMoney.Authentication`
- **[NEW] `TestAuthOptions.cs`**: `TestAuthDefaults`, allowlist (`Development`, `Test`, `Testing`, `Staging`), `TestAuthOptions.Resolve(IConfiguration, IHostEnvironment)` with Production fail-fast throw.
- **[NEW] `TestParentTokenIssuer.cs`**: HS256 JWT issuer producing Firebase-compatible claims (`sub`, `user_id`, `email`, `email_verified` boolean, `name`, `iss = "pocketmoney-test-auth"`, `aud = Firebase:ProjectId`) + deterministic UID derivation.
- **[MODIFY] `FirebaseAuthenticationExtensions.cs`**: When `!testAuth.IsActive` (always in Production), register ONLY Google JWKS `JwtBearer`. When `testAuth.IsActive`, register a `PolicyScheme` on `FirebaseAuthDefaults.Scheme` forwarding `iss == "pocketmoney-test-auth"` to `TestFirebase` HS256 validator and all other tokens to `FirebaseReal` (Google JWKS).

### Component 2: `PocketMoney.Api`
- **[NEW] `Endpoints/TestAuthEndpoints.cs`**: Secret-gated (`X-Test-Auth-Secret`, constant-time) non-Prod endpoints:
  - `POST /api/v1/test/auth/parent-login`
  - `POST /api/v1/test/auth/reset-ip-ban`
  - `POST /api/v1/test/cleanup`
- **[MODIFY] `Program.cs`**: Resolve `TestAuthOptions`, pass to `AddFirebaseAuthentication`, remove redundant `.WithHeaders("Authorization")` after `.AllowAnyHeader()`, map `api.MapTestAuth(testAuth)` only when `testAuth.IsActive`.
- **[MODIFY] `appsettings.Development.json`**: Add local `TestAuth` block (keeping `appsettings.json` disabled by default).

### Component 3: `PocketMoney.Client`
- **[MODIFY] `wwwroot/firebase-auth.js`**: Support optional `pm-config.json` `testAuth` driver (`signInWithEmail`, `getIdToken`, `onAuthChanged`, `signOut`) while keeping default behavior 100% real Firebase compat SDK.
- **[MODIFY] `Services/AppState.cs`**: Add idempotent `EnsureRestoredAsync()` to support session restoration on reload.
- **[MODIFY] `Pages/ParentDashboard.razor`, `Pages/ChildDrillDown.razor`, `Pages/ChildDashboard.razor`**: Call `await State.EnsureRestoredAsync()` on initialization.

### Component 4: `PocketMoney.Client.Test` & `.github/workflows/ci.yml`
- **[DELETE] `E2E/FirebaseAuthHelper.cs`**
- **[NEW] `E2E/TestAuthClient.cs`**
- **[MODIFY] `E2E/PlaywrightFixture.cs`**: Headless by default (`POCKETMONEY_E2E_HEADLESS` override), `pm-config.json` interception injecting `testAuth`, real UI login helpers for parent & child, IP-ban reset and household cleanup.
- **[MODIFY]** `LandingPageTests.cs`, `ParentLoginTests.cs`, `ChildLoginTests.cs`, `ParentDashboardTests.cs`, `TransactionAndAccountTests.cs`, `ResponsiveDesignTests.cs`, `ErrorHandlingAndSecurityTests.cs` + **[NEW] `ChildDashboardTests.cs`**: Tag with `[Trait("Category", "E2E")]`, eliminate all silent skips / false passes, cover all before/after login success & failure flows.
- **[MODIFY] `.github/workflows/ci.yml`**: Pass `--filter "Category!=E2E"` in `api` job so headless CI stays green.

### Component 5: Automated Production-Safety & Unit Tests
- **[NEW] `tests/PocketMoney.Api.Test/TestAuthSecurityTests.cs`**: `WebApplicationFactory<Program>` tests proving Production fail-fast, Production 404/401 rejection, unknown-environment fail-closed, and non-Prod secret/password/JWT validation.
- **[MODIFY] `tests/PocketMoney.Client.Test/Unit/ParentIdleLockUnitTests.cs`**: Add bUnit coverage for `AppState.EnsureRestoredAsync()`.

---

## Verification Plan

1. `dotnet build PocketMoney.slnx` — 0 warnings, 0 errors.
2. `dotnet test PocketMoney.slnx --filter "Category!=E2E"` — all API, Application, Global, Production-safety, and Client bUnit tests pass.
3. Start local `PocketMoney.Api` (`Development`, `:5156`) + `PocketMoney.Client` (`:5117`) and run:
   `dotnet test tests/PocketMoney.Client.Test --filter "Category=E2E" --logger "console;verbosity=normal"`
   Verify every E2E test executes and passes with zero silent skips.
