# Pocket-Money: Fix Checklist v01.1.0

Tracks every finding in [code_review_v01.1.0.md](code_review_v01.1.0.md).
Legend: `[ ]` open · `[~]` in progress · `[x]` done (code + tests merged) · `[-]` won't fix (reason noted)

Every fix must:
1. Reference its ID in the commit message (e.g. `fix(C2): …`).
2. Add or adjust tests: Api integration tests (`tests/PocketMoney.Api.Test`), unit tests (`tests/PocketMoney.Application.Test`, `tests/PocketMoney.Client.Test/Unit`), or UI E2E tests (`tests/PocketMoney.Client.Test/E2E`).
3. Keep `dotnet build` warning-free.

---

## 🔴 Critical / High

### C1: Household join via unverified email + `ILIKE` wildcard
- [x] Replace `ILike` with an exact, case-insensitive comparison
- [x] Honour an invitation only when the Firebase `email_verified` claim is `true`
- [x] Unverified caller matching a pending invitation → `403 email_not_verified`, nothing created
- [x] Endpoint reads `email_verified`; new `ErrorCodes.EmailNotVerified`
- [x] Tests: verified join, unverified rejected (no rows), unverified + no invitation → own household, `_`/`%` wildcard emails don't match, claim parsing *(unit tests passing; Postgres integration tests added in `HouseholdIntegrationTests`, pending live DB run)*

### C2: Manual lock downgraded by the lockout ladder
- [x] The ladder never shortens an existing lock (`max(current, tier)`)
- [x] `UnsuccessfulLoginAttempts` saturates at `byte.MaxValue` (no wrap)
- [x] Tests: manual lock survives failures reaching tiers 3 and 6 (and correct PIN after tier expiry); saturated counter keeps the permanent lock *(unit tests passing in `LockoutLadderTests`; Postgres integration tests added in `ChildLoginIntegrationTests`, pending live DB run)*

### C3: Parent idle-lock never engages / bypassable
- [x] `InactivityTimerService.OnInactivityTimeout` → `AppState.LockParentAsync()`
- [x] Lock flag persisted (`pm_parent_locked`) and honoured by `RestoreSessionAsync`
- [x] Timer starts with a parent session, stops on logout / child login
- [x] Password sign-in clears the lock; unlock resets the timer
- [x] Overlay gets a "Sign out" escape hatch (forgot PIN / no PIN)
- [x] Optional `parentIdleTimeoutSeconds` in `pm-config.json` (ops/E2E override; default 5 minutes)
- [x] Unit tests (bUnit): timer fires/stops/resets, AppState lock/restore/logout, overlay sign-out *(7/7 passing in `ParentIdleLockUnitTests`)*
- [x] E2E tests: idle lock engages, `/` does not bypass it, sign-out clears it, stale flag without a session shows no overlay *(added `E9`/`E10` in `ErrorHandlingAndSecurityTests`, pending live client/API run)*

### C4: `DELETE /household` with children / non-atomic
- [ ] Test: delete household seeded with child + transaction + second parent
- [ ] Wrap the deletion in a single transaction with an explicit order, or migrate `fk_children_parents_creator_id` to `NO ACTION` / `SET NULL`
- [ ] Fix the misleading "same transaction" comment

### C5: Invitation-token flow unusable
- [ ] Email link format `{ClientBaseUrl}/login/parent?invite={token}` (or add an accept page)
- [ ] Log the raw token in Development only
- [ ] Tests: dispatcher link format; E2E `?invite=` flow end to end

### C6: Kid Login Account ID boxes pre-fill `"\u0000"` and block keyboard typing
- [x] Bind empty string (`""`) instead of `"\u0000"` when `_chars[idx] == '\0'`
- [x] Strip interior/leading `'\0'` characters from `AccountIdInput.Value` and `await` JS focus interop inside `try/catch`
- [x] Tests: bUnit + live browser verification on `/login/child`

---

## 🟠 Medium

### M1: Real-time (SignalR)
- [ ] `OnMessageReceived` reads `access_token` for `/hubs/*` (both schemes)
- [ ] Client rejoins `child_{id}` in `Reconnected`
- [ ] Child dashboard handles the currency-change push (symbol and digits)
- [ ] (Low) Drop group membership on stamp rotation
- [ ] Tests

### M2: 500 after a committed transaction
- [ ] Push outside `try/catch`, `CancellationToken.None`, best-effort and logged
- [ ] (Optional) Idempotency key on `POST /household/transactions`
- [ ] Tests: failing push still returns `Created`

### M3: Currency change leaves a remainder that can't be debited
- [ ] Decide the rule (409 reject vs. rounding-adjustment entry)
- [ ] Implement + dialog copy
- [ ] Tests

### M4: Instant permanent lock + account enumeration (decision: fix)
- [ ] Ladder does not advance while a lock is active (still audited and counted for the IP ban)
- [ ] Decide and implement the enumeration mitigation (revisit API Spec §2.1)
- [ ] Update `Lockout_ladder_6/9_failures_*` tests to space attempts past each tier's expiry
- [ ] New test: hammering a locked account does not escalate the lock

### M5: IP-ban ladder on shared networks
- [ ] `BanCount` decay after a quiet period
- [ ] Client maps `O→0`, `I→1` (and rejects `S U Q`) before submit
- [ ] Decide whether format-invalid input counts toward the IP ban
- [ ] Fix the "app-wide" comment in `Constants.IpBan`
- [ ] Tests

### M6: Sticky ChildrenHistory lock badge
- [ ] Successful login clears `lockedUntil`
- [ ] Locked entries can be tapped to retry
- [ ] Tests (bUnit / E2E)

### M7: Dead `/child/history` link
- [ ] Add the page or remove the link
- [ ] E2E: child nav links resolve

### M8: Reload on parent pages forces login
- [ ] Restore the session at app start (or redirect to `/`)
- [ ] Update E2E `E3/E4/D8` expectations if needed; E2E reload test

### M9: Parent PIN verify = set-to-self
- [ ] `POST /household/parents/me/pin/verify` (no write, attempt counter + backoff)
- [ ] Client uses verify; handles `HasPin=false`
- [ ] Change-PIN entry point in the UI
- [ ] Tests

### M10: CI / E2E harness
- [ ] Tag E2E tests and exclude them from the CI `dotnet test` (or a dedicated headless job with `playwright install`)
- [ ] Headless by default (env override for local debugging)
- [ ] Replace `pm_session` injection with UI sign-in in the existing auth E2E tests

### M11: Forced token refresh
- [ ] `getIdToken()` without `true`

### M12: Unauthenticated "Log out" button & nav chrome on login pages
- [x] Guard `Authenticated`, `NavigationRail`, `Footer` sections and `has-shell` class in `MainLayout` behind `State.Current != SessionKind.None`
- [x] Remove duplicate nested `<MudMainContent>` inside `MainLayout`
- [x] Tests: bUnit + live browser verification on `/login/parent` and `/login/child`

---

## 🟡 Low

- [ ] **L1** Normalize the cursor timestamp to UTC; test with an offset cursor
- [ ] **L2** Concurrency hardening (child cap, auto-join cap, `IpBan` upsert, login counter, account-ID collision retry)
- [ ] **L3** `AcceptAsync`: catch `40001` at commit; precise error mapping
- [ ] **L4** Fail fast on missing prod config (CORS origins, `ClientBaseUrl`, `PM_API_BASE`); align default ports; remove the dead `.WithHeaders`
- [ ] **L5** Migration: `transactions.creator_id` → `RESTRICT`
- [ ] **L6** Use `TimeProvider` in `ChildJwtTokenIssuer` and audit timestamps
- [ ] **L7** Stop persisting the Firebase ID token in `pm_session`
- [ ] **L8** Guards in `BuildResponseAsync` / currency parsing
- [ ] **L9** Client robustness (child dashboard errors, `TimelineList` scroll/reload, Base31 bias)
- [ ] **L10** `SanitizeReason`: narrow emoji ranges, strip bidi/format controls
