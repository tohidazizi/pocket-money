# Proposal: Add .NET Aspire 17 Orchestration & ServiceDefaults (`issue-0102`)

## Why

Local development required manually launching PostgreSQL, the API, and the Blazor WASM client in order without unified traces, metrics, or structured log correlation. Adding `.NET Aspire 17.0.2` provides one-command dependency-ordered local orchestration and Aspire Dashboard observability without affecting Railway production deployments or CI.

## What Changes

- Added `src/Orchestration/PocketMoney.AppHost` (`Aspire.Hosting.AppHost`, `Aspire.Hosting.Dotnet`, `Aspire.Hosting.PostgreSQL` `17.0.2`) orchestrating persistent `postgres:16` (`pocketmoney-postgres-data`) → `api` (`WaitFor(db)`, `/healthz`, `ClientBaseUrl` wired from client endpoint) → `client` (`WaitFor(api)`).
- Added `src/Orchestration/PocketMoney.ServiceDefaults` (`OpenTelemetry.*`, `Microsoft.Extensions.ServiceDiscovery`, HTTP resilience, `/health` & `/alive` in Development).
- Wired `AddServiceDefaults(includeOpenTelemetryLoggerProvider: false)`, conditional `Serilog.Sinks.OpenTelemetry` (URL-decoding `OTEL_EXPORTER_OTLP_HEADERS`), and `EnrichNpgsqlDbContext(DisableRetry = true)` in `PocketMoney.Api`.
- Updated root `Dockerfile` to copy `src/Orchestration/PocketMoney.ServiceDefaults` so Railway API Docker builds remain intact.
