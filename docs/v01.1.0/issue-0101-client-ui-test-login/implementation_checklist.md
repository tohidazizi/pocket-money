# Implementation Checklist: Issue 0101 — Client UI Test Login

Tracks every task for [implementation_plan.md](implementation_plan.md).
Legend: `[ ]` pending · `[~]` in progress · `[x]` done

---

## 1. Documentation & Planning
- [x] Move implementation plan to `docs/v01.1.0/issue-0101-client-ui-test-login/implementation_plan.md`
- [x] Add implementation checklist to `docs/v01.1.0/issue-0101-client-ui-test-login/implementation_checklist.md`

## 2. Non-Production Test Auth Infrastructure (`PocketMoney.Authentication`)
- [x] Add `TestAuthOptions.cs` with `TestAuthDefaults`, allowlist (`Development`, `Test`, `Testing`, `Staging`), and **Production fail-fast throw** if `TestAuth:Enabled=true`
- [x] Add `TestParentTokenIssuer.cs` issuing HS256 JWTs with `sub`, `user_id`, `email`, `email_verified`, `name`, `iss = pocketmoney-test-auth`, `aud = Firebase:ProjectId`
- [x] Update `FirebaseAuthenticationExtensions.cs` so Production registers ONLY Google JWKS, while active non-Prod environments forward `pocketmoney-test-auth` tokens to `TestFirebase` and keep real Google JWKS working

## 3. API Test Auth Endpoints & Config (`PocketMoney.Api`)
- [x] Add `Endpoints/TestAuthEndpoints.cs` with constant-time `X-Test-Auth-Secret` validation:
  - [x] `POST /api/v1/test/auth/parent-login` (supports valid login, wrong password → `401 auth/invalid-credential`, and `emailVerified` / `unverified+` failure testing)
  - [x] `POST /api/v1/test/auth/reset-ip-ban`
  - [x] `POST /api/v1/test/invitations/create`
  - [x] `POST /api/v1/test/cleanup`
- [x] Update `Program.cs` to resolve `TestAuthOptions`, map test endpoints only when active, and clean up CORS `.AllowAnyHeader()`
- [x] Add local-only `TestAuth` block to `appsettings.Development.json` (verified `appsettings.json` remains disabled)

## 4. Client Test Auth Driver, Reload Restoration & Popover Fix (`PocketMoney.Client`)
- [x] Update `wwwroot/firebase-auth.js` with optional `pm-config.json` `testAuth` driver (default path remains 100% real Firebase SDK)
- [x] Add idempotent `AppState.EnsureRestoredAsync()` in `Services/AppState.cs`
- [x] Call `await State.EnsureRestoredAsync()` in `ParentDashboard.razor`, `ChildDrillDown.razor`, and `ChildDashboard.razor`
- [x] Add missing `<MudPopoverProvider />` to `App.razor` (discovered by `D4`/`T4` once silent skips were removed!)

## 5. Production-Safety & Unit Tests (`PocketMoney.Api.Test` & `PocketMoney.Client.Test/Unit`)
- [x] Add `tests/PocketMoney.Api.Test/TestAuthSecurityTests.cs`:
  - [x] `Production` + `TestAuth:Enabled=true` throws `InvalidOperationException` on startup
  - [x] `Production` returns `404` on all `/api/v1/test/*` endpoints and `401` on `TestParentTokenIssuer` JWTs
  - [x] Unlisted environment (`CustomProd`) fails closed even with `TestAuth:Enabled=true`
  - [x] Allowed non-Prod environments (`Development`, `Test`, `Testing`, `Staging`) require valid `X-Test-Auth-Secret`, reject wrong password with `401 auth/invalid-credential`, reject forged signing keys, accept valid tokens on `/api/v1/household`, and propagate `email_verified=false`
- [x] Add unit tests in `ParentIdleLockUnitTests.cs` for `AppState.EnsureRestoredAsync()`

## 6. Playwright E2E Harness & Comprehensive Tests (`PocketMoney.Client.Test` & CI)
- [x] Remove `E2E/FirebaseAuthHelper.cs` and add `E2E/TestAuthClient.cs`
- [x] Update `E2E/PlaywrightFixture.cs` (headless default + env override, `pm-config.json` testAuth interception, real UI parent & child login helpers, IP-ban reset, cleanup)
- [x] Tag all E2E test classes with `[Trait("Category", "E2E")]` and remove ALL `SkipAuth()` / defensive `if` false-pass guards
- [x] Verify both **successful** and **failed** login scenarios:
  - [x] Parent failed logins: empty fields (`P2`), email-only (`P3`), wrong password (`P7`), unverified email on pending invite (`P10`), unauthenticated route redirects (`D8`, `E3`, `E4`)
  - [x] Parent successful logins: email+password + first-run onboarding (`P8`), `?invite=TOKEN` acceptance (`P9`), reload persistence (`E8`), auto-redirect from `/` (`L4`, `E7`), logout (`D7`), idle lock (wrong PIN + valid PIN + Sign out, `E10`)
  - [x] Child failed logins: incomplete Account ID (`C2`), unknown Account ID (`C4`), wrong PIN (`C6`), 3-failure lockout `423` (`C8`), parent-locked account `423` (`C9`), revoked session `401` (`CD5`), unauthenticated redirect (`CD4`)
  - [x] Child successful logins: Account ID + `<PinPad>` login (`C7`), `/child` dashboard & transactions (`CD1`, `CD2`), reload persistence (`CD3`), auto-redirect from `/` (`L6`), logout → `/children-history` → PIN-only re-login (`C10`)
- [x] Verify post-login parent flows: dashboard (`D1`–`D10`), household settings (`D4`), add child (`D10`), child drill-down (`T1`, `T2`, `T7`), CREDIT/DEBIT transactions (`T3`), currency change (`T4`), lock/unlock (`T5`), reset PIN (`T6`), responsive layouts (`R1`–`R4`)
- [x] Update `.github/workflows/ci.yml` to exclude `Category=E2E` from the headless `api` test job

## 7. Build & End-to-End Verification
- [x] `dotnet build PocketMoney.slnx -c Release` succeeds with 0 errors
- [x] `dotnet test PocketMoney.slnx -c Release --filter "Category!=E2E"` passes 100% (117/117)
- [x] Live Playwright E2E run against local `PocketMoney.Api` + `PocketMoney.Client`: **62/62 passed** (0 failed, 0 skipped, zero false passes)
- [x] Create walkthrough summary artifact
