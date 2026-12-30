# Tasks: Issue 0102 — Add .NET Aspire 17

- [x] Pin Aspire `17.0.2`, OpenTelemetry `1.22.0`, ServiceDiscovery `11.1.0`, and `Serilog.Sinks.OpenTelemetry` `4.3.1` in `Directory.Packages.props`
- [x] Create `src/Orchestration/PocketMoney.ServiceDefaults` and add to `PocketMoney.slnx`
- [x] Create `src/Orchestration/PocketMoney.AppHost` orchestrating `postgres:16` → `api` → `client` with persistent volume and health checks
- [x] Wire `AddServiceDefaults`, conditional Serilog OTLP sink, and `EnrichNpgsqlDbContext(DisableRetry = true)` in `PocketMoney.Api`
- [x] Update root `Dockerfile` for `PocketMoney.ServiceDefaults` Railway build parity and verify full build and tests
