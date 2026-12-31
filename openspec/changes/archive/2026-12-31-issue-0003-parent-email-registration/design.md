# Design

## Context

See `proposal.md` for motivation and scope. `PocketMoney.Client` authenticates parents via Firebase Auth compat SDK (`wwwroot/firebase-auth.js`) bridged through `FirebaseAuthService.cs` and `ParentLogin.razor`. Non-Production E2E tests optionally bypass Firebase via `pm-config.json` (`testAuth: { enabled: true, secret }`) calling `POST /api/v1/test/auth/parent-login`. On first authenticated visit to `/parent`, `GET /api/v1/household` auto-registers the parent and creates a household (or blocks with `403 email_not_verified` if an unverified account matches a pending invitation).

## Goals / Non-Goals

**Goals:**
- Provide explicit email/password account registration on `/login/parent` with minimal diff and zero regressions to existing Sign In and E2E selectors.
- Prevent password typos on sign-up via a **Confirm password** field.
- Trigger Firebase email verification (`sendEmailVerification`) immediately on registration so invited co-parents receive their verification link without an extra UI step.
- Keep `testAuth` mode working cleanly for automated Playwright E2E testing.

**Non-Goals:**
- Password reset / "Forgot password" flow (can be added in a separate issue).
- Dedicated `/register/parent` route (unnecessary duplication; inline mode switch on `/login/parent` keeps routing and `?invite=` handling minimal).
- Backend API, JWT validation, or PostgreSQL schema changes.

## Decisions

1. **Inline mode switch on `/login/parent` (Proposal A) over a second button on one view (Proposal B) or a separate route**
   - *Rationale:* A single primary submit button per mode prevents returning parents from accidentally clicking Create Account, provides a clean place for **Confirm password** and the verification-email note, and keeps all existing `/login/parent` links and `?invite=TOKEN` URLs working with zero router changes.
   - *Alternatives considered:* Adding a **Create account** button directly under **Sign in** (Proposal B) lacked password confirmation and risked misclicks; auto-registering on failed sign-in conflicted with Firebase Email Enumeration Protection (`auth/invalid-credential`) and risked creating empty households on email typos.

2. **Best-effort `sendEmailVerification()` on registration**
   - *Rationale:* Calling `cred.user.sendEmailVerification().catch(() => {})` right after `createUserWithEmailAndPassword` ensures newly registered invited parents immediately get a verification email while never blocking solo parents from completing onboarding if email dispatch is throttled.

3. **Test-auth compatibility in `firebase-auth.js`**
   - *Rationale:* When `testAuthConfig` is enabled in non-Production E2E environments, `createAccountWithEmail` delegates to `signInWithEmail` (`/api/v1/test/auth/parent-login`), allowing E2E tests to exercise the full **Create account** UI flow without hitting live Firebase servers.

## Risks / Trade-offs

- **Firebase Email/Password provider must be enabled in the Firebase Console (`pocket-money-aa8ae`)** → If disabled, Firebase returns `auth/operation-not-allowed`, which falls back to the generic sign-in error; verify the provider is enabled in Firebase Console before release.
- **Unverified invited parents still hit `403 email_not_verified` on `GET /api/v1/household` until they click the verification link** → The Create Account view displays a concise note explaining that a verification email will be sent, matching the existing backend message.
