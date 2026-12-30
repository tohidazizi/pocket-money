# Pocket-Money: Code Review v01.1.0

| | |
|---|---|
| **Date** | 2026-12-29 *(updated 2026-12-30 after `issue-0101` & `issue-0102`)* |
| **Baseline** | `fcd7340` ("Upgrade solution to .NET 11"), updated through `76d7e44` (`issue-0101-client-ui-test-login`) and `3f5063c` (`issue-0102-add-aspire`) |
| **Scope** | All of `src/` (API, Application, Domain, Persistence, Authentication, Blazor client, Aspire `AppHost` & `ServiceDefaults`), EF migration `M001`, Dockerfiles, nginx template, CI workflow |
| **Orchestration & Prod** | Local orchestration via `.NET Aspire 17.0.2` ([PocketMoney.AppHost](../../../src/Orchestration/PocketMoney.AppHost/Program.cs)); live Production deployment on Railway (`https://client-production-ba8c.up.railway.app/`) |
| **Build** | `dotnet build PocketMoney.slnx`: 0 errors (5 pre-existing `BL0016` JS interop warnings in `FirebaseAuthService.cs`) |
| **Tests** | **207/207 passing** (`1/1` Global + `44/44` Application + `81/81` PostgreSQL API integration + `19/19` Client bUnit + `62/62` live Playwright E2E) |
| **Companion** | [fix_checklist_v01.1.0.md](fix_checklist_v01.1.0.md) tracks the status of every item below |

Severity levels: **C** = critical/high, **M** = medium, **L** = low. IDs are stable and are used in commit messages and the checklist.

---

## Summary

| ID | Status | Category | Title |
|----|--------|----------|-------|
| C1 | Done (`76d7e44`) | Security / logic | Household join by anyone using the invitee's email (unverified email + `ILIKE` wildcard) |
| C2 | Done (`76d7e44`) | Logic bug | A parent's manual lock is downgraded to a 5-minute lock by 3 failed child logins |
| C3 | Done (`76d7e44`) | Logic bug | The parent idle-lock never engages, and it can be bypassed by navigating to `/` |
| C4 | Done | Possibly breaking | `DELETE /household` fails for households with children (RESTRICT FK), and is non-atomic |
| C5 | Done | Broken feature | Invitation-token flow is not usable end to end |
| C6 | Done (`76d7e44`) | Breaking UI bug | Kid Login Account ID boxes pre-fill `"\u0000"` (`'\0'`), blocking keyboard typing under `maxlength="1"` |
| C7 | Done (`76d7e44`) | Breaking UI bug | Missing `<MudPopoverProvider />` in `App.razor` breaks MudBlazor v9 menus and selects |
| M1 | Done | Bug | Real-time: WebSocket auth fails (`Firebase`, `TestFirebase`, `Child`), groups lost on reconnect, currency push ignored |
| M2 | Done | Bug | Committed transaction can still return 500 (push inside `try`, rollback of a committed transaction) |
| M3 | Done | Logic | Currency change to fewer decimals leaves a balance remainder that can never be debited, and the display rounds it |
| M4 | Done | Logic / abuse | **Decision: fix.** 9 rapid attempts permanently lock any child account; timing/status enumeration considerations |
| M5 | Done | Logic | IP-ban ladder punishes shared NATs; ban count never decays; typos burn the budget |
| M6 | Done | Client bug | ChildrenHistory lock badge never clears, so the child can't select themselves after an unlock |
| M7 | Done | Client bug | Child "History" nav link points to a non-existent route |
| M8 | Done (`76d7e44`) | Client bug | Reloading `/parent`, `/parent/children/{id}`, or `/child` forces a new login |
| M9 | Done | Logic | Parent PIN "verify" = set-to-self: audit pollution, no attempt limit, traps PIN-less parents |
| M10 | Done (`76d7e44`) | Possibly breaking | CI red on headed Playwright E2E; E2E parent-auth helper couldn't authenticate |
| M11 | Done | Performance | `getIdToken(true)` forces a network token refresh on every API call |
| M12 | Done (`76d7e44`) | Client UI bug | Unauthenticated "Log out" button, nav rail/bottom bar, and double `MudMainContent` render on login pages |
| L1–L11 | Done | Mixed | Races, hardening, Railway/Aspire config defaults, OTLP hygiene, small correctness issues |

---

## 🔴 Critical / High

### C1. Household join via unverified email + `ILIKE` wildcard *(Fixed in `76d7e44`)*

**Where:** [HouseholdService.cs](../../../src/Application/PocketMoney.Application/HouseholdService.cs) `AutoRegisterAsync`, [HouseholdEndpoints.cs](../../../src/Presentation/PocketMoney.Api/Endpoints/HouseholdEndpoints.cs) `FirebaseEmail`

**What:** `GET /household` auto-registers an unknown Firebase UID. If the token's `email` matches a pending invitation, the caller joins that household as a full parent.

1. **`email_verified` was never checked.** Anyone could sign up via Firebase Email/Password with an invitee's address (`email_verified=false`) and call `GET /household` to join a stranger's household as a full parent.
2. **`EF.Functions.ILike(i.InvitedEmail, email)` treated the caller's email as a LIKE pattern.** `_` and `%` are legal in email local parts (`%@gmail.com` matched any Gmail invitee).

**Resolution (`76d7e44`):**
- Replaced `ILike` with exact, case-insensitive comparison (`i.InvitedEmail.ToLower() == normalized`).
- Honoured pending invitations only when `FirebaseClaims.IsEmailVerified(user)` is strictly `true`.
- Returned `403 email_not_verified` when an unverified caller matches a pending invitation **without** creating a solo household (so the legitimate invitee is never trapped).

### C2. A parent's manual lock is replaced after 3 failed attempts *(Fixed in `76d7e44`)*

**Where:** [ChildAuthService.cs](../../../src/Application/PocketMoney.Application/ChildAuthService.cs) `LoginAsync` / `ApplyLockoutLadder`

**What:** A manual lock sets `LockedUntil = MaxValue` and leaves `UnsuccessfulLoginAttempts` untouched (often 0). Attempts against a locked account ran the ladder and overwrote `LockedUntil` with `now + 5 min` at counter == 3 (or `now + 15 min` at counter == 6). Also, `UnsuccessfulLoginAttempts` (`byte`) wrapped to 0 at 256.

**Resolution (`76d7e44`):** `ApplyLockoutLadder` never shortens an existing lock (`newLockedUntil > current`) and saturates `UnsuccessfulLoginAttempts` at `byte.MaxValue`.

### C3. Parent idle-lock never engages, and it can be bypassed *(Fixed in `76d7e44`)*

**Where:** [InactivityTimerService.cs](../../../src/Presentation/PocketMoney.Client/Services/InactivityTimerService.cs), [AppState.cs](../../../src/Presentation/PocketMoney.Client/Services/AppState.cs), [ParentDashboard.razor](../../../src/Presentation/PocketMoney.Client/Pages/ParentDashboard.razor), [ParentIdleUnlock.razor](../../../src/Presentation/PocketMoney.Client/Components/ParentIdleUnlock.razor)

**What:** Nothing subscribed to `OnInactivityTimeout`; `IsParentLocked` lived only in memory (visiting `/` bypassed it); the timer was never stopped on logout/child login; and PIN-less parents had no escape hatch.

**Resolution (`76d7e44`):** Wired `OnInactivityTimeout` → `AppState.LockParentAsync()`, persisted `pm_parent_locked` across reloads/`/`, stopped the timer on logout/child login, added a "Sign out" button to `ParentIdleUnlock`, and added `parentIdleTimeoutSeconds` runtime override support in `pm-config.json`.

### C4. `DELETE /household` fails with children, and is non-atomic

**Where:** [HouseholdService.cs](../../../src/Application/PocketMoney.Application/HouseholdService.cs) `DeleteAsync`, [M001 migration](../../../src/Infrastructure/PocketMoney.Persistence/Migrations/20260817001529_M001_InitialSchema.cs) `fk_children_parents_creator_id`

**What:**
- `children.creator_id → parents` is `ON DELETE RESTRICT`. Deleting the household cascades to both `parents` and `children`. The parents cascade fires first, and the RESTRICT check finds children not yet cascade-deleted, raising `violates foreign key constraint`. (Notably, [TestAuthEndpoints.cs](../../../src/Presentation/PocketMoney.Api/Endpoints/TestAuthEndpoints.cs) `/api/v1/test/cleanup` already had to implement explicit FK-ordered deletion inside a transaction for this exact reason.)
- Each `ExecuteDeleteAsync` commits immediately on its own connection round-trip, and the `HouseholdDeleted` audit row is written afterward by `SaveChangesAsync`. The comment `"Logged BEFORE the delete so it commits in the same transaction"` is false.

**Fix:** First write an integration test seeding owner + second parent + child + transaction + invitation, then wrap `DeleteAsync` in an explicit database transaction (`BeginTransactionAsync`, compatible with Aspire's `EnrichNpgsqlDbContext(DisableRetry = true)`), persist the `HouseholdDeleted` audit row, and delete in explicit FK-safe order (`Transactions` → `Children` → `HouseholdInvitations` → `Parents` → `Households`) before `CommitAsync`.

### C5. Invitation-token flow cannot work end to end

**Where:** [LoggingInvitationEmailDispatcher.cs](../../../src/Application/PocketMoney.Application/LoggingInvitationEmailDispatcher.cs), [ParentLogin.razor](../../../src/Presentation/PocketMoney.Client/Pages/ParentLogin.razor), [PocketMoney.AppHost/Program.cs](../../../src/Orchestration/PocketMoney.AppHost/Program.cs)

**What:**
- `LoggingInvitationEmailDispatcher` logs `{ClientBaseUrl}/invitations/accept?token=***`, so the raw token never leaves the server even in `Development` (`issue-0101` had to add `/api/v1/test/invitations/create` to test invitation acceptance).
- The client had no `/invitations/accept` route; it reads `?invite=` on `/login/parent`.
- Under Aspire (`http` profile) the client runs at `http://localhost:5117` while `appsettings.json` defaults `ClientBaseUrl` to `https://localhost:7230`; in Railway Production (`https://client-production-ba8c.up.railway.app/`), `Client:AllowedOrigins` is configured while `ClientBaseUrl` is not listed in CI/CD doc §4.4.

**Fix:**
- Resolve the client base URL cleanly (explicit `ClientBaseUrl`, falling back outside Development when still `localhost` to the first non-localhost `Client:AllowedOrigins` origin such as `https://client-production-ba8c.up.railway.app`).
- Generate `{baseUrl}/login/parent?invite={token}` and log the real token **only** when `IHostEnvironment.IsDevelopment()` is `true` (strictly redacted as `***` in Production/Staging/Test).
- Add a client `/invitations/accept` route (`?token=` / `?invite=`) that forwards into `AppState.PendingInviteToken` / `/login/parent?invite=…` so both URL shapes work.

### C6. Kid Login Account ID boxes pre-fill `"\u0000"`, blocking keyboard typing *(Fixed in `76d7e44`)*

**Where:** [AccountIdInput.razor](../../../src/Presentation/PocketMoney.Client/Components/AccountIdInput.razor) *(discovered during live `/browser` verification)*

**What:** `_chars` (`new char[5]`, initialized to `'\0'`) bound `value="@(_chars[idx].ToString())"` (`"\u0000"`, length 1) with `maxlength="1"`, preventing keyboard typing into all 5 boxes, and `TrimEnd('\0')` kept leading/interior NULs.

**Resolution (`76d7e44`):** Rendered `string.Empty` for `'\0'`, stripped all `'\0'` slots in `Value`, and awaited JS focus inside `try/catch`.

### C7. Missing `<MudPopoverProvider />` broke MudBlazor v9 menus and selects *(Fixed in `76d7e44`)*

**Where:** [App.razor](../../../src/Presentation/PocketMoney.Client/App.razor) *(discovered during `issue-0101` E2E verification of `D4`/`T4`)*

**What:** MudBlazor v9 requires `<MudPopoverProvider />` at the root component level; without it, `<MudMenu>` (household gear menu) and `<MudSelect>` (currency selector) could not render popovers.

**Resolution (`76d7e44`):** Added `<MudPopoverProvider />` to `App.razor` and verified via real Playwright E2E tests (`D4`, `T4`).

---

## 🟠 Medium

### M1. Real-time updates are only partly working
**Where:** [Program.cs](../../../src/Presentation/PocketMoney.Api/Program.cs), [FirebaseAuthenticationExtensions.cs](../../../src/Infrastructure/PocketMoney.Authentication/FirebaseAuthenticationExtensions.cs), [JwtBearerChallenge.cs](../../../src/Infrastructure/PocketMoney.Authentication/JwtBearerChallenge.cs), [LedgerHubService.cs](../../../src/Presentation/PocketMoney.Client/Services/LedgerHubService.cs), [ChildDashboard.razor](../../../src/Presentation/PocketMoney.Client/Pages/ChildDashboard.razor)
1. Browser WebSockets pass the bearer JWT as `?access_token=…` on `/hubs/ledger`. While `issue-0101` updated `SelectFirebaseOrTestScheme` to peek at `Query["access_token"]`, none of the three `JwtBearer` handlers (`Firebase`/`FirebaseReal`, `TestFirebase`, or `Child`) sets `JwtBearerEvents.OnMessageReceived` to populate `ctx.Token`, so WebSocket handshakes fail with 401.
2. `LedgerHubService` has no `Reconnected` handler: after an automatic reconnect, `child_{id}` group membership is lost.
3. The currency-change push `(balance, { currencyKey })` updates only `CurrentBalance` on `ChildDashboard.razor`; currency symbol, title, and `DecimalDigits` stay stale.
4. Low: open hub connections keep receiving pushes if a security-stamp rotation occurs while connected (`Child` `OnTokenValidated` runs at connect/reconnect time; validating stamp in `LedgerHub.JoinChildGroup` as well prevents stale tokens from joining).

**Fix:** Extract `access_token` on `/hubs` in `JwtBearerEvents.OnMessageReceived` for `Firebase`/`FirebaseReal`, `TestFirebase`, and `Child`; re-invoke `JoinChildGroup` in `_connection.Reconnected`; parse `currencyKey` (or re-fetch `GetChildMeAsync`) in `ChildDashboard` `OnBalanceUpdated`; verify child security stamp in `LedgerHub.JoinChildGroup`.

### M2. Committed transaction, then a 500
**Where:** [TransactionService.cs](../../../src/Application/PocketMoney.Application/TransactionService.cs) `CreateAsync`
`ledgerPush.PushTransactionAsync` runs inside `try` after `tx.CommitAsync(ct)`. If the push throws (or `ct` cancels right after commit), the `catch` block calls `tx.RollbackAsync(ct)` on an already-committed transaction, throwing `InvalidOperationException` and returning 500 even though the ledger entry is permanently committed — inviting client retries that double-book the transaction.
**Fix:** Move `ledgerPush.PushTransactionAsync` outside the DB transaction `try/catch`, pass `CancellationToken.None`, and wrap it in a best-effort `try/catch` with structured warning logging.

### M3. Currency change leaves a remainder that can never be debited
**Where:** [ChildService.cs](../../../src/Application/PocketMoney.Application/ChildService.cs) `ChangeCurrencyAsync`, [ChangeCurrencyDialog.razor](../../../src/Presentation/PocketMoney.Client/Pages/Dialogs/ChangeCurrencyDialog.razor), [MoneyFormat.cs](../../../src/Presentation/PocketMoney.Client/Services/MoneyFormat.cs)
Switching `USD 10.50` → `JPY` (0 decimals) keeps `CurrentBalance = 10.50`. Per SDS §9.4 (`"rejected, never rounded"`), subsequent `JPY` debits must have 0 fractional digits, so the `.50` fraction can never be debited while `MoneyFormat` (`F0`) displays a rounded value (`¥11` / `¥10`).
**Fix:** Enforce SDS §9.4 ("rejected, never rounded"): reject `ChangeCurrencyAsync` with `409 currency_precision_conflict` when `decimal.Round(child.CurrentBalance, target.DecimalDigits) != child.CurrentBalance`, and warn + disable confirmation in `ChangeCurrencyDialog` until the fractional balance is settled in the current currency.

### M4. Instant permanent lock + account enumeration (decision: **fix**)
**Where:** [ChildAuthService.cs](../../../src/Application/PocketMoney.Application/ChildAuthService.cs), [Constants.cs](../../../src/Cross%20Layer/PocketMoney.Global/Constants.cs) `Lockout` / `IpBan`
Attempts made during an active lock still advance `UnsuccessfulLoginAttempts`, so 9 rapid wrong PINs within seconds permanently lock any child account (below the 10-attempt IP-ban threshold).
**Fix (agreed, aligned with API Spec §2.1 & UI Spec §3.1):**
- (a) While any lock is active (`IsPermanentlyLocked` or `LockedUntil > now`), do **not** advance `UnsuccessfulLoginAttempts` or `ApplyLockoutLadder`. Still record `LoginAttempt` and evaluate `IpBan` so hammering triggers an IP ban.
- (b) Enumeration analysis: API Spec §2.1 and UI Spec §3.1 require checking lock state **before** PIN verification and returning `423` (`ChildrenHistory` caches lock badges exclusively from `423` responses, and checking PIN first would leak PIN correctness on locked accounts). Keep pre-PIN `423` while equalizing unknown-account `401` vs wrong-PIN `401` latency via a dummy `PinHasher.Verify` so timing cannot enumerate valid 5-char Base-31 IDs (`31^5 = 28.6M` space, capped at 10 attempts/IP).
- Update `Lockout_ladder_6_failures_*` and `Lockout_ladder_9_failures_*` tests to advance `FakeTimeProvider` past each timed lock expiry before the next tier's failures, and add tests proving hammering during an active timed lock does not escalate to tier 2 or permanent lock.

### M5. IP-ban ladder is harsh on shared networks
**Where:** [ChildAuthService.cs](../../../src/Application/PocketMoney.Application/ChildAuthService.cs), [AccountIdInput.razor](../../../src/Presentation/PocketMoney.Client/Components/AccountIdInput.razor), [Constants.cs](../../../src/Cross%20Layer/PocketMoney.Global/Constants.cs)
- `BanCount` never decays, so an IP banned once months ago escalates permanently toward 30-day bans.
- `AccountIdInput` accepts excluded Base-31 lookalike characters (`O I S U Q`), burning the child's and IP's failure budget on simple typos.
- `Constants.IpBan` comment `"IP bans apply app-wide"` is inaccurate: only child login checks `IpBans` (SRS NFR-4).

**Fix:** Decay `BanCount` back to `0` after a quiet period following `BannedUntil` expiry (e.g., `Constants.IpBan.BanDecayDays = 30` with no active ban); normalize `O→0` and `I→1` and ignore excluded characters (`S`, `U`, `Q`) in `AccountIdInput`; don't count format-invalid requests toward the IP-ban counter (still log `LoginAttempt` for audit); fix the `Constants.IpBan` comment.

### M6. ChildrenHistory lock badge sticks forever
**Where:** [pm-interop.js](../../../src/Presentation/PocketMoney.Client/wwwroot/pm-interop.js) `upsertChildrenHistory`, [ChildrenHistory.razor](../../../src/Presentation/PocketMoney.Client/Pages/ChildrenHistory.razor)
`lockedUntil ?? prev.lockedUntil` preserves `"permanent"` even after a parent unlocks the child and the child logs in via `/login/child`, and `PickChild` blocks clicking a `"permanent"` entry on `/children-history` even after a parent unlocked them server-side (since UI Spec §3.1 notes the client only learns lock state by attempting login!).
**Fix:** Clear `lockedUntil` explicitly on `upsertChildrenHistory` when `lockedUntil` is `null` (successful login), and allow tapping entries on `ChildrenHistory` (or provide a retry tap) so a parent-unlocked child can re-enter PIN-only login and clear the stale cached badge.

### M7. Dead child "History" nav link
**Where:** [MainLayout.razor](../../../src/Presentation/PocketMoney.Client/Layout/MainLayout.razor)
Links to `/child/history`, which no page declares (`NotFound`). Per SRS FR-C3/FR-C4, UI Spec §7.5, and `ui_prototype_v03.html` (`scr-child-home`), the child view is a single home screen (`/child`) combining balance and timeline.
**Fix:** Remove the dead `/child/history` link from `MainLayout.razor` (leaving `/child` `"Money"`, symmetric with Parent's `/parent` `"Home"`).

### M8. Reloading a parent or child page forces a new login *(Fixed in `76d7e44`)*
**Where:** [AppState.cs](../../../src/Presentation/PocketMoney.Client/Services/AppState.cs), [ParentDashboard.razor](../../../src/Presentation/PocketMoney.Client/Pages/ParentDashboard.razor), [ChildDrillDown.razor](../../../src/Presentation/PocketMoney.Client/Pages/ChildDrillDown.razor), [ChildDashboard.razor](../../../src/Presentation/PocketMoney.Client/Pages/ChildDashboard.razor)
**Resolution (`76d7e44`):** Added idempotent `AppState.EnsureRestoredAsync()` and invoked it at the top of `OnInitializedAsync` across parent and child routes; verified by bUnit and Playwright E2E reload tests (`E8`, `CD3`, `R1`, `R4`).

### M9. Parent PIN "verify" = set-to-self
**Where:** [PocketMoneyApiClient.cs](../../../src/Presentation/PocketMoney.Client/Services/PocketMoneyApiClient.cs) `VerifyParentPinAsync`, [HouseholdService.cs](../../../src/Application/PocketMoney.Application/HouseholdService.cs) `SetMyPinAsync`, [ParentDashboard.razor](../../../src/Presentation/PocketMoney.Client/Pages/ParentDashboard.razor)
- Every idle-unlock calls `PUT /parents/me/pin` with `(pin, pin)`, re-hashing the PIN in Postgres and writing a spurious `ParentPinChanged` audit log row.
- There is no attempt limit or cooldown, allowing all 10,000 4-digit PINs to be brute-forced on an unattended locked browser.
- A parent with `HasPin == false` receives a confusing `400 currentPin must be omitted on the first-time PIN set`.
- `ParentDashboard` gear menu has no "Change Parent PIN" option after onboarding.

**Fix:** Add `POST /api/v1/household/parents/me/pin/verify` (read-only hash check, no `ParentPinChanged` audit spam, `409 parent_pin_not_set` when `HasPin == false`, per-parent brute-force attempt limiter with timed cooldown); switch `PocketMoneyApiClient.VerifyParentPinAsync` and `ParentIdleUnlock` to use it; add "Change Parent PIN" / "Set Parent PIN" to `ParentDashboard`'s gear menu.

### M10. CI red; E2E auth helper broken *(Fixed in `76d7e44`)*
**Where:** [ci.yml](../../../.github/workflows/ci.yml), [PlaywrightFixture.cs](../../../tests/PocketMoney.Client.Test/E2E/PlaywrightFixture.cs), [TestAuthOptions.cs](../../../src/Infrastructure/PocketMoney.Authentication/TestAuthOptions.cs)
**Resolution (`76d7e44`):** Tagged all E2E classes `[Trait("Category", "E2E")]` and filtered `--filter "Category!=E2E"` in CI; defaulted `PlaywrightFixture` to headless (`POCKETMONEY_E2E_HEADLESS` / `e2e.headed.runsettings`); added server-gated non-Production Test Auth (fail-fast & zero registration in `Production`, verified by `TestAuthSecurityTests`); rewrote all 62 E2E tests with real UI sign-in and zero silent skips.

### M11. Forced token refresh on every API call
**Where:** [firebase-auth.js](../../../src/Presentation/PocketMoney.Client/wwwroot/firebase-auth.js) `getIdToken`
`user.getIdToken(true)` forces a Firebase network token refresh on every single API request.
**Fix:** Use `user.getIdToken()` so Firebase returns the cached valid ID token and refreshes automatically near expiry.

### M12. Unauthenticated "Log out" button and nav chrome on login pages *(Fixed in `76d7e44`)*
**Where:** [MainLayout.razor](../../../src/Presentation/PocketMoney.Client/Layout/MainLayout.razor), [BaseLayout.razor](../../../src/Presentation/PocketMoney.Client/Layout/BaseLayout.razor) *(discovered during live `/browser` verification)*
**Resolution (`76d7e44`):** Guarded `Authenticated`, `NavigationRail`, `Footer` `<SectionContent>` blocks and `has-shell` behind `State.Current != SessionKind.None`, and removed the duplicate nested `<MudMainContent>`.

---

## 🟡 Low

| ID | Where | Issue | Fix |
|----|-------|-------|-----|
| L1 | [TimelineCursor.cs](../../../src/Application/PocketMoney.Application/TimelineCursor.cs) | A crafted cursor with a non-UTC offset makes Npgsql throw: 500 instead of 400. | `.ToUniversalTime()` after parsing. |
| L2 | [ChildService.cs](../../../src/Application/PocketMoney.Application/ChildService.cs), [HouseholdService.cs](../../../src/Application/PocketMoney.Application/HouseholdService.cs), [ChildAuthService.cs](../../../src/Application/PocketMoney.Application/ChildAuthService.cs) | Check-then-insert races: child cap; auto-join parent cap; concurrent `IpBan` insert → unique violation (500, failed-attempt audit lost); account-ID collision at save → 500. | Transaction/locking around cap checks, retry/reload on unique violation (`23505`), concurrency/atomic update handling. |
| L3 | [InvitationService.cs](../../../src/Application/PocketMoney.Application/InvitationService.cs) `AcceptAsync` | A serialization failure at `CommitAsync` throws `PostgresException(40001)` directly (not wrapped in `DbUpdateException`): 500. Also every `DbUpdateException` is mapped to `parent_cap_reached` even when caused by duplicate parent PK. | Catch `PostgresException` (`40001` / `23505`) and `DbUpdateException`; map duplicate parent PK to `AlreadyInHousehold` and serialization failure to `ParentCapReached` / conflict. |
| L4 | [Program.cs](../../../src/Presentation/PocketMoney.Api/Program.cs), [appsettings.json](../../../src/Presentation/PocketMoney.Api/appsettings.json), [appsettings.Development.json](../../../src/Presentation/PocketMoney.Api/appsettings.Development.json), [client Dockerfile](../../../src/Presentation/PocketMoney.Client/Dockerfile) | Prod/dev config drift: `appsettings.json` sets `ClientBaseUrl` to `https://localhost:7230` while dev/Aspire runs on `http://localhost:5117` and Railway Prod sets `Client:AllowedOrigins` (`https://client-production-ba8c.up.railway.app`) without `ClientBaseUrl` (CI/CD doc §4.4); `Client/Dockerfile` defaults `PM_API_BASE` to `:5199` instead of `:5156`. *(Redundant `.WithHeaders("Authorization")` already removed in `76d7e44`.)* | Align dev defaults (`:5156` / `:5117`), infer non-localhost `ClientBaseUrl` from `Client:AllowedOrigins` when unset/localhost in non-Development, and log a startup warning in `Production` if CORS origins still point only to `localhost` (without crashing live Railway startup). |
| L5 | [M001 migration](../../../src/Infrastructure/PocketMoney.Persistence/Migrations/20260817001529_M001_InitialSchema.cs) | `transactions.creator_id → parents` is `CASCADE`: removing a parent individually would delete append-only ledger rows. | Add forward-only migration `M002` changing `fk_transactions_parents_creator_id` to `ON DELETE RESTRICT` (safe alongside C4's explicit `Transactions` → `Parents` deletion order). |
| L6 | [ChildJwtTokenIssuer.cs](../../../src/Application/PocketMoney.Application/ChildJwtTokenIssuer.cs), [AuditService.cs](../../../src/Application/PocketMoney.Application/AuditService.cs), [AuditLog.cs](../../../src/Domain/PocketMoney.Domain/Entities/AuditLog.cs) | `DateTimeOffset.UtcNow` used instead of injected `TimeProvider`. | Inject `TimeProvider` into `ChildJwtTokenIssuer` and `AuditService`. |
| L7 | [AppState.cs](../../../src/Presentation/PocketMoney.Client/Services/AppState.cs), [SessionStore.cs](../../../src/Presentation/PocketMoney.Client/Services/SessionStore.cs) | The raw Firebase ID token is persisted in `pm_session` (`localStorage`) even though `RestoreSessionAsync` never reads it back (unnecessary XSS surface). | Persist only `{ role: "parent" }` (no raw Firebase JWT) in `pm_session`. |
| L8 | [HouseholdService.cs](../../../src/Application/PocketMoney.Application/HouseholdService.cs) `BuildResponseAsync` | `parents[0]` throws `ArgumentOutOfRangeException` during a concurrent household delete; `CurrencyType.Parse(...)!` crashes if a key is ever retired. | Guard empty `parents` and null `CurrencyType.Parse` fallback. |
| L9 | [ChildDashboard.razor](../../../src/Presentation/PocketMoney.Client/Pages/ChildDashboard.razor), [TimelineList.razor](../../../src/Presentation/PocketMoney.Client/Components/TimelineList.razor), [Base31Generator.cs](../../../src/Cross%20Layer/PocketMoney.Global/Base31Generator.cs) | `ChildDashboard` leaves an unhandled exception on non-401 API errors; `TimelineList` scroll watcher attaches only when page 1 had rows and `ReloadAsync` during an in-flight fetch can drop items; `Base31Generator` uses `b % 31` (modulo bias on `0..255`). | Catch non-401 `ApiException` on `ChildDashboard`; guard `TimelineList` reload/watcher lifecycle; use `RandomNumberGenerator.GetInt32(Alphabet.Length)` in `Base31Generator`. |
| L10 | [InputValidation.cs](../../../src/Application/PocketMoney.Application/InputValidation.cs) `SanitizeReason` | Broad emoji ranges strip ordinary symbols (`✓`, `⬅`, `⌘`), while bidi override/isolate controls (`U+202A..U+202E`, `U+2066..U+2069`) and C1 controls (`U+0080..U+009F`) pass through. | Strip C1 and bidi format controls (`UnicodeCategory.Control` / bidi codepoints) and check emoji via rune/surrogate-pair whitelist ranges so BMP punctuation/dingbats like `✓` survive when allowed or only non-whitelisted pictographs are stripped cleanly. |
| L11 | [PocketMoney.AppHost/Program.cs](../../../src/Orchestration/PocketMoney.AppHost/Program.cs), [PocketMoney.Api/Program.cs](../../../src/Presentation/PocketMoney.Api/Program.cs), [Extensions.cs](../../../src/Orchestration/PocketMoney.ServiceDefaults/Extensions.cs) | *(Post-`issue-0102` Aspire review)* (1) `AppHost` does not wire the `client` HTTP endpoint into `api`'s `ClientBaseUrl`; (2) Serilog's `OTEL_EXPORTER_OTLP_HEADERS` parser does not URL-decode percent-encoded header values per OTLP spec; (3) `ServiceDefaults` registers `Logging.AddOpenTelemetry` even when hosts use Serilog's own OTLP sink. | Pass `ClientBaseUrl` (`client.GetEndpoint("http")`) in `AppHost`, `Uri.UnescapeDataString` OTLP header values, and avoid redundant OTel logger provider registration when Serilog owns logging. |

---

## Updated fix order (remaining open items)

1. **C4**: `DELETE /household` integration test with full household subtree + single atomic transaction in FK-safe order.
2. **C5 + M9**: Invitation URL/redaction + `/invitations/accept` route + Aspire `ClientBaseUrl`, and dedicated `POST /household/parents/me/pin/verify` + Change-PIN UI.
3. **M4 + M5 + M6**: Child lockout active-lock freeze + timing hardening, IP-ban `BanCount` decay + Base-31 input normalization, `ChildrenHistory` lock badge clearing & retry.
4. **M1 + M2 + M3 + M7 + M11**: SignalR WebSocket `OnMessageReceived` across all schemes + reconnect group rejoin + currency push, post-commit SignalR push isolation, `409` currency precision guard, remove dead `/child/history` nav link, and `getIdToken()` caching.
5. **L1–L11**: Cursor UTC normalization, concurrency/error mapping, Railway/Aspire config & OTLP hygiene, `M002` `transactions.creator_id` RESTRICT migration, `TimeProvider` injection, `pm_session` token minimization, defensive guards, and `SanitizeReason` hardening.
