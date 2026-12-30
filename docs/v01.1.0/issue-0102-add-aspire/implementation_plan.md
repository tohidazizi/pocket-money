# Implementation Plan: Add .NET Aspire 17 Orchestration & ServiceDefaults

> **Issue:** `issue-0102-add-aspire`
> **Target Release:** v01.1.0
> **Aspire Version:** `.NET Aspire 17.0.2` (`.NET 11.0.101`)

## Goal Description

Add the latest stable **.NET Aspire (`17.0.2`)** to `PocketMoney.slnx` to orchestrate local development with strict dependency-ordered startup and full Aspire Dashboard observability:

1. **Database first (`postgres` / `PocketMoney`)**: Aspire launches a managed PostgreSQL 16 container with a persistent Docker volume (`pocketmoney-postgres-data`, `ContainerLifetime.Persistent`) and database `pocketmoney_dev`, automatically exposing a health check and injecting `ConnectionStrings__PocketMoney`.
2. **API second (`api` / `PocketMoney.Api`)**: Starts only after the `PocketMoney` database resource is healthy (`WaitFor(db)`), applies forward-only EF Core migrations on startup (`db.Database.Migrate()`), and exposes `/healthz` (checked by Aspire via `WithHttpHealthCheck("/healthz")`).
3. **Client third (`client` / `PocketMoney.Client`)**: Standalone Blazor WebAssembly runs via Aspire 17's `AddDotnetProject(...)` and starts only after `api` passes `/healthz` (`WaitFor(api)`), preserving `pm-config.json`, CORS (`http://localhost:5117` → `http://localhost:5156`), Railway nginx parity, and Playwright E2E compatibility.
4. **Observability (`PocketMoney.ServiceDefaults`)**: Adds OpenTelemetry traces, metrics, and health checks (`/health`, `/alive`) alongside Npgsql instrumentation (`EnrichNpgsqlDbContext`) and conditional Serilog OTLP log forwarding so structured logs, HTTP traces, and SQL spans all correlate in the Aspire Dashboard without impacting Production or CI.

---

## Architecture & Key Decisions

```mermaid
flowchart LR
    PG["postgres (Container)<br/>postgres:16 + persistent volume"]
    DB["PocketMoney (Database)<br/>pocketmoney_dev<br/>NpgSql health check"]
    API["api (PocketMoney.Api)<br/>http://localhost:5156<br/>EF Migrate + GET /healthz"]
    CLIENT["client (PocketMoney.Client)<br/>http://localhost:5117<br/>Blazor WASM + GET /"]
    DASH["Aspire Dashboard<br/>OTLP Traces, Metrics & Serilog Logs"]

    PG --> DB
    DB -- "WithReference(db)<br/>WaitFor(db)" --> API
    API -- "WithReference(api)<br/>WaitFor(api)" --> CLIENT
    API -. "OTLP (gRPC/HTTP)<br/>Traces, Metrics, Serilog" .-> DASH
```

### Design Guardrails & Decisions

1. **Aspire 17 SDK Model**: Uses `<Project Sdk="Microsoft.NET.Sdk">` + `Aspire.Hosting.AppHost` (`17.0.2`) + `Aspire.Hosting.Dotnet` (`17.0.2`) and `AddDotnetProject(...)` instead of the obsolete `Aspire.AppHost.Sdk` (`ASPIRE012`) and `AddProject<T>()`.
2. **PostgreSQL 16 + Persistent Volume + Dynamic Host Port**: Matches CI (`postgres:16`) and SDS §1.1. Uses `WithDataVolume("pocketmoney-postgres-data")` and `WithLifetime(ContainerLifetime.Persistent)` without binding host port `5432`, so it never collides with an existing local Postgres instance used by `PocketMoney.Api.Test`. EF Core migrations remain inside `PocketMoney.Api` on startup.
3. **Minimal Resource Topology**: No PgWeb or pgAdmin containers added.
4. **Standalone Blazor WASM Parity**: Runs `PocketMoney.Client` directly via `AddDotnetProject` with the `http` launch profile (`http://localhost:5117`), keeping `pm-config.json` (`http://localhost:5156`), CORS, Railway nginx deployment, and Playwright E2E tests unchanged.
5. **EF Core Transaction Safety (`DisableRetry = true`)**: `InvitationService`, `TransactionService`, and `TestAuthEndpoints` use explicit `BeginTransactionAsync(...)`. Setting `settings.DisableRetry = true` on `EnrichNpgsqlDbContext<PocketMoneyDbContext>` enables Npgsql OpenTelemetry traces/metrics and EF Core health checks without injecting `NpgsqlRetryingExecutionStrategy`.
6. **Serilog + Aspire OTLP Integration**: `Serilog.Sinks.OpenTelemetry` is wired conditionally when `OTEL_EXPORTER_OTLP_ENDPOINT` is set, explicitly parsing `OTEL_EXPORTER_OTLP_PROTOCOL`, `OTEL_EXPORTER_OTLP_HEADERS` (including `x-otlp-api-key`), and `OTEL_SERVICE_NAME`. When unset (Production/Railway/CI), OTLP export is skipped cleanly.
7. **Railway Preservation**: `PocketMoney.Api` retains `/healthz` for Railway; root `Dockerfile` adds a single `COPY src/Orchestration/PocketMoney.ServiceDefaults src/Orchestration/PocketMoney.ServiceDefaults` line so Railway API builds continue to compile without bundling `AppHost`. `PocketMoney.Client/Dockerfile` and `.github/workflows/ci.yml` remain unchanged.

---

## Proposed Changes

### Component 1: Central Package Management & Solution (`Directory.Packages.props`, `PocketMoney.slnx`)
- **[MODIFY] `Directory.Packages.props`**: Pin `Aspire.Hosting.AppHost` (`17.0.2`), `Aspire.Hosting.Dotnet` (`17.0.2`), `Aspire.Hosting.PostgreSQL` (`17.0.2`), `Aspire.Npgsql.EntityFrameworkCore.PostgreSQL` (`17.0.2`), `Microsoft.Extensions.ServiceDiscovery` (`11.1.0`), `OpenTelemetry.*` (`1.22.0`), and `Serilog.Sinks.OpenTelemetry` (`4.3.1`). (`Microsoft.Extensions.Http.Resilience` `11.1.0` is already pinned.)
- **[MODIFY] `PocketMoney.slnx`**: Add `/src/Orchestration/` folder containing `PocketMoney.AppHost.csproj` and `PocketMoney.ServiceDefaults.csproj`.

### Component 2: `src/Orchestration/PocketMoney.ServiceDefaults`
- **[NEW] `PocketMoney.ServiceDefaults.csproj`**: `<IsAspireSharedProject>true</IsAspireSharedProject>`, `<FrameworkReference Include="Microsoft.AspNetCore.App" />`, resilience, service discovery, and OpenTelemetry packages.
- **[NEW] `Extensions.cs`** (`namespace Microsoft.Extensions.Hosting`):
  - `AddServiceDefaults<TBuilder>()`: OpenTelemetry logging/metrics/tracing (excluding `/health`, `/alive`, `/healthz` from traces), conditional `UseOtlpExporter()` when `OTEL_EXPORTER_OTLP_ENDPOINT` is configured, default `"self"` liveness health check, service discovery, and standard `HttpClient` resilience.
  - `MapDefaultEndpoints(WebApplication)`: maps `/health` and `/alive` in `Development` only.

### Component 3: `src/Orchestration/PocketMoney.AppHost`
- **[NEW] `PocketMoney.AppHost.csproj`**: `<Project Sdk="Microsoft.NET.Sdk">`, `<OutputType>Exe</OutputType>`, `<UserSecretsId>`, referencing `Aspire.Hosting.AppHost`, `Aspire.Hosting.Dotnet`, and `Aspire.Hosting.PostgreSQL`.
- **[NEW] `Program.cs`**:
  - `postgres` (`postgres:16`, persistent volume `pocketmoney-postgres-data`, `ContainerLifetime.Persistent`) → `db = postgres.AddDatabase("PocketMoney", databaseName: "pocketmoney_dev")`.
  - `api = builder.AddDotnetProject("api", "../../Presentation/PocketMoney.Api/PocketMoney.Api.csproj", options => options.LaunchProfileName = "http").WithReference(db).WaitFor(db).WithHttpHealthCheck("/healthz").WithExternalHttpEndpoints()`.
  - `client = builder.AddDotnetProject("client", "../../Presentation/PocketMoney.Client/PocketMoney.Client.csproj", options => options.LaunchProfileName = "http").WithReference(api).WaitFor(api).WithHttpHealthCheck("/").WithExternalHttpEndpoints()`.
- **[NEW] `Properties/launchSettings.json`**: `https` (default) and `http` Aspire Dashboard / OTLP / Resource Service profiles.
- **[NEW] `appsettings.json` & `appsettings.Development.json`**: Aspire AppHost log levels.

### Component 4: `PocketMoney.Api` & Root `Dockerfile`
- **[MODIFY] `src/Presentation/PocketMoney.Api/PocketMoney.Api.csproj`**: Add project reference to `PocketMoney.ServiceDefaults` and package references to `Aspire.Npgsql.EntityFrameworkCore.PostgreSQL` and `Serilog.Sinks.OpenTelemetry`.
- **[MODIFY] `src/Presentation/PocketMoney.Api/Program.cs`**:
  - Call `builder.AddServiceDefaults()`.
  - Update `UseSerilog(...)` with `.Enrich.FromLogContext()` and conditional `.WriteTo.OpenTelemetry(...)` parsing `OTEL_EXPORTER_OTLP_ENDPOINT`, `OTEL_EXPORTER_OTLP_PROTOCOL`, `OTEL_EXPORTER_OTLP_HEADERS`, and `OTEL_SERVICE_NAME`.
  - Call `builder.EnrichNpgsqlDbContext<PocketMoneyDbContext>(settings => settings.DisableRetry = true)`.
  - Call `app.MapDefaultEndpoints()` while preserving `app.MapGet("/healthz", ...)`.
- **[MODIFY] `Dockerfile`**: Add `COPY src/Orchestration/PocketMoney.ServiceDefaults src/Orchestration/PocketMoney.ServiceDefaults` before `dotnet restore`.

---

## Verification Plan

1. `dotnet restore PocketMoney.slnx` and `dotnet build PocketMoney.slnx -c Release --no-restore` — 0 errors, 0 `ASPIRE012` warnings.
2. `dotnet test PocketMoney.slnx -c Release --no-build --nologo --filter "Category!=E2E"` — all existing unit & API integration tests pass (including explicit transaction tests and `TestAuthSecurityTests`).
3. `docker build -t pocketmoney-api:aspire-check .` — confirms Railway API Dockerfile builds cleanly with `PocketMoney.ServiceDefaults`.
4. Live Aspire run (`dotnet run --project src/Orchestration/PocketMoney.AppHost`):
   - Verify startup order: `postgres` / `PocketMoney` (Healthy) → `api` (`http://localhost:5156/healthz` `200 OK`) → `client` (`http://localhost:5117` `200 OK`).
   - Verify Blazor WASM loads at `http://localhost:5117` and communicates with `http://localhost:5156` without CORS errors.
   - Verify Aspire Dashboard receives Serilog structured logs, HTTP + Npgsql distributed traces, and metrics.
   - Restart AppHost and confirm Postgres data persists in `pocketmoney-postgres-data`.
