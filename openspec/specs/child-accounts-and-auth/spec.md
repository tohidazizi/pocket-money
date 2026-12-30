# Child Accounts and Authentication Specification

## Purpose

Defines child profile management, Base-31 Account ID generation, 365-day revocable child JWT authentication, progressive account lockouts, child-login IP bans, manual lock/unlock, PIN resets, and per-child currency management.

## Requirements

### Requirement: Child Profile Creation and Base-31 Account IDs
The system SHALL allow parents to create up to 9 child profiles per household via `POST /api/v1/household/children`, generating a unique unbiased 5-character Base-31 Account ID (alphabet `0123456789ABCDEFGHJKLMNPRTVWXYZ`, excluding `O`, `I`, `S`, `U`, `Q`), an initial random 4-digit PIN returned once, and inheriting the household's `DefaultCurrencyKey`.

#### Scenario: Successful child creation
- **WHEN** a parent creates a child profile with a valid display name (1–100 allowed characters) in a household with fewer than 9 children
- **THEN** the system persists the child with `CurrentBalance = 0`, returns `201 Created` including the one-time `initialPin` and generated uppercase `accountId`, and logs `ChildCreated`

#### Scenario: Household child limit enforced
- **WHEN** a parent attempts to create a 10th child in a household
- **THEN** the system returns `409 Conflict` with code `children_max_reached`

### Requirement: Child Authentication and Persistent Revocable Sessions
The system SHALL authenticate children via `POST /api/v1/auth/child/login` using their 5-character Account ID (case-normalized to uppercase) and 4-digit PIN, issuing a 365-day JWT embedding `child_id` and `security_stamp`, and SHALL reject any request or SignalR join whose `security_stamp` no longer matches the database.

#### Scenario: Valid child login resets failure counter
- **WHEN** an unlocked child logs in with a valid Account ID and matching 4-digit PIN
- **THEN** the system records a successful `LoginAttempt`, resets `UnsuccessfulLoginAttempts` to `0`, and returns a 365-day JWT and child summary

#### Scenario: Stale security stamp revokes active session
- **WHEN** a child presents a previously issued 365-day JWT after their PIN was reset or their account was manually locked or unlocked
- **THEN** the API rejects the request with `401 Unauthorized` and code `security_stamp_mismatch`

#### Scenario: Child profile read endpoint is strictly self-scoped
- **WHEN** an authenticated child calls `GET /api/v1/household/children/me`
- **THEN** the system returns only that child's `displayName`, `currentBalance`, and resolved `currency`

### Requirement: Progressive Child Account Lockout Ladder
The system SHALL record every child login attempt in `login_attempts` and enforce a progressive lockout ladder (3 failures → 5 minutes, 6 failures → 15 minutes, 9 failures → permanent lock), without shortening existing locks or escalating while a lock is active.

#### Scenario: Timed lockouts escalate only after expiry
- **WHEN** 3 consecutive wrong PINs are submitted against an unlocked child account
- **THEN** the system locks the account for 5 minutes (`423 account_locked` with `lockedUntil`), and subsequent attempts made while that 5-minute lock is still active return `423` without incrementing `UnsuccessfulLoginAttempts` or escalating to 15 minutes or permanent lock

#### Scenario: Manual permanent lock is never downgraded by failed attempts
- **WHEN** failed login attempts are submitted against a manually locked child account
- **THEN** the permanent lock (`DateTimeOffset.MaxValue`) remains intact and `UnsuccessfulLoginAttempts` saturates at `byte.MaxValue` without wrapping

#### Scenario: Unknown account ID timing matches invalid PIN
- **WHEN** a login attempt targets a valid-format Account ID that does not exist
- **THEN** the system executes a dummy PIN hash verification before returning `401 invalid_credentials` so response latency does not enumerate valid Account IDs

### Requirement: Child-Login Global IP Ban Ladder
The system SHALL ban an IP address from child login after 10 failed login attempts within 24 hours across any child accounts (1st ban → 24 hours, 2nd → 7 days, 3rd+ → 30 days), while exempting static assets, parent Firebase endpoints, and format-invalid inputs from burning the IP ban budget, and decaying `BanCount` after 30 quiet days.

#### Scenario: Ten valid-format failures trigger an IP ban
- **WHEN** an IP accumulates 10 failed valid-format child login attempts within 24 hours
- **THEN** the system records or escalates an `IpBan` row and returns `403 Forbidden` with code `ip_banned`

#### Scenario: Format-invalid inputs are audited without triggering an IP ban
- **WHEN** a client submits malformed Account ID or PIN payloads to `POST /api/v1/auth/child/login`
- **THEN** the system records the `LoginAttempt` for audit and returns `400 validation_error` without counting the request toward the 10-failure IP-ban threshold

#### Scenario: IP ban count decays after quiet period
- **WHEN** an IP's previous ban expired more than 30 days ago (`Constants.IpBan.BanDecayDays`) with no active ban
- **THEN** a subsequent ban starts again at tier 1 (24 hours) instead of escalating permanently

### Requirement: Manual Child Lock, Unlock, and PIN Reset
The system SHALL allow parents to lock or unlock any child account via `PUT /api/v1/household/children/{id}/lock` and reset an unlocked child's PIN via `PUT /api/v1/household/children/{id}/pin`, rotating `SecurityStamp` on every change.

#### Scenario: Parent locks and unlocks a child account
- **WHEN** a parent calls `PUT /api/v1/household/children/{id}/lock` with `locked: true` or `locked: false`
- **THEN** locking sets `LockedUntil = DateTimeOffset.MaxValue` and logs `ChildAccountLocked`, unlocking clears `LockedUntil` and resets `UnsuccessfulLoginAttempts = 0` without changing the PIN and logs `ChildAccountUnlocked`, and both rotate `SecurityStamp`

#### Scenario: PIN reset blocked while child account is locked
- **WHEN** a parent calls `PUT /api/v1/household/children/{id}/pin` for a locked child
- **THEN** the system returns `423 Locked` with code `account_locked` until the parent explicitly unlocks the account first

### Requirement: Per-Child Currency Changes with Precision Protection
The system SHALL allow parents to change a child's currency via `PUT /api/v1/household/children/{id}/currency`, carrying the numeric balance over without conversion while preserving historical ledger denominations and rejecting changes that would orphan fractional balance digits.

#### Scenario: Valid currency change carries balance numerically and notifies clients
- **WHEN** a parent changes a child's currency to a `CurrencyType` whose `DecimalDigits` can represent `CurrentBalance` exactly
- **THEN** the system updates `Child.CurrencyKey`, logs `ChildCurrencyChanged`, leaves past transaction rows unchanged, and broadcasts `OnBalanceUpdated` via SignalR

#### Scenario: Currency change with fractional precision loss is rejected
- **WHEN** a child has a balance with more fractional digits than the target currency supports (e.g., `10.50 USD` → `Point` or `IRR` with 0 decimal digits)
- **THEN** the system rejects the request with `409 Conflict` and code `currency_precision_conflict` instead of rounding or stranding an un-debitable remainder
