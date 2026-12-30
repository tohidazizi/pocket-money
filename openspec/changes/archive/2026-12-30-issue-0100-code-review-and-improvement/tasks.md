# Tasks: Issue 0100 — v01.1.0 Code Review & Hardening

- [x] Fix Critical findings C1–C7 (invitation email verification, manual lock preservation, parent idle-lock, atomic household delete, invitation end-to-end flow, AccountIdInput NUL bug, MudPopoverProvider)
- [x] Fix Medium findings M1–M12 (SignalR auth/reconnect/currency push, post-commit push isolation, currency precision conflict guard, lockout & IP-ban hardening, ChildrenHistory badge clearing, dead child link removal, reload restoration, dedicated parent PIN verify endpoint, CI/E2E harness, cached Firebase token, unauthenticated chrome)
- [x] Fix Low findings L1–L11 (UTC cursor normalization, concurrency & PostgresException mapping, dev/prod config alignment, M002 RESTRICT migration, TimeProvider injection, pm_session token minimization, defensive guards, SanitizeReason C1/bidi hardening, Aspire/OTLP hygiene)
- [x] Verify full build and all unit, API integration, bUnit, and Playwright E2E tests pass
