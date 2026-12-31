# Proposal

**GitHub Issue:** https://github.com/tohidazizi/pocket-money/issues/2 (related to https://github.com/tohidazizi/pocket-money/issues/1)

## Why

Production on Railway is already running PostgreSQL 18 (`ghcr.io/railwayapp-templates/postgres-ssl:18`), while local `.NET Aspire 17` orchestration and GitHub Actions CI are still pinned to `postgres:16`. While PostgreSQL 19 is deferred until Railway publishes `postgres-ssl:19` (#1), closing the current PG 16 -> PG 18 version drift aligns all three environments on the same major version and adopts the PostgreSQL 18+ Docker volume layout (`/var/lib/postgresql`) ahead of an eventual 18 -> 19 upgrade.

## What Changes

- Upgrade `.NET Aspire 17` local PostgreSQL orchestration in `src/Orchestration/PocketMoney.AppHost/Program.cs` from `postgres:16` to `postgres:18`.
- **BREAKING (local dev volume):** Switch Aspire's named persistent data volume from `pocketmoney-postgres-data` to `pocketmoney-postgres18-data` so existing local PG 16 data volumes do not conflict with PostgreSQL 18's `/var/lib/postgresql` data directory layout.
- Upgrade GitHub Actions CI service container in `.github/workflows/ci.yml` from `postgres:16` to `postgres:18`.
- Update living documentation and OpenSpec specs (`README.md`, `docs/v01/ci_cd_pipeline_configuration_v01.md`, `docs/v01/software_design_specification_sds_v01.md`, `docs/v01/system_architecture_design_sad_v01.md`, and `openspec/specs/testing-orchestration-and-ci/spec.md`) to reflect PostgreSQL 18 parity across local, CI, and production.

## Capabilities

### New Capabilities

_(None)_

### Modified Capabilities

- `testing-orchestration-and-ci`: Update CI gate requirement from `postgres:16` to `postgres:18` and `.NET Aspire 17` local orchestration requirement from `postgres:16` to `postgres:18` with a PG 18-scoped persistent volume.

## Impact

- **Orchestration:** `src/Orchestration/PocketMoney.AppHost/Program.cs`
- **CI:** `.github/workflows/ci.yml`
- **Docs & Specs:** `README.md`, `docs/v01/ci_cd_pipeline_configuration_v01.md`, `docs/v01/software_design_specification_sds_v01.md`, `docs/v01/system_architecture_design_sad_v01.md`, `openspec/specs/testing-orchestration-and-ci/spec.md`
- **Application / Persistence / Production:** No C# application code, EF Core migration, NuGet package, or Railway production changes required (`Npgsql.EntityFrameworkCore.PostgreSQL` `11.0.0`, `Aspire.Hosting.PostgreSQL` `17.0.2`, and Railway `postgres-ssl:18` are already in place).
- **Local Developers:** First `dotnet run --project src/Orchestration/PocketMoney.AppHost` after the change initializes a fresh `pocketmoney-postgres18-data` volume and auto-applies EF Core migrations (`M001`, `M002`); the legacy `pocketmoney-postgres-data` Docker volume can be deleted manually when no longer needed.
