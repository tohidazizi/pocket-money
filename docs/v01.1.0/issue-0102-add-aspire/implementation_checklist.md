# Implementation Checklist: Issue 0102 — Add .NET Aspire 17

Tracks every task for [implementation_plan.md](implementation_plan.md).
Legend: `[ ]` pending · `[~]` in progress · `[x]` done

---

## 1. Documentation & Planning
- [x] Write implementation plan to `docs/v01.1.0/issue-0102-add-aspire/implementation_plan.md`
- [x] Write implementation checklist to `docs/v01.1.0/issue-0102-add-aspire/implementation_checklist.md`

## 2. Central Package Management & Solution (`Directory.Packages.props`, `PocketMoney.slnx`)
- [x] Pin Aspire `17.0.2`, ServiceDiscovery `11.1.0`, OpenTelemetry `1.22.0`, and `Serilog.Sinks.OpenTelemetry` `4.3.1` in `Directory.Packages.props`
- [x] Add `/src/Orchestration/` folder with `PocketMoney.AppHost` and `PocketMoney.ServiceDefaults` to `PocketMoney.slnx`

## 3. ServiceDefaults (`src/Orchestration/PocketMoney.ServiceDefaults`)
- [x] Create `PocketMoney.ServiceDefaults.csproj` (`<IsAspireSharedProject>true</IsAspireSharedProject>`, `Microsoft.AspNetCore.App`)
- [x] Create `Extensions.cs` (`AddServiceDefaults`, OpenTelemetry tracing/metrics/logging with health-path filtering and conditional OTLP export, liveness health check, service discovery, HTTP resilience, `MapDefaultEndpoints`)

## 4. AppHost (`src/Orchestration/PocketMoney.AppHost`)
- [x] Create `PocketMoney.AppHost.csproj` (`Microsoft.NET.Sdk`, `Aspire.Hosting.AppHost`, `Aspire.Hosting.Dotnet`, `Aspire.Hosting.PostgreSQL`)
- [x] Create `Program.cs` orchestrating `postgres:16` (`pocketmoney-postgres-data`, `ContainerLifetime.Persistent`, DB `PocketMoney`/`pocketmoney_dev`) → `api` (`WithReference(db).WaitFor(db).WithHttpHealthCheck("/healthz")`) → `client` (`WithReference(api).WaitFor(api).WithHttpHealthCheck("/")`)
- [x] Create `Properties/launchSettings.json`, `appsettings.json`, `appsettings.Development.json`, and `aspire.config.json`

## 5. API Integration & Railway Docker Compatibility (`PocketMoney.Api`, `Dockerfile`)
- [x] Reference `PocketMoney.ServiceDefaults`, `Aspire.Npgsql.EntityFrameworkCore.PostgreSQL`, and `Serilog.Sinks.OpenTelemetry` in `PocketMoney.Api.csproj`
- [x] Wire `builder.AddServiceDefaults()`, conditional Serilog OTLP sink (with `OTEL_EXPORTER_OTLP_HEADERS` parsing), `builder.EnrichNpgsqlDbContext<PocketMoneyDbContext>(s => s.DisableRetry = true)`, and `app.MapDefaultEndpoints()` in `PocketMoney.Api/Program.cs` (preserving `/healthz`)
- [x] Add `COPY src/Orchestration/PocketMoney.ServiceDefaults src/Orchestration/PocketMoney.ServiceDefaults` to root `Dockerfile`

## 6. Build, Tests & Live Verification
- [x] `dotnet restore PocketMoney.slnx` and `dotnet build PocketMoney.slnx -c Release --no-restore` pass with 0 errors and 0 `ASPIRE012` warnings
- [x] `dotnet test PocketMoney.slnx -c Release --no-build --nologo --filter "Category!=E2E"` passes 100% (117/117)
- [x] `dotnet publish src/Presentation/PocketMoney.Api/PocketMoney.Api.csproj -c Release /p:UseAppHost=false` passes cleanly (Dockerfile publish parity; `docker build` hit `mcr.microsoft.com` TLS EOF on host)
- [ ] Live run of `dotnet run --project src/Orchestration/PocketMoney.AppHost` — AppHost boots cleanly to DCP launch, but local **Norton Web/Mail Shield** intercepts loopback TLS (`127.0.0.1` / `[::1]`) and re-signs DCP's internal API server cert with `CN=Norton Web/Mail Shield Untrusted Root`. Re-run after excluding `dcp.exe` / loopback HTTPS scanning in Norton.
- [x] Create walkthrough artifact with verification results and Norton TLS diagnosis
