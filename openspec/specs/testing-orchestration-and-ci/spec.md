# Testing, Orchestration, and CI/CD Specification

## Purpose

Defines the strictly non-Production Test Auth architecture, tiered automated test suites (unit, PostgreSQL integration, bUnit, Playwright E2E), `.NET Aspire 17` local orchestration and observability, GitHub Actions CI, and Railway production deployment contracts.

## Requirements

### Requirement: Server-Gated Non-Production Test Authentication
The system SHALL support a `TestAuth` authentication flow strictly inside the environment allowlist (`Development`, `Test`, `Testing`, `Staging`), MUST fail fast on startup if `TestAuth:Enabled=true` in `Production`, MUST register zero test schemes or `/api/v1/test/*` routes when inactive, and MUST guard all `/api/v1/test/*` endpoints with a constant-time-checked `X-Test-Auth-Secret` header.

#### Scenario: Production fails fast if TestAuth is enabled
- **WHEN** `PocketMoney.Api` starts with `ASPNETCORE_ENVIRONMENT=Production` and `TestAuth:Enabled=true`
- **THEN** startup throws `InvalidOperationException` and refuses to boot

#### Scenario: Production rejects test tokens and hides test endpoints
- **WHEN** `PocketMoney.Api` runs in `Production` with default configuration
- **THEN** `/api/v1/test/*` endpoints return `404 Not Found` and `pocketmoney-test-auth` JWTs are rejected with `401 Unauthorized`

#### Scenario: Playwright activates Test Auth per context without altering manual browsing
- **WHEN** Playwright runs E2E tests against a local or deployed non-Production environment
- **THEN** it intercepts `pm-config.json` per browser context to enable `testAuth`, while manual browser visits to `pm-config.json` continue using real Firebase Authentication

### Requirement: Tiered Automated Test Suites and CI Gate
The repository SHALL organize tests into `PocketMoney.Global.Test`, `PocketMoney.Application.Test`, `PocketMoney.Api.Test` (real PostgreSQL), and `PocketMoney.Client.Test` (bUnit + Playwright E2E tagged `[Trait("Category", "E2E")]`), and `.github/workflows/ci.yml` SHALL build and run all non-E2E tests (`--filter "Category!=E2E"`) against an ephemeral `postgres:18` container managed by `Testcontainers.PostgreSQL` and publish the Blazor WASM client before Railway deployment.

#### Scenario: CI validates API, Application, Global, and bUnit tests without requiring live browsers
- **WHEN** a push or pull request targets `main`
- **THEN** GitHub Actions restores, builds Release, runs `dotnet test PocketMoney.slnx -c Release --no-build --nologo --filter "Category!=E2E"` against a Testcontainers-managed `postgres:18` container, and publishes `PocketMoney.Client`

#### Scenario: Playwright E2E suite executes without silent skips
- **WHEN** `dotnet test tests/PocketMoney.Client.Test --filter "Category=E2E"` runs against a live local or test client + API
- **THEN** all parent and child success and failure login and ledger scenarios run end-to-end through the real UI with zero silent skips

### Requirement: .NET Aspire 17 Local Orchestration and Observability
The solution SHALL provide `PocketMoney.AppHost` and `PocketMoney.ServiceDefaults` targeting `.NET 11` and `.NET Aspire 17` to orchestrate local PostgreSQL 18 (with a PG 18-scoped persistent volume), API, and Blazor WASM Client startup with OpenTelemetry tracing, metrics, and conditional Serilog OTLP log export.

#### Scenario: Dependency-ordered local startup via AppHost
- **WHEN** a developer runs `dotnet run --project src/Orchestration/PocketMoney.AppHost`
- **THEN** Aspire starts `postgres:18` first (mounting `pocketmoney-postgres18-data` at `/var/lib/postgresql`), waits for `PocketMoney` DB readiness before launching `api`, waits for `api`'s `/healthz` before launching `client`, and streams traces, metrics, and Serilog logs to the Aspire Dashboard

#### Scenario: Explicit EF transactions remain compatible with Aspire Npgsql enrichment
- **WHEN** `PocketMoney.Api` executes `BeginTransactionAsync` under Aspire enrichment
- **THEN** `EnrichNpgsqlDbContext` runs with `DisableRetry = true` so explicit transactions succeed without execution-strategy errors

### Requirement: Railway Production Deployment Parity
The repository SHALL maintain multi-stage `.NET 11` Dockerfiles for `PocketMoney.Api` (copying `PocketMoney.ServiceDefaults`, running as non-root `USER 1000`, honoring dynamic `$PORT`, exposing `/healthz`, applying forward-only EF migrations on startup, and configuring `ForwardedHeaders` with `ForwardLimit = 2`) and `PocketMoney.Client` (`nginx:1.27-alpine` injecting `PM_API_BASE` and `PORT` at container startup).

#### Scenario: Railway proxy chain preserves real client IP for IP-ban enforcement
- **WHEN** a request traverses the Railway edge proxy to `PocketMoney.Api`
- **THEN** `ForwardedHeadersOptions` with `ForwardLimit = 2` resolves the real client IP so the IP-ban ladder does not bucket all users under the proxy IP
