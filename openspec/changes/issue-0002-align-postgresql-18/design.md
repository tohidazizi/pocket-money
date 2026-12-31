# Design

## Context

See `proposal.md` for motivation and environment drift context. The existing stack already uses `.NET 11`, `Microsoft.EntityFrameworkCore` `11.0.1`, `Npgsql.EntityFrameworkCore.PostgreSQL` `11.0.0`, and `Aspire.Hosting.PostgreSQL` `17.0.2`. Production on Railway already runs `ghcr.io/railwayapp-templates/postgres-ssl:18` (500 MB volume mounted at `/var/lib/postgresql/data`, `PGDATA=/var/lib/postgresql/data/pgdata`). Only local orchestration, CI, and repository docs/specs remain on PostgreSQL 16.

## Goals / Non-Goals

**Goals:**
- Align local `.NET Aspire 17` orchestration and GitHub Actions CI to `postgres:18` so all three environments run PostgreSQL 18.
- Avoid breaking local developer machines that already have a PostgreSQL 16 Docker volume named `pocketmoney-postgres-data`.
- Keep the persistence layer and EF Core migrations unchanged and forward-compatible with a future PostgreSQL 18 -> 19 upgrade once Railway ships `postgres-ssl:19`.

**Non-Goals:**
- Upgrading to PostgreSQL 19 (deferred in #1 until Railway publishes `ghcr.io/railwayapp-templates/postgres-ssl:19`).
- Modifying Railway production configuration or running any production database migration (production is already on PostgreSQL 18).
- Pinning `SetPostgresVersion(18, 0)` in `UseNpgsql(...)` or altering EF Core migrations (`M001`, `M002`).

## Decisions

### 1. Version-Scoped Aspire Data Volume (`pocketmoney-postgres18-data`)
- **Decision:** Rename `.WithDataVolume("pocketmoney-postgres-data")` to `.WithDataVolume("pocketmoney-postgres18-data")` in `src/Orchestration/PocketMoney.AppHost/Program.cs`, keeping `.WithImageTag("18")` immediately before `.WithDataVolume(...)`.
- **Rationale:** Starting with PostgreSQL 18, the official `postgres` Docker image changed its `PGDATA` volume layout from `/var/lib/postgresql/data` to `/var/lib/postgresql` (writing cluster files under `/var/lib/postgresql/18/docker`). `Aspire.Hosting.PostgreSQL` `17.0.2` automatically inspects the configured image tag when `WithDataVolume` is called and mounts `/var/lib/postgresql` for major >= 18. Reusing the legacy PG 16 volume name would cause startup failure due to major-version cluster incompatibility. A version-scoped name makes the transition clean on every developer machine and mirrors what will later happen for `pocketmoney-postgres19-data`.
- **Alternative considered:** Reusing `pocketmoney-postgres-data` and documenting `docker volume rm pocketmoney-postgres-data` as a manual prerequisite. Rejected because it breaks existing developer setups on first `dotnet run` after `git pull`.

### 2. Pin Major Tag `18` (`postgres:18`) in Aspire and CI
- **Decision:** Use the floating major tag `"18"` in `Program.cs` (`.WithImageTag("18")`) and `postgres:18` in `.github/workflows/ci.yml`.
- **Rationale:** Matches Railway's `ghcr.io/railwayapp-templates/postgres-ssl:18` tracking behavior (automatically picking up minor security patches within PostgreSQL 18 while keeping major version locked).
- **Alternative considered:** Pinning a specific minor (e.g., `18.7`) or omitting `.WithImageTag(...)` to inherit Aspire's internal default (`18.6`). Rejected because explicit `"18"` documents the version contract directly in `Program.cs` and tracks upstream minor CVE fixes consistently with CI and Railway.

### 3. Keep Npgsql Default Target Version (Do Not Call `SetPostgresVersion`)
- **Decision:** Leave `PersistenceServiceCollectionExtensions.cs` (`UseNpgsql(connectionString)`) unchanged without calling `SetPostgresVersion(18, 0)`.
- **Rationale:** Pocket Money does not currently require PG 18-specific EF Core SQL generation features, and leaving the default avoids unnecessary model/SQL churn while remaining fully compatible with PG 18 (and future PG 19).

## Risks / Trade-offs

- **[Local dev data reset]** Switching to `pocketmoney-postgres18-data` starts local Aspire developers with an empty `pocketmoney_dev` database on first boot (and leaves the old `pocketmoney-postgres-data` volume behind until manually pruned) -> Mitigation: `PocketMoney.Api` auto-applies EF Core migrations on startup (`Database.Migrate()`), and `README.md` / developer notes can mention removing the unused legacy `pocketmoney-postgres-data` volume if desired.
- **[Local standalone Postgres for `PocketMoney.Api.Test`]** Developers running `dotnet test` locally outside CI connect `DatabaseFixture` to `localhost:5432`. If a developer's local standalone Docker Postgres on `:5432` is still PG 16, tests will still pass locally while CI validates against `postgres:18` -> Mitigation: Document running PostgreSQL 18 locally (and note CI enforces `postgres:18` on every push/PR).

## Migration Plan

1. Apply configuration, doc, and spec updates on a feature branch.
2. Verify build and non-E2E tests against a PostgreSQL 18 container (`postgres:18`) locally and via GitHub Actions CI.
3. Merge to `main` (no production database changes required since Railway is already running `postgres-ssl:18`).
4. Rollback: Simple git revert of the config/doc changes restores `postgres:16` in Aspire/CI with zero impact on production.
