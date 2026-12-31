# Spec Delta

## MODIFIED Requirements

### Requirement: Tiered Automated Test Suites and CI Gate
The repository SHALL organize tests into `PocketMoney.Global.Test`, `PocketMoney.Application.Test`, `PocketMoney.Api.Test` (real PostgreSQL), and `PocketMoney.Client.Test` (bUnit + Playwright E2E tagged `[Trait("Category", "E2E")]`), and `.github/workflows/ci.yml` SHALL build and run all non-E2E tests (`--filter "Category!=E2E"`) against a `postgres:18` service container and publish the Blazor WASM client before Railway deployment.

#### Scenario: CI validates API, Application, Global, and bUnit tests without requiring live browsers
- **WHEN** a push or pull request targets `main`
- **THEN** GitHub Actions restores, builds Release, runs `dotnet test PocketMoney.slnx -c Release --no-build --nologo --filter "Category!=E2E"` against `postgres:18`, and publishes `PocketMoney.Client`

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
