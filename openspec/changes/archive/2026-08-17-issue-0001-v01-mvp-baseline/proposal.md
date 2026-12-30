# Proposal: Pocket-Money V1.0 MVP Baseline

## Why

Establish the foundational V1.0 MVP of Pocket-Money — a multi-tenant virtual family allowance and append-only ledger web application built on .NET 11, Blazor WebAssembly, ASP.NET Core Minimal APIs, SignalR, and PostgreSQL 16.

## What Changes

- Implemented clean-architecture solution (`PocketMoney.slnx`) across `Global`, `Domain`, `Application`, `Persistence`, `Authentication`, `Api`, `Client`, and `Shared`.
- Built multi-tenant `Household` isolation, Firebase parent authentication, auto-registration, onboarding, second-parent invitations, and owner-only deletion.
- Built child account management (max 9 children, Base-31 5-char Account IDs, initial 4-digit PIN, 365-day revocable JWTs with `SecurityStamp`, progressive lockout & IP-ban ladders, manual lock/unlock, and per-child closed `CurrencyType` registry).
- Built atomic `CREDIT`/`DEBIT` transactions (`FOR UPDATE` row lock, negative-balance rejection, currency snapshots, append-only ledger, keyset-paginated timeline, SignalR `/hubs/ledger` pushes, and append-only `audit_logs`).
- Built the Blazor WASM + MudBlazor v9 "Ledger Paper" MD3 UI, Railway Docker deployment (`api`, `postgres`, `client` nginx), and GitHub Actions CI.

## Source Documentation

Distilled from [docs/v01/](../../../../docs/v01/) baseline specifications (SRS, SAD, SDS, API Spec, UI Spec, CI/CD Pipeline Configuration).
