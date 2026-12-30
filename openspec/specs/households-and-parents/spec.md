# Households and Parents Specification

## Purpose

Defines multi-tenant household lifecycle, Firebase-based parent onboarding, second-parent invitations, owner-only atomic deletion, and the parent inactivity lock PIN for Pocket-Money.

## Requirements

### Requirement: Multi-Tenant Household Boundary and Auto-Registration
The system SHALL isolate all tenant data (`parents`, `children`, `transactions`, `household_invitations`, `audit_logs`) by `household_id` using token claims and EF Core global query filters, and SHALL auto-register a parent on their first call to `GET /api/v1/household`.

#### Scenario: First-time parent without a pending invitation
- **WHEN** an authenticated Firebase user with no existing parent record and no matching pending invitation calls `GET /api/v1/household`
- **THEN** the system creates a new `Household` (defaulting to `Point` currency) and a `Parent` record linked to it as the household owner (`isOwner: true`, `hasPin: false`)

#### Scenario: Verified invited parent auto-joins household
- **WHEN** a new Firebase user with `email_verified = true` calls `GET /api/v1/household` and their email matches a pending, unexpired invitation using exact case-insensitive comparison
- **THEN** the system links the parent to the inviting household without creating a solo household

#### Scenario: Unverified caller matching a pending invitation is blocked
- **WHEN** a new Firebase user with `email_verified = false` calls `GET /api/v1/household` and their email matches a pending invitation
- **THEN** the system returns `403 Forbidden` with code `email_not_verified` and creates neither a solo household nor a parent record

#### Scenario: Email wildcard characters do not match arbitrary invitations
- **WHEN** a caller's email contains SQL LIKE wildcards such as `%` or `_`
- **THEN** the system compares emails literally (case-insensitively) and does not match unrelated pending invitations

### Requirement: Household Settings and Default Currency
The system SHALL allow any parent in the household to update the household display name (up to 60 allowed characters) and default currency from the closed `CurrencyType` registry via `PUT /api/v1/household/settings`, and SHALL record a `HouseholdSettingsUpdated` audit event.

#### Scenario: Updating household settings affects future children only
- **WHEN** a parent updates `defaultCurrencyKey` to a valid `CurrencyType` key (e.g., `USD`)
- **THEN** newly created child profiles inherit `USD` while existing children retain their current currency

#### Scenario: Unknown currency key rejected
- **WHEN** a parent submits a `defaultCurrencyKey` not present in `CurrencyType`
- **THEN** the system returns `400 Bad Request` with code `validation_error`

### Requirement: Owner-Only Atomic Household Deletion
The system SHALL allow only the household owner (earliest `Parent.CreatedAt`) to physically delete the household via `DELETE /api/v1/household` inside a single database transaction, while preserving `audit_logs` and global `login_attempts`.

#### Scenario: Owner deletes household with full subtree
- **WHEN** the household owner calls `DELETE /api/v1/household` on a household containing a second parent, children, transactions, and invitations
- **THEN** the system writes a `HouseholdDeleted` audit log and deletes `Transactions`, `Children`, `HouseholdInvitations`, `Parents`, and `Households` atomically in FK-safe order within one transaction and returns `204 No Content`

#### Scenario: Non-owner deletion is forbidden
- **WHEN** the second parent calls `DELETE /api/v1/household`
- **THEN** the system returns `403 Forbidden` with code `owner_only` and leaves all household data intact

### Requirement: Second-Parent Invitation Lifecycle
The system SHALL enforce a maximum of 2 parents per household, a one-parent-to-one-household rule, and single pending invitation semantics across `POST /api/v1/household/invitations`, `POST /api/v1/household/invitations/accept`, and `DELETE /api/v1/household/invitations/{id}`.

#### Scenario: Inviting a second parent generates a 7-day token
- **WHEN** a parent invites a valid email and the household has fewer than 2 parents and no pending invitation
- **THEN** the system stores a hashed 256-bit invitation token expiring in 7 days, dispatches `{ClientBaseUrl}/login/parent?invite={token}` (logging the raw token only in `Development`), and records `ParentInvited`

#### Scenario: Duplicate invitation or full household is rejected
- **WHEN** a parent attempts to create an invitation while the household already has 2 parents or a pending unexpired invitation
- **THEN** the system returns `409 Conflict` with `parent_cap_reached` or `invitation_pending`

#### Scenario: Accepting a valid invitation links the second parent transactionally
- **WHEN** an authenticated Firebase user not already belonging to any household submits a valid, unexpired token to `POST /api/v1/household/invitations/accept`
- **THEN** the system re-checks the 2-parent cap inside the transaction, links the parent to the household, records `ParentJoined`, and returns `200 OK`

#### Scenario: Only the invitation sender may cancel a pending invitation
- **WHEN** a parent calls `DELETE /api/v1/household/invitations/{id}`
- **THEN** the system deletes the pending invitation and records `ParentInvitationCancelled` if the caller sent it, or returns `403 Forbidden` (`invitation_sender_only`) otherwise

### Requirement: Parent Lock PIN Management and Verification
The system SHALL provide `PUT /api/v1/household/parents/me/pin` to set or change a parent's 4-digit Lock PIN and a dedicated read-only `POST /api/v1/household/parents/me/pin/verify` endpoint with brute-force throttling to unlock idle-locked sessions.

#### Scenario: First-time PIN setup omits currentPin
- **WHEN** a parent with `hasPin = false` calls `PUT /api/v1/household/parents/me/pin` with a 4-digit `newPin` and no `currentPin`
- **THEN** the system hashes and stores the PIN, logs `ParentPinChanged`, and returns `200 OK`

#### Scenario: Idle unlock verifies PIN without mutating state or polluting audit logs
- **WHEN** a parent calls `POST /api/v1/household/parents/me/pin/verify` with their current 4-digit PIN
- **THEN** the system verifies the hash without re-hashing or writing `ParentPinChanged`, resets failed verification attempts, and returns `200 OK`

#### Scenario: Brute-force verification attempts trigger a timed cooldown
- **WHEN** a parent submits 5 consecutive incorrect PINs to `POST /api/v1/household/parents/me/pin/verify`
- **THEN** the system locks further PIN verification for 5 minutes and returns `423 Locked` with code `parent_pin_locked` and `lockedUntil`

#### Scenario: Verifying when no PIN is configured
- **WHEN** a parent with `hasPin = false` calls `POST /api/v1/household/parents/me/pin/verify`
- **THEN** the system returns `409 Conflict` with code `parent_pin_not_set`
