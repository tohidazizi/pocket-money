# Pocket-Money: Fix Checklist v01.1.0

Tracks every finding in [code_review_v01.1.0.md](code_review_v01.1.0.md).
Legend: `[ ]` open · `[~]` in progress · `[x]` done (code + tests implemented & verified) · `[-]` won't fix (reason noted)

Every fix must:
1. Reference its ID in the commit message (e.g. `fix(C4): …`).
2. Add or adjust tests: Api integration tests (`tests/PocketMoney.Api.Test`), unit tests (`tests/PocketMoney.Application.Test`, `tests/PocketMoney.Client.Test/Unit`), or UI E2E tests (`tests/PocketMoney.Client.Test/E2E`).
3. Keep `dotnet build` warning-free (no new compiler or analyzer warnings).

---

## 🔴 Critical / High

### C1: Household join via unverified email + `ILIKE` wildcard
- [x] Replace `ILike` with an exact, case-insensitive comparison
- [x] Honour an invitation only when the Firebase `email_verified` claim is `true`
- [x] Unverified caller matching a pending invitation → `403 email_not_verified`, nothing created
- [x] Endpoint reads `email_verified`; new `ErrorCodes.EmailNotVerified`
- [x] Tests: verified join, unverified rejected (no rows), unverified + no invitation → own household, `_`/`%` wildcard emails don't match, claim parsing, E2E `P10` *(verified in `76d7e44`)*

### C2: Manual lock downgraded by the lockout ladder
- [x] The ladder never shortens an existing lock (`max(current, tier)`)
- [x] `UnsuccessfulLoginAttempts` saturates at `byte.MaxValue` (no wrap)
- [x] Tests: manual lock survives failures reaching tiers 3 and 6 (and correct PIN after tier expiry); saturated counter keeps the permanent lock; E2E `C9` *(verified in `76d7e44`)*

### C3: Parent idle-lock never engages / bypassable
- [x] `InactivityTimerService.OnInactivityTimeout` → `AppState.LockParentAsync()`
- [x] Lock flag persisted (`pm_parent_locked`) and honoured by `RestoreSessionAsync`
- [x] Timer starts with a parent session, stops on logout / child login
- [x] Password sign-in clears the lock; unlock resets the timer
- [x] Overlay gets a "Sign out" escape hatch (forgot PIN / no PIN)
- [x] Optional `parentIdleTimeoutSeconds` in `pm-config.json` (ops/E2E override; default 5 minutes)
- [x] Unit tests (bUnit): timer fires/stops/resets, AppState lock/restore/logout, overlay sign-out
- [x] E2E tests: idle lock engages (`E10`), `/` does not bypass it, sign-out clears it, stale flag without a session shows no overlay (`E9`) *(verified in `76d7e44`)*

### C4: `DELETE /household` with children / non-atomic
- [x] Test: `Owner_can_delete_household_with_children_transactions_second_parent_and_invitations_atomically` in `HouseholdIntegrationTests`
- [x] Wrap deletion in a single DB transaction (`BeginTransactionAsync`) deleting in explicit FK-safe order (`Transactions` → `Children` → `HouseholdInvitations` → `Parents` → `Households`) together with `SaveChangesAsync`
- [x] Update comment in `HouseholdService.DeleteAsync` to match actual transactional execution

### C5: Invitation-token flow unusable
- [x] Email link format `{ClientBaseUrl}/login/parent?invite={token}` (with non-Development fallback to `Client:AllowedOrigins` when `ClientBaseUrl` is still localhost, e.g. Railway Production)
- [x] Add client `/invitations/accept` route (`AcceptInvitation.razor`) forwarding `?token=` / `?invite=` into `/login/parent?invite=…` (or `/parent` when already signed in as parent)
- [x] Log the raw token in `Development` only (`***` in Production/Staging/Test/unset)
- [x] Tests: `InvitationEmailDispatcherTests` (3 unit scenarios passing), `AcceptInvitation` bUnit test passing, E2E `?invite=` flow (`P9`)

### C6: Kid Login Account ID boxes pre-fill `"\u0000"` and block keyboard typing
- [x] Bind empty string (`""`) instead of `"\u0000"` when `_chars[idx] == '\0'`
- [x] Strip interior/leading `'\0'` characters from `AccountIdInput.Value` and `await` JS focus interop inside `try/catch`
- [x] Tests: bUnit + Playwright E2E (`C1`–`C10`) *(verified in `76d7e44`)*

### C7: Missing `<MudPopoverProvider />` in `App.razor` broke MudBlazor v9 menus and selects
- [x] Add `<MudPopoverProvider />` to `App.razor`
- [x] Tests: Playwright E2E household menu (`D4`) and currency select (`T4`) *(verified in `76d7e44`)*

---

## 🟠 Medium

### M1: Real-time (SignalR)
- [x] `JwtBearerChallenge.ProblemDetailsEvents().OnMessageReceived` reads `access_token` for `/hubs/*` across `Firebase`/`FirebaseReal`, `TestFirebase`, and `Child` schemes
- [x] Client rejoins `child_{id}` in `_connection.Reconnected` (`LedgerHubService`)
- [x] Child dashboard handles the currency-change push (`TryExtractCurrencyChange` updates currency symbol/title/digits immediately and marshals via `InvokeAsync`)
- [x] Validate child `SecurityStamp` in `LedgerHub.JoinChildGroup` (aborts stale connection)
- [x] Tests: `M1_JwtBearerChallenge_OnMessageReceived_*` unit test, `ChildDashboard_TryExtractCurrencyChange_*` bUnit test, and `SignalR_ledger_hub_accepts_access_token_query_parameter_*` API test

### M2: 500 after a committed transaction
- [x] Move `ledgerPush.PushTransactionAsync` outside the DB transaction `try/catch`, pass `CancellationToken.None`, best-effort and logged (same guard added on `ChildService.ChangeCurrencyAsync`)
- [x] Tests: `Post_commit_SignalR_push_failure_still_returns_Created_without_500` in `TransactionIntegrationTests`

### M3: Currency change leaves a remainder that can't be debited
- [x] Enforce SDS §9.4 ("rejected, never rounded"): reject `ChangeCurrencyAsync` with `409 currency_precision_conflict` when `CurrentBalance` has more decimal places than target `DecimalDigits`
- [x] Warn and disable confirmation in `ChangeCurrencyDialog` when `CurrentBalance` has incompatible fractional precision
- [x] Tests: `Currency_change_carries_balance_numerically_and_rejects_fractional_precision_loss` in `ChildManagementIntegrationTests` + `ChangeCurrencyDialog_HasPrecisionConflict_*` unit test

### M4: Instant permanent lock + account enumeration (decision: fix)
- [x] Ladder does not advance while a lock is active (still audited in `LoginAttempts` and counted toward `IpBan`)
- [x] Preserve pre-PIN `423` lock response per API Spec §2.1 / UI Spec §3.1 while equalizing unknown-account `401` timing via dummy `PinHasher.Verify`
- [x] Update `Lockout_ladder_6/9_failures_*` tests to advance `FakeTimeProvider` past each timed lock's expiry
- [x] New tests: `Attempts_during_active_timed_lock_do_not_advance_counter_or_escalate_tier` (`LockoutLadderTests`) and `Hammering_active_5_minute_lock_does_not_escalate_to_permanent_lock_and_recovers_after_expiry` (`ChildLoginIntegrationTests`)

### M5: IP-ban ladder on shared networks
- [x] `BanCount` decay after a quiet period following ban expiry (`Constants.IpBan.BanDecayDays = 30`)
- [x] Client `AccountIdInput` normalizes `O→0`, `I→1` and ignores excluded Base-31 letters (`S`, `U`, `Q`)
- [x] Format-invalid requests remain audited in `LoginAttempts` without burning the shared IP-ban budget
- [x] Fix the `"app-wide"` comment in `Constants.IpBan`
- [x] Tests: `Ip_ban_count_decays_after_quiet_period_and_malformed_inputs_do_not_trigger_ip_ban` (`ChildLoginIntegrationTests`) + `AccountIdInput_normalizes_O_and_I_lookalikes_*` (`ClientUiRegressionTests`)

### M6: Sticky ChildrenHistory lock badge
- [x] Successful login explicitly clears `lockedUntil` (`lockedUntil ?? null` in `pm-interop.js`)
- [x] Locked entries on `ChildrenHistory` can be tapped to retry PIN login (so a parent-unlocked account can clear its cached badge)
- [x] Tests: `ChildrenHistory_allows_tapping_cached_locked_entry_to_retry_after_parent_unlock` (`ClientUiRegressionTests`)

### M7: Dead `/child/history` link
- [x] Remove dead `/child/history` link from `MainLayout.razor` (aligning with single-screen `/child` in SRS FR-C3/FR-C4 & `ui_prototype_v03.html`)
- [x] Tests: child nav assertions in `ClientUiRegressionTests`

### M8: Reload on parent and child pages forces login
- [x] Add idempotent `AppState.EnsureRestoredAsync()` and call on `/parent`, `/parent/children/{id}`, and `/child`
- [x] Unit & E2E reload tests (`E8`, `CD3`, `R1`, `R4`) *(verified in `76d7e44`)*

### M9: Parent PIN verify = set-to-self
- [x] `POST /api/v1/household/parents/me/pin/verify` (read-only hash check, no `ParentPinChanged` audit write, `409 parent_pin_not_set` when `HasPin=false`, per-parent `ParentPinAttemptLimiter` + 5-minute cooldown)
- [x] Client `VerifyParentPinAsync` & `ParentIdleUnlock` call `/pin/verify` and surface `HasPin=false` / cooldown messages cleanly
- [x] Add "Change Parent PIN" / "Set Parent PIN" menu item in `ParentDashboard.razor`
- [x] Tests: `ParentPinAttemptLimiterTests`, `Verify_pin_*` in `HouseholdIntegrationTests`, and `ParentIdleUnlock_*` in `ParentIdleLockUnitTests`

### M10: CI / E2E harness
- [x] Tag E2E tests `[Trait("Category", "E2E")]` and exclude from headless CI `api` job (`--filter "Category!=E2E"`)
- [x] Headless by default (`POCKETMONEY_E2E_HEADLESS` / `e2e.headed.runsettings` override)
- [x] Server-gated non-Prod Test Auth + Production safety tests (`TestAuthSecurityTests`) + 62/62 real UI E2E tests *(verified in `76d7e44`)*

### M11: Forced token refresh
- [x] Change `user.getIdToken(true)` to `user.getIdToken()` in `wwwroot/firebase-auth.js`

### M12: Unauthenticated "Log out" button & nav chrome on login pages
- [x] Guard `Authenticated`, `NavigationRail`, `Footer` sections and `has-shell` class in `MainLayout` behind `State.Current != SessionKind.None`
- [x] Remove duplicate nested `<MudMainContent>` inside `MainLayout`
- [x] Tests: bUnit + live browser & Playwright E2E verification *(verified in `76d7e44`)*

---

## 🟡 Low

- [x] **L1** Normalize `TimelineCursor.Decode` timestamp to UTC (`.ToUniversalTime()`); verified by `L1_TimelineCursor_Decode_normalizes_non_utc_offset_to_utc`
- [x] **L2** Concurrency hardening (`FOR UPDATE` household locking on child cap & auto-join parent cap, `IpBan` concurrent unique-violation recovery, child Account ID `23505` retry)
- [x] **L3** `InvitationService.AcceptAsync`: catch `PostgresException` (`40001` / `23505`) at commit and map duplicate parent PK (`AlreadyInHousehold`) vs serialization failure (`ParentCapReached`) accurately
- [x] **L4** Config alignment & safe prod diagnostics: align dev ports (`:5156` / `:5117` in `appsettings.Development.json` and `Client/Dockerfile`), infer non-localhost `ClientBaseUrl` from `Client:AllowedOrigins` in non-Development, and log a startup warning in `Production` if `Client:AllowedOrigins` still points only to `localhost` *(dead `.WithHeaders` removed in `76d7e44`)*
- [x] **L5** Forward-only EF migration `M002` (`20261230130000_M002_RestrictTransactionCreatorDelete`): change `fk_transactions_parents_creator_id` from `CASCADE` to `RESTRICT`; verified `HasPendingModelChanges() == false` in `LowSeverityHardeningTests`
- [x] **L6** Inject `TimeProvider` into `ChildJwtTokenIssuer` and `AuditService`; verified by `L6_ChildJwtTokenIssuer_and_AuditService_use_injected_TimeProvider`
- [x] **L7** Stop persisting the raw Firebase ID token in `pm_session` (`localStorage` stores `{ Role: "parent", Token: null }` only); verified in `ParentIdleLockUnitTests`
- [x] **L8** Defensive guards in `HouseholdService.BuildResponseAsync` (empty `parents` during concurrent delete; fallback currency if a stored key is ever retired)
- [x] **L9** Client & generator robustness (`ChildDashboard` non-401 error handling, `TimelineList` permanent scroll-observer container + versioned `ReloadAsync`, `Base31Generator` unbiased `RandomNumberGenerator.GetInt32`); verified in `ClientUiRegressionTests`
- [x] **L10** `InputValidation.SanitizeReason`: strip C1 & bidi override/isolate controls and preserve ordinary symbols (`✓`, `⬅`, `⌘`) while stripping non-whitelisted emoji (`✅`, `👿`); verified by `L10_SanitizeReason_*`
- [x] **L11** Aspire & OTLP hygiene (`issue-0102`): wire `ClientBaseUrl` from `client.GetEndpoint("http")` in `PocketMoney.AppHost`, URL-decode `OTEL_EXPORTER_OTLP_HEADERS` values in `PocketMoney.Api`, and skip redundant `Logging.AddOpenTelemetry` when Serilog owns log export
