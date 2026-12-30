# Ledger, Timeline, and Real-Time Updates Specification

## Purpose

Defines Pocket-Money's append-only financial ledger, pessimistic concurrency control, input sanitization, keyset-paginated timeline, real-time SignalR push delivery, and append-only audit logging.

## Requirements

### Requirement: Atomic Append-Only Transactions
The system SHALL execute `POST /api/v1/household/transactions` inside a database transaction using a PostgreSQL `FOR UPDATE` row lock on the target child, rejecting negative balances (`422`) and currency precision violations (`400`), snapshotting `CurrencyKey` and `RemainingAfter` per row, and providing no edit or delete endpoints for past transactions.

#### Scenario: Atomic credit or debit updates balance and snapshots currency
- **WHEN** a parent submits a valid `CREDIT` or `DEBIT` with positive `amount` (fractional scale ≤ child's `DecimalDigits`) and non-empty `reason`
- **THEN** the system locks the child row (`FOR UPDATE`), computes `newBalance`, inserts the immutable `Transaction` row with `CurrencyKey` and `RemainingAfter`, updates `Child.CurrentBalance`, and commits atomically

#### Scenario: Debit below zero rolls back
- **WHEN** a parent submits a `DEBIT` whose `amount` exceeds `Child.CurrentBalance`
- **THEN** the system rolls back the transaction and returns `422 Unprocessable Entity` with code `negative_balance_not_acceptable`

#### Scenario: Excess decimal precision is rejected without rounding
- **WHEN** a parent submits a transaction `amount` with more decimal places than the child's currency `DecimalDigits`
- **THEN** the system returns `400 Bad Request` with code `validation_error` without rounding

#### Scenario: Ledger creator foreign key protects append-only history
- **WHEN** a parent record is referenced by existing `transactions` rows
- **THEN** the database enforces `ON DELETE RESTRICT` (`M002_RestrictTransactionCreatorDelete`) so individual parent removal cannot silently cascade-delete ledger entries

### Requirement: Transaction Reason Sanitization
The system SHALL trim transaction reasons, enforce 1–255 characters, strip control characters (C0, C1, DEL) and Unicode bidirectional override/isolate controls, preserve ordinary safe symbols, and strip emoji outside `Constants.Transaction.ReasonEmojiWhitelist`.

#### Scenario: Unsafe controls and non-whitelisted emoji are stripped
- **WHEN** a parent submits a transaction reason containing bidi override characters or non-whitelisted emoji alongside whitelisted emoji and ordinary symbols
- **THEN** the API strips the control characters and non-whitelisted emoji while keeping valid text, ordinary symbols, and whitelisted emoji

### Requirement: Keyset-Paginated Transaction Timeline
The system SHALL serve `GET /api/v1/household/transactions` ordered by `(created_at DESC, id DESC)` using opaque URL-safe keyset cursors normalized to UTC, applying filters (`childId`, `type`, `from`, `to`, `minAmount`, `maxAmount`, `q`) before pagination, and restricting child callers strictly to their own rows.

#### Scenario: Keyset pagination returns deterministic pages and end-of-history signal
- **WHEN** a parent or child requests pages with `cursor` and `pageSize` (default 25, clamped to 100)
- **THEN** the system returns items in `(created_at DESC, id DESC)` order using the composite index and sets `nextCursor: null` on the final page

#### Scenario: Non-UTC cursor timestamp offset is normalized safely
- **WHEN** a caller supplies a cursor encoding a timestamp with a non-UTC offset
- **THEN** the server normalizes the decoded timestamp via `.ToUniversalTime()` instead of failing with a 500 error

#### Scenario: Child caller cannot read another child's transactions
- **WHEN** an authenticated child passes another child's `childId` query parameter
- **THEN** the system ignores the parameter and returns only the calling child's own transactions

### Requirement: Real-Time SignalR Ledger Updates
The system SHALL expose `/hubs/ledger` accepting both Parent (`Firebase`/`TestFirebase`) and Child JWTs via `Authorization` header or WebSocket `?access_token=` query string, verify household/child ownership and child `SecurityStamp` on `JoinChildGroup`, push `OnBalanceUpdated` best-effort after DB commit, and rejoin groups automatically on client reconnect.

#### Scenario: Post-commit SignalR failure does not fail a committed transaction
- **WHEN** a transaction commits in PostgreSQL and the subsequent SignalR `OnBalanceUpdated` broadcast throws an error
- **THEN** the API logs a warning and still returns the successful HTTP response without attempting to roll back the committed transaction

#### Scenario: WebSocket handshake authenticates with access_token query parameter
- **WHEN** a Blazor client connects to `/hubs/ledger?access_token=<jwt>` using a Parent or Child bearer token
- **THEN** `JwtBearerEvents.OnMessageReceived` extracts the token so authentication and group join succeed

#### Scenario: Client reconnects and re-subscribes to child group
- **WHEN** a connected client experiences a transient network drop and SignalR reconnects
- **THEN** `LedgerHubService` automatically re-invokes `JoinChildGroup` for active child subscriptions

### Requirement: Append-Only Audit Logging
The system SHALL record administrative and security events (`ChildCreated`, `ChildPinReset`, `ChildAccountLocked`, `ChildAccountUnlocked`, `ChildCurrencyChanged`, `ParentPinChanged`, `HouseholdSettingsUpdated`, `HouseholdDeleted`, `ParentInvited`, `ParentJoined`, `ParentInvitationCancelled`) to the append-only `audit_logs` table with UTC timestamps from the injected `TimeProvider`.

#### Scenario: Administrative mutations write append-only audit rows
- **WHEN** a parent performs an audited household or child mutation
- **THEN** `AuditService` records an immutable `AuditLog` entry with `HouseholdId`, `ActorId`, `ActorType`, `EventType`, `DetailsJson`, `IpAddress`, and `TimeProvider.GetUtcNow()`
