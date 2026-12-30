# Proposal: v01.1.0 Code Review & Hardening (`issue-0100`)

## Why

A full codebase audit after upgrading to .NET 11 identified Critical (C1–C7), Medium (M1–M12), and Low (L1–L11) security, correctness, reliability, real-time, and UX issues across the API, Application, Persistence, Authentication, Aspire orchestration, and Blazor WASM client.

## What Changes

- **Security & Auth (C1, C2, M4, M5, M9, L7):** Enforced `email_verified = true` and exact case-insensitive email match on invitation auto-join (`403 email_not_verified`); prevented active locks from shortening or escalating and saturated attempt counters; added timing equalization on unknown child Account IDs; added 30-day `BanCount` decay and excluded malformed inputs from IP-ban budget; added dedicated `POST /api/v1/household/parents/me/pin/verify` with 5-attempt cooldown and Change/Set PIN menu; stopped persisting raw Firebase JWTs in `localStorage`.
- **Data Integrity & Ledger (C4, M2, M3, L1–L3, L5, L6, L8–L10):** Made `DELETE /household` atomic in FK-safe order; moved SignalR push outside DB transaction `try/catch`; rejected currency changes causing fractional precision loss (`409 currency_precision_conflict`); added `M002_RestrictTransactionCreatorDelete` migration (`transactions.creator_id` → `RESTRICT`); normalized timeline cursors to UTC; hardened cap concurrency, `PostgresException` mapping, `TimeProvider` injection, unbiased `Base31Generator`, and `SanitizeReason` bidi/C1 filtering.
- **Real-Time, Invitations & Client UX (C3, C5–C7, M1, M6–M8, M11, M12, L4, L11):** Enabled SignalR WebSocket `?access_token=` extraction across all bearer schemes, reconnect group rejoin, `SecurityStamp` validation in `LedgerHub`, and live currency updates; added `/invitations/accept` route and dev-only token logging; fixed `ChildrenHistory` lock badge clearing and retry; removed dead `/child/history` nav link; switched to cached `user.getIdToken()`; wired Aspire `ClientBaseUrl` and OTLP header URL-decoding.
