# Tasks: Issue 0101 — Client UI Test Login

- [x] Implement server-gated non-Production `TestAuthOptions`, `TestParentTokenIssuer`, and conditional `PolicyScheme` in `PocketMoney.Authentication`
- [x] Map secret-gated `/api/v1/test/*` endpoints in `PocketMoney.Api` only when `TestAuth` is active
- [x] Add optional `testAuth` driver in `firebase-auth.js`, idempotent `AppState.EnsureRestoredAsync()`, and `<MudPopoverProvider />` in `App.razor`
- [x] Add `TestAuthSecurityTests` verifying Production fail-fast, 404/401 rejection, and allowlist enforcement
- [x] Rewrite Playwright E2E suite (62/62 passing, zero silent skips) and exclude `Category=E2E` in `.github/workflows/ci.yml`
