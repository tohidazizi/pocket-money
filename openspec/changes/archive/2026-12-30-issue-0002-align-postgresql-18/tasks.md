# Tasks

## 1. Local .NET Aspire 17 Orchestration (PostgreSQL 18)

- [x] 1.1 Update `src/Orchestration/PocketMoney.AppHost/Program.cs` to use `.WithImageTag("18")` and `.WithDataVolume("pocketmoney-postgres18-data")` (keeping `.WithImageTag("18")` before `.WithDataVolume(...)`) and update its inline comment; verify `dotnet build src/Orchestration/PocketMoney.AppHost/PocketMoney.AppHost.csproj -c Release` succeeds with zero errors.
- [x] 1.2 Update local PostgreSQL version and volume references in `README.md`, `docs/v01/software_design_specification_sds_v01.md`, and `docs/v01/system_architecture_design_sad_v01.md` from PostgreSQL 16 / `pocketmoney-postgres-data` to PostgreSQL 18 / `pocketmoney-postgres18-data`, and verify no stale `postgres:16` or `PostgreSQL 16` references remain in those files.

## 2. GitHub Actions CI Parity (PostgreSQL 18)

- [x] 2.1 Update `.github/workflows/ci.yml` `services.postgres.image` from `postgres:16` to `postgres:18` and update the accompanying comment; verify `.github/workflows/ci.yml` parses cleanly and contains no `postgres:16` references.
- [x] 2.2 Update CI and environment matrix PostgreSQL references in `docs/v01/ci_cd_pipeline_configuration_v01.md` to `postgres:18` (with `pocketmoney-postgres18-data` locally and Railway `postgres-ssl:18` parity in production), and verify no stale `postgres:16` references remain in that document.

## 3. End-to-End Build, Test, and Spec Verification

- [x] 3.1 Run `dotnet build PocketMoney.slnx -c Release` and `dotnet test PocketMoney.slnx -c Release --filter "Category!=E2E"` against PostgreSQL 18 (and verify `PocketMoney.AppHost` starts cleanly against `postgres:18` with `/var/lib/postgresql` when Docker is available), confirming all non-E2E tests pass.
- [x] 3.2 Run `openspec validate --all --strict` and verify zero errors and zero warnings across all specs and changes.

## Workflow follow-up

- Sync delta specs and archive `issue-0002-align-postgresql-18` after implementation and review are complete.
- Comment the archived summary on GitHub Issue #2 (and close Issue #2 if accepted).
