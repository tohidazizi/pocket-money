# Client UI and Navigation Specification

## Purpose

Defines the Blazor WebAssembly (`PocketMoney.Client`) visual design system, responsive layout, session restoration, parent idle-lock guard, child login UX, and ProblemDetails error surfaces.

## Requirements

### Requirement: Ledger Paper Material Design 3 Theme and Layout
The client SHALL implement the MudBlazor v9 "Ledger Paper" MD3 theme (`#14603F` primary, `#B26A1B` secondary child accent, `#F4F1E7` background, Nunito typeface, 48 px minimum touch targets, single `768 px` responsive breakpoint) with `<MudPopoverProvider />` mounted at root and authenticated navigation chrome hidden on unauthenticated pages.

#### Scenario: MudBlazor menus and selects render popovers properly
- **WHEN** an authenticated parent opens the household gear menu or currency selector
- **THEN** the popover renders via the root `<MudPopoverProvider />` without clipping or failure

#### Scenario: Login and landing pages hide authenticated shell chrome
- **WHEN** an unauthenticated visitor opens `/`, `/login/parent`, `/login/child`, or `/children-history`
- **THEN** the layout hides the logout button, navigation rail, and bottom bar and renders without duplicate `<MudMainContent>` wrappers

### Requirement: Reload-Safe Session Restoration and Token Hygiene
The client SHALL restore parent or child sessions across full browser reloads via idempotent `AppState.EnsureRestoredAsync()`, SHALL use cached Firebase tokens (`user.getIdToken()`), and SHALL NOT persist raw Firebase ID tokens in `localStorage`.

#### Scenario: Browser reload preserves authenticated route
- **WHEN** an authenticated parent reloads `/parent` or `/parent/children/{id}`, or an authenticated child reloads `/child`
- **THEN** the page awaits `State.EnsureRestoredAsync()` and stays on the route instead of redirecting to login

#### Scenario: Parent session storage omits raw Firebase JWT
- **WHEN** a parent signs in
- **THEN** `pm_session` in `localStorage` stores only the session role marker (`{ role: "parent" }`) without writing the raw Firebase ID token

### Requirement: Parent Idle-Lock Guard and PIN Controls
The client SHALL enforce a 5-minute inactivity timeout (overridable via `parentIdleTimeoutSeconds` in `pm-config.json`), persist `pm_parent_locked` across reloads and navigation to `/`, unlock via `POST /api/v1/household/parents/me/pin/verify`, provide a Sign out escape hatch, and expose Change/Set Parent PIN from the Parent Dashboard gear menu.

#### Scenario: Inactivity engages persistent lock overlay
- **WHEN** an authenticated parent is idle for the configured timeout
- **THEN** `AppState.LockParentAsync()` sets `pm_parent_locked`, displays `ParentIdleUnlock`, and navigating to `/` or reloading does not bypass the lock

#### Scenario: Parent without a PIN or who forgot it can sign out
- **WHEN** the `ParentIdleUnlock` overlay is shown
- **THEN** the user can click "Sign out" to clear the parent session and `pm_parent_locked` and return to `/`

### Requirement: Child Login, Base-31 Input, ChildrenHistory, and Single-Screen Dashboard
The client SHALL provide a 5-box Base-31 `AccountIdInput` that normalizes `O→0` and `I→1` and ignores `S`, `U`, `Q` without pre-filling `'\0'`, maintain a `ChildrenHistory` local chooser that clears cached lock badges on successful login and allows retrying locked entries, and present a single `/child` home screen with live balance/currency updates and no switch-to-parent affordance.

#### Scenario: Typing lookalike characters in AccountIdInput normalizes cleanly
- **WHEN** a child types `o`, `i`, or excluded letters (`s`, `u`, `q`) into `#aid-0..4`
- **THEN** `o` normalizes to `0`, `i` normalizes to `1`, excluded letters are ignored, and empty boxes never contain `'\0'`

#### Scenario: Parent-unlocked child retries from ChildrenHistory and clears cached badge
- **WHEN** a child previously cached as locked on `/children-history` is unlocked by a parent and taps their entry to log in with their PIN
- **THEN** the login succeeds and `upsertChildrenHistory` clears the cached `lockedUntil` badge

#### Scenario: Child navigation has no dead routes or parent switch
- **WHEN** an authenticated child views `/child`
- **THEN** the navigation exposes only the child home route (`/child`) and exposes no `/child/history` link and no switch-to-parent affordance

### Requirement: Invitation Route and Currency Precision Guard
The client SHALL support both `/login/parent?invite=<token>` and `/invitations/accept?token=<token>` for parent invitations, and SHALL warn and disable confirmation in `ChangeCurrencyDialog` when a child's current balance has more decimal digits than the selected currency.

#### Scenario: Visiting /invitations/accept forwards invitation token
- **WHEN** an invited parent opens `/invitations/accept?token=<token>`
- **THEN** `AcceptInvitation.razor` stores the token and routes to `/login/parent?invite=<token>` (or `/parent` if already signed in)

#### Scenario: ChangeCurrencyDialog prevents incompatible decimal precision change
- **WHEN** a parent selects a currency with fewer decimal digits than the child's current fractional balance
- **THEN** the dialog displays a warning and disables the confirm button until the fractional remainder is settled
