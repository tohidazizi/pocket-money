# Pocket-Money: Code Review v01.1.0

| | |
|---|---|
| **Date** | 2026-12-29 |
| **Baseline** | `fcd7340` ("Upgrade solution to .NET 11") + uncommitted working tree at review time |
| **Scope** | All of `src/` (API, Application, Domain, Persistence, Authentication, Blazor client), EF migration `M001`, Dockerfiles, nginx template, CI workflow |
| **Build** | `dotnet build PocketMoney.slnx`: 0 warnings, 0 errors |
| **Tests** | Not executed during the review (integration tests need the local Postgres) |
| **Companion** | [fix_checklist_v01.1.0.md](fix_checklist_v01.1.0.md) tracks the status of every item below |

Severity levels: **C** = critical/high, **M** = medium, **L** = low. IDs are stable and are used in commit messages and the checklist.

---

## Summary

| ID | Category | Title |
|----|----------|-------|
| C1 | Security / logic | Household join by anyone using the invitee's email (unverified email + `ILIKE` wildcard) |
| C2 | Logic bug | A parent's manual lock is downgraded to a 5-minute lock by 3 failed child logins |
| C3 | Logic bug | The parent idle-lock never engages, and it can be bypassed by navigating to `/` |
| C4 | Possibly breaking | `DELETE /household` likely fails for households with children (RESTRICT FK), and is non-atomic |
| C5 | Broken feature | Invitation-token flow is not usable end to end |
| C6 | Breaking UI bug | Kid Login Account ID boxes pre-fill `"\u0000"` (`'\0'`), blocking keyboard typing under `maxlength="1"` |
| M1 | Bug | Real-time: WebSocket auth fails, groups lost on reconnect, currency push ignored |
| M2 | Bug | Committed transaction can still return 500 (push inside `try`, rollback of a committed transaction) |
| M3 | Logic | Currency change to fewer decimals leaves a balance remainder that can never be debited, and the display rounds it |
| M4 | Logic / abuse | **Decision: fix.** 9 rapid attempts permanently lock any child account; lock responses leak account existence |
| M5 | Logic | IP-ban ladder punishes shared NATs; ban count never decays; typos burn the budget |
| M6 | Client bug | ChildrenHistory lock badge never clears, so the child can't select themselves after an unlock |
| M7 | Client bug | Child "History" nav link points to a non-existent route |
| M8 | Client bug | Reloading `/parent` or `/parent/children/{id}` forces a new login |
| M9 | Logic | Parent PIN "verify" = set-to-self: audit pollution, no attempt limit, traps PIN-less parents |
| M10 | Possibly breaking | CI likely red: headed Playwright E2E runs inside `dotnet test`; E2E parent-auth helper can't authenticate |
| M11 | Performance | `getIdToken(true)` forces a network token refresh on every API call |
| M12 | Client UI bug | Unauthenticated "Log out" button, nav rail/bottom bar, and double `MudMainContent` render on login pages |
| L1–L10 | Mixed | Races, hardening, config defaults, small correctness issues |

---

## 🔴 Critical / High

### C1. Household join via unverified email + `ILIKE` wildcard

**Where:** [HouseholdService.cs](../../src/Application/PocketMoney.Application/HouseholdService.cs) `AutoRegisterAsync`, [HouseholdEndpoints.cs](../../src/Presentation/PocketMoney.Api/Endpoints/HouseholdEndpoints.cs) `FirebaseEmail`

**What:** `GET /household` auto-registers an unknown Firebase UID. If the token's `email` matches a pending invitation, the caller joins that household as a full parent.

1. **`email_verified` is never checked.** The Email/Password provider is enabled (the client calls `signInWithEmailAndPassword`). Anyone can call the Firebase REST `signUp` endpoint with the public `apiKey` in `firebase-config.json` and the invitee's address. That yields an ID token with `email=invitee@…` and `email_verified=false`. One call to `GET /household` makes them a parent in a stranger's household: they can see the children, move money, reset child PINs, and lock children.
2. **`EF.Functions.ILike(i.InvitedEmail, email)` uses the caller's email as a LIKE pattern.** `_` and `%` are legal in email local parts. `a_b@x.com` matches `axb@x.com`; `%@gmail.com` matches any Gmail invitee.

This path also bypasses the one-time invitation token entirely.

**Fix:**
- Exact, case-insensitive comparison (no pattern matching).
- An invitation is only honoured when `email_verified == true`.
- If an *unverified* caller matches a pending invitation, refuse with `403 email_not_verified` **without** creating a household. Otherwise the legitimate invitee would be trapped in a brand-new household (one parent, one household, ever).

### C2. A parent's manual lock is replaced after 3 failed attempts

**Where:** [ChildAuthService.cs](../../src/Application/PocketMoney.Application/ChildAuthService.cs) `LoginAsync` / `HandleFailedLoginAsync`

**What:** A manual lock sets `LockedUntil = MaxValue` and leaves `UnsuccessfulLoginAttempts` untouched (often 0). Attempts against a locked account still run the ladder. At counter == 3 the code assigns `LockedUntil = now + 5 min`, which **overwrites the permanent lock**. Scenario: parent locks → child taps 3 wrong PINs → waits 5 minutes → logs in. The same happens at counter == 6 (15 minutes).

Also, `UnsuccessfulLoginAttempts` is a `byte`, and attempts against a permanently locked account keep incrementing it. At 256 it wraps to 0, and at 3 the permanent lock is downgraded the same way.

**Fix:** The ladder must never shorten an existing lock (`LockedUntil = max(current, tier)`), and the counter saturates at `byte.MaxValue` instead of wrapping.

### C3. Parent idle-lock never engages, and it can be bypassed

**Where:** [InactivityTimerService.cs](../../src/Presentation/PocketMoney.Client/Services/InactivityTimerService.cs), [AppState.cs](../../src/Presentation/PocketMoney.Client/Services/AppState.cs), [ParentDashboard.razor](../../src/Presentation/PocketMoney.Client/Pages/ParentDashboard.razor), [ParentIdleUnlock.razor](../../src/Presentation/PocketMoney.Client/Components/ParentIdleUnlock.razor)

**What:**
- Nothing subscribes to `OnInactivityTimeout`, and nothing calls `AppState.LockParent()`. The FR-P6 shared-device guard does nothing.
- `IsParentLocked` is in memory only. Navigating to `/` runs `RestoreSessionAsync()`, which re-opens `/parent` **unlocked**.
- The timer is never stopped on logout or child login.
- Once the lock works, a parent without a PIN (or one who forgot it) has no way out of the overlay (see also M9).

**Fix:** Wire the timeout to `AppState`; persist the lock flag (`pm_parent_locked`) and honour it on restore; start the timer when a parent session begins and stop it when the session ends; add a "Sign out" escape hatch to the overlay. A password sign-in clears the lock.

### C4. `DELETE /household` likely fails with children, and is non-atomic

**Where:** [HouseholdService.cs](../../src/Application/PocketMoney.Application/HouseholdService.cs) `DeleteAsync`, [M001 migration](../../src/Infrastructure/PocketMoney.Persistence/Migrations/20260817001529_M001_InitialSchema.cs) `fk_children_parents_creator_id`

**What:**
- `children.creator_id → parents` is `ON DELETE RESTRICT`. Deleting the household cascades to both `parents` and `children`. The parents cascade fires first, and the RESTRICT check then finds children that have not yet been cascade-deleted, which raises `violates foreign key constraint`. The only delete test seeds no children.
- Each `ExecuteDeleteAsync` commits on its own, and the audit row is written later by `SaveChangesAsync`. The comment "commits in the same transaction" is incorrect.

**Fix:** First write a test that seeds child + transaction, then deletes. Then wrap the delete in a transaction with an explicit order (transactions → children → invitations → parents → household), or change the FK to `NO ACTION` / `SET NULL` in a new migration.

### C5. Invitation-token flow cannot work end to end

**Where:** [LoggingInvitationEmailDispatcher.cs](../../src/Application/PocketMoney.Application/LoggingInvitationEmailDispatcher.cs), [ParentLogin.razor](../../src/Presentation/PocketMoney.Client/Pages/ParentLogin.razor)

**What:** The dispatcher logs `…/invitations/accept?token=***`, so the raw token never leaves the server. The client has no `/invitations/accept` route; it reads `?invite=` on `/login/parent`. After C1, the token flow is the only safe path for invitees whose email is unverified.

**Fix:** Generate `{ClientBaseUrl}/login/parent?invite={token}` (or add an accept page); log the real token in Development only.

### C6. Kid Login Account ID boxes pre-fill `"\u0000"`, blocking keyboard typing

**Where:** [AccountIdInput.razor](../../src/Presentation/PocketMoney.Client/Components/AccountIdInput.razor) *(discovered during live `/browser` verification)*

**What:**
- `_chars` is `new char[5]`, initialized to five `'\0'` (NUL) characters.
- Each box binds `value="@(_chars[idx].ToString())"` with `maxlength="1"`. Because `'\0'.ToString()` is a 1-character string (`"\u0000"`), the `maxlength="1"` slot is already full on initial render, so browsers reject normal keyboard typing into all 5 Account ID boxes.
- In addition, `Value => new string(_chars).TrimEnd('\0')` preserves leading/interior `'\0'` characters when an earlier box is left blank (for example `"\0ABCD"` has `Length == 5`).

**Fix:** Render `string.Empty` when `_chars[idx] == '\0'`, strip all `'\0'` characters when computing `Value`, and `await` the JS focus call inside `FocusBox` so its `try/catch` actually observes async interop failures.

---

## 🟠 Medium

### M1. Real-time updates are only partly working
**Where:** [Program.cs](../../src/Presentation/PocketMoney.Api/Program.cs), [FirebaseAuthenticationExtensions.cs](../../src/Infrastructure/PocketMoney.Authentication/FirebaseAuthenticationExtensions.cs), [LedgerHubService.cs](../../src/Presentation/PocketMoney.Client/Services/LedgerHubService.cs), [ChildDashboard.razor](../../src/Presentation/PocketMoney.Client/Pages/ChildDashboard.razor)
1. No `OnMessageReceived` reads `access_token` from the query string for `/hubs/ledger`, so the WebSocket transport always gets 401 and the client falls back to a slower transport.
2. No `Reconnected` handler: after an automatic reconnect the `child_{id}` group membership is lost.
3. The currency-change push `(balance, { currencyKey })` updates only the balance; the symbol and decimal digits stay stale.
4. Low: open hub connections keep receiving pushes after a security-stamp rotation.

**Fix:** Add `OnMessageReceived` for `/hubs`; rejoin the group in `Reconnected`; handle the currency payload (re-fetch `/children/me`).

### M2. Committed transaction, then a 500
**Where:** [TransactionService.cs](../../src/Application/PocketMoney.Application/TransactionService.cs) `CreateAsync`
The push runs inside `try` after `CommitAsync`. If it throws (for example `ct` is cancelled), the `catch` rolls back a committed transaction, which throws `InvalidOperationException`. The money moved, but the client sees a 500 and may retry, which double-books the transaction.
**Fix:** Push after the `try/catch` with `CancellationToken.None`, best-effort and logged. Optionally add an idempotency key.

### M3. Currency change leaves a remainder that can never be debited
**Where:** [ChildService.cs](../../src/Application/PocketMoney.Application/ChildService.cs) `ChangeCurrencyAsync`, [MoneyFormat.cs](../../src/Presentation/PocketMoney.Client/Services/MoneyFormat.cs)
USD 10.50 → JPY keeps `10.50`. Debits must have 0 decimals, so `.50` can never be removed, and `F0` shows a rounded value.
**Fix:** Reject the change (409) when the balance has more decimal places than the target currency allows, or define an explicit rounding-adjustment ledger entry.

### M4. Instant permanent lock + account enumeration (decision: **fix**)
**Where:** [ChildAuthService.cs](../../src/Application/PocketMoney.Application/ChildAuthService.cs), [Constants.cs](../../src/Cross%20Layer/PocketMoney.Global/Constants.cs) `Lockout` / `IpBan`
Attempts made during an active lock still advance the ladder, so 9 rapid wrong PINs give a permanent lock. That is below the IP-ban threshold of 10, so anyone who knows a 5-character ID can lock the account until a parent intervenes. Unknown IDs return 401 and locked ones return 423, which confirms that an ID exists.
**Fix (agreed):**
- (a) While any lock is active, do **not** advance the ladder. Still audit the attempt and count it toward the IP ban.
- (b) To decide during implementation: limit the enumeration signal, for example by returning 401 for a wrong PIN on a locked account and 423 only when the PIN is correct. That still leaks PIN correctness, so the API Spec §2.1 trade-off has to be revisited.
- Update the ladder tests (`Lockout_ladder_6/9_failures_*`), which currently rely on attempts counted during a lock.

### M5. IP-ban ladder is harsh on shared networks
**Where:** [ChildAuthService.cs](../../src/Application/PocketMoney.Application/ChildAuthService.cs), [AccountIdInput.razor](../../src/Presentation/PocketMoney.Client/Components/AccountIdInput.razor)
- 10 failures in 24 hours from one IP bans every child behind that NAT (home, school, CGNAT).
- `BanCount` never decays, so a third ban lasts 30 days.
- The input accepts the excluded characters `O I S U Q`, and those typos burn the ban budget.
- The comment "IP bans apply app-wide" is wrong: only child login checks the ban.

**Fix:** Decay `BanCount`; map `O→0` and `I→1` client-side; optionally don't count format-invalid input toward the IP ban.

### M6. ChildrenHistory lock badge sticks forever
**Where:** [pm-interop.js](../../src/Presentation/PocketMoney.Client/wwwroot/pm-interop.js) `upsertChildrenHistory`, [ChildrenHistory.razor](../../src/Presentation/PocketMoney.Client/Pages/ChildrenHistory.razor)
`lockedUntil ?? prev.lockedUntil` keeps `"permanent"` even after a successful login, so the entry stays unselectable.
**Fix:** Clear the lock explicitly on a successful login; let locked entries be tapped to retry.

### M7. Dead child "History" nav link
**Where:** [MainLayout.razor](../../src/Presentation/PocketMoney.Client/Layout/MainLayout.razor). It links to `/child/history`, which no page declares.
**Fix:** Add the page or remove the link.

### M8. Reloading a parent page forces a new login
**Where:** [ParentDashboard.razor](../../src/Presentation/PocketMoney.Client/Pages/ParentDashboard.razor), [ChildDrillDown.razor](../../src/Presentation/PocketMoney.Client/Pages/ChildDrillDown.razor). The session is restored only on Landing.
**Fix:** Restore the session once at app start, or redirect to `/` instead of the login page.

### M9. Parent PIN "verify" = set-to-self
**Where:** [PocketMoneyApiClient.cs](../../src/Presentation/PocketMoney.Client/Services/PocketMoneyApiClient.cs) `VerifyParentPinAsync`, [HouseholdService.cs](../../src/Application/PocketMoney.Application/HouseholdService.cs) `SetMyPinAsync`
- Every unlock re-hashes the PIN and writes a `ParentPinChanged` audit row.
- No attempt limit, so all 10,000 PINs can be tried.
- A parent without a PIN gets a 400 and is stuck behind the overlay (mitigated by C3's sign-out button).
- There is no change-PIN UI.

**Fix:** Add `POST /household/parents/me/pin/verify` with an attempt counter and backoff; handle `HasPin=false`.

### M10. CI likely red; E2E auth helper broken
**Where:** [ci.yml](../../.github/workflows/ci.yml), [PlaywrightFixture.cs](../../tests/PocketMoney.Client.Test/E2E/PlaywrightFixture.cs)
- `dotnet test PocketMoney.slnx` includes `PocketMoney.Client.Test`, whose fixture launches a **headed** Chromium. GitHub runners have no display and no installed Playwright browsers.
- `NewAuthenticatedParentPageAsync` injects `pm_session`, but `RestoreSessionAsync` trusts only the Firebase SDK, so injected sessions are discarded.

**Fix:** Tag E2E tests (`[Trait("Category","E2E")]`) and filter them out of CI (or run them in a dedicated job with browsers, headless); sign the parent in through the UI (helper `NewSignedInParentPageAsync`, introduced with C3).

### M11. Forced token refresh on every API call
**Where:** [firebase-auth.js](../../src/Presentation/PocketMoney.Client/wwwroot/firebase-auth.js) `getIdToken`
`getIdToken(true)` makes a network round-trip on every call. **Fix:** Use `getIdToken()`.

### M12. Unauthenticated "Log out" button and nav chrome on login pages
**Where:** [MainLayout.razor](../../src/Presentation/PocketMoney.Client/Layout/MainLayout.razor), [BaseLayout.razor](../../src/Presentation/PocketMoney.Client/Layout/BaseLayout.razor) *(discovered during live `/browser` verification)*
**What:** In the working-tree `BaseLayout` / `<SectionContent>` refactor, the `State.Current != SessionKind.None` guards were dropped and `MainLayout` kept a second `<MudMainContent>` nested inside `BaseLayout`'s `<MudMainContent>`. As a result, `/login/child`, `/login/parent`, `/children-history`, and `/not-found` display an active **Log out** button in the top bar, empty navigation rail/bottom-nav containers, `has-shell` spacing, and doubled top app-bar offset while logged out.
**Fix:** Render the `Authenticated`, `NavigationRail`, and `Footer` section contents (and the `has-shell` class) only when `State.Current != SessionKind.None`, and remove the duplicate `<MudMainContent>` wrapper in `MainLayout`.

---

## 🟡 Low

| ID | Where | Issue | Fix |
|----|-------|-------|-----|
| L1 | [TimelineCursor.cs](../../src/Application/PocketMoney.Application/TimelineCursor.cs) | A crafted cursor with a non-UTC offset makes Npgsql throw: 500 instead of 400. | `ToUniversalTime()` after parsing. |
| L2 | ChildService, HouseholdService, ChildAuthService | Check-then-insert races: child cap; non-serializable auto-join parent cap; concurrent `IpBan` insert → unique violation (500, failed-attempt audit lost); lost updates on `UnsuccessfulLoginAttempts`; account-ID collision at save → 500. | Serializable / advisory locks, retry on unique violation, concurrency token on `Child`. |
| L3 | [InvitationService.cs](../../src/Application/PocketMoney.Application/InvitationService.cs) `AcceptAsync` | A serialization failure at `CommitAsync` is a `PostgresException(40001)`, not a `DbUpdateException`: 500. Every `DbUpdateException` is reported as `parent_cap_reached`. | Catch 40001; map errors precisely. |
| L4 | [Program.cs](../../src/Presentation/PocketMoney.Api/Program.cs), [appsettings.json](../../src/Presentation/PocketMoney.Api/appsettings.json), [client Dockerfile](../../src/Presentation/PocketMoney.Client/Dockerfile) | Prod defaults that fail silently: CORS falls back to localhost; `ClientBaseUrl` is localhost; `PM_API_BASE` `:5199` vs `DefaultBase` `:5156`; `.WithHeaders(...)` after `.AllowAnyHeader()` does nothing. | Fail fast in Production; align the defaults. |
| L5 | [M001 migration](../../src/Infrastructure/PocketMoney.Persistence/Migrations/20260817001529_M001_InitialSchema.cs) | `transactions.creator_id → parents` is `CASCADE`: removing a parent deletes ledger rows. | `RESTRICT` (or nullable + `SET NULL`). |
| L6 | [ChildJwtTokenIssuer.cs](../../src/Application/PocketMoney.Application/ChildJwtTokenIssuer.cs), [AuditLog.cs](../../src/Domain/PocketMoney.Domain/Entities/AuditLog.cs) | `DateTimeOffset.UtcNow` instead of the injected `TimeProvider`. | Inject `TimeProvider`. |
| L7 | [AppState.cs](../../src/Presentation/PocketMoney.Client/Services/AppState.cs) | The Firebase ID token is persisted in `pm_session` but never read back (XSS exposure). | Store only the role. |
| L8 | [HouseholdService.cs](../../src/Application/PocketMoney.Application/HouseholdService.cs) `BuildResponseAsync` | `parents[0]` can throw during a concurrent delete; `CurrencyType.Parse(...)!` crashes if a key is ever retired. | Add guards. |
| L9 | Client | Child dashboard crashes on non-401 errors; `TimelineList` scroll watcher attaches only if the first page had rows and relies on window scroll; `ReloadAsync` during a fetch empties the list; `Base31Generator` modulo bias. | Small targeted fixes. |
| L10 | [InputValidation.cs](../../src/Application/PocketMoney.Application/InputValidation.cs) `SanitizeReason` | The emoji ranges strip ordinary symbols (✓ ⬅ ⌘); bidi overrides (U+202E) and C1 controls pass through. | Narrow the ranges; strip bidi/format controls. |

---

## Recommended fix order

1. **C1, C2, C3**: security and parental-control holes with small fixes.
2. **C4**: test first, then fix.
3. **C5 + M9**: complete the invitation and parent-PIN flows.
4. **M4, M1, M2, M10**: lockout abuse, real-time reliability, green CI.
5. The remaining M items, then the L items as hygiene.
