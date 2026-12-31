# Spec Delta

## ADDED Requirements

### Requirement: Parent Email and Password Account Registration
The client SHALL provide an explicit **Create account** mode on `/login/parent` alongside the default **Sign in** mode, requiring password confirmation and a minimum 6-character password before creating a Firebase email/password account, sending a verification email, and preserving any pending invitation token across mode switches.

#### Scenario: Switching between Sign in and Create account modes preserves invitation context
- **WHEN** an unauthenticated user opens `/login/parent?invite=<token>` and toggles to **Create account** mode (and optionally back to **Sign in** mode)
- **THEN** the heading, primary action button, and **Confirm password** field update to match the selected mode, transient errors and confirm-password input clear, and the invitation indicator and pending token remain preserved

#### Scenario: Registration rejects short or mismatched passwords before calling authentication
- **WHEN** a user in **Create account** mode submits a password shorter than 6 characters or a **Confirm password** value that does not match **Password**
- **THEN** the client displays a clear inline validation error and does not invoke account creation

#### Scenario: Successful email/password registration authenticates and enters parent dashboard
- **WHEN** a user in **Create account** mode submits a valid email and matching password of at least 6 characters
- **THEN** the client creates the Firebase email/password user, triggers a best-effort verification email, establishes the parent session, and navigates to `/parent`

#### Scenario: Existing email or weak password error from Firebase maps to a user-friendly message
- **WHEN** Firebase rejects registration with `auth/email-already-in-use` or `auth/weak-password`
- **THEN** the client displays a clear error guiding the user to sign in instead or choose a password of at least 6 characters
