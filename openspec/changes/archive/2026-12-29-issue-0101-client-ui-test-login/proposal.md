# Proposal: Non-Production Test Auth & Real Playwright E2E Suite (`issue-0101`)

## Why

UI tests in `PocketMoney.Client.Test` previously relied on live Firebase credentials, silently skipped authenticated assertions when unset, and failed on reload/popover/login-box regressions. A strictly server-gated non-Production Test Auth flow was needed so every parent and child login and dashboard scenario runs end-to-end with zero false passes while remaining impossible to enable in Production.

## What Changes

- Added `TestAuthOptions` (`Development`/`Test`/`Testing`/`Staging` allowlist + fail-fast Production throw), `TestParentTokenIssuer` (HS256 `pocketmoney-test-auth` JWTs), and conditional `PolicyScheme` routing in `PocketMoney.Authentication`.
- Added secret-gated (`X-Test-Auth-Secret`) non-Production endpoints `/api/v1/test/*` (`parent-login`, `reset-ip-ban`, `invitations/create`, `cleanup`) in `PocketMoney.Api`.
- Added optional `pm-config.json` `testAuth` driver in `firebase-auth.js` (activated per Playwright browser context via route interception; manual browsing untouched).
- Fixed session reload restoration (`AppState.EnsureRestoredAsync()`), root `<MudPopoverProvider />`, `AccountIdInput` `'\0'` bug, unauthenticated nav chrome, and parent idle-lock wiring.
- Rewrote `PocketMoney.Client.Test` into 62 real Playwright E2E tests (`[Trait("Category", "E2E")]`) plus Production-safety tests (`TestAuthSecurityTests`), and filtered CI with `--filter "Category!=E2E"`.
