# Pocket Money

> A simple, multi-tenant virtual family allowance and append-only ledger web application for parents and kids.

## About

Pocket Money is a lightweight digital banking experience built for families. Parents act as household administrators—creating child profiles, setting per-child currencies (from in-app Points to real-world currencies like USD, EUR, or IRR), and logging deposits (`CREDIT`) or withdrawals (`DEBIT`) with descriptive reasons—while children get a clean, read-only dashboard to check their current balance and transaction history in real time.

The platform is engineered around **simplicity, trust, and shared-device safety**. Every transaction is stored in an immutable, append-only PostgreSQL ledger with atomic balance updates (`FOR UPDATE` row locking) and instant SignalR broadcasts. Children sign in effortlessly using a 5-character Base-31 Account ID and a 4-digit PIN backed by revocable 365-day tokens, while parents sign in via Firebase Authentication and stay protected on shared family devices with a persistent 5-minute inactivity Parent PIN lock.

Under the hood, Pocket Money is built with **.NET 11**, **ASP.NET Core Minimal APIs**, **Blazor WebAssembly** (MudBlazor v9 "Ledger Paper" Material Design 3 theme), **Entity Framework Core 11 + PostgreSQL 18**, and **.NET Aspire 17** for one-command local orchestration and OpenTelemetry observability.

## Quick Start

### Prerequisites

- [.NET 11 SDK](https://dotnet.microsoft.com/download) (`11.0.101`, pinned in [global.json](global.json))
- [Docker](https://www.docker.com/) (for the managed PostgreSQL 18 container)

### Run Locally (Shortest Path via .NET Aspire)

```bash
git clone https://github.com/tohidazizi/pocket-money.git
cd pocket-money
dotnet run --project src/Orchestration/PocketMoney.AppHost
```

Aspire automatically starts **PostgreSQL 18** (with the version-scoped `pocketmoney-postgres18-data` persistent local volume mounted at `/var/lib/postgresql`), launches **PocketMoney.Api** (`http://localhost:5156`, applying EF Core migrations on startup), starts the **Blazor WASM Client** (`http://localhost:5117`), and opens the **Aspire Dashboard** for logs, traces, and metrics.

### Run Tests

```bash
dotnet test PocketMoney.slnx --filter "Category!=E2E"
```

*(Playwright browser E2E tests are tagged `Category=E2E` and run against a live local/test client + API via `dotnet test tests/PocketMoney.Client.Test --filter "Category=E2E"`.)*

## Technical Docs

All baseline architecture, requirements, and design documents live under [`docs/v01/`](docs/v01/):

- [Software Requirements Specification (SRS)](docs/v01/software_requirements_specification_srs_v01.md)
- [System Architecture Design (SAD)](docs/v01/system_architecture_design_sad_v01.md)
- [Software Design Specification (SDS)](docs/v01/software_design_specification_sds_v01.md)
- [API Specification](docs/v01/api_specification_v01.md)
- [UI Specification](docs/v01/ui_specification_v01.md) & [UI Prototype v03](docs/v01/ui_prototype_v03.html)
- [CI/CD Pipeline Configuration](docs/v01/ci_cd_pipeline_configuration_v01.md)
- [SRS ↔ SDS Traceability Matrix](docs/v01/srs_sds_traceability_matrix_v01.md)
- [SAD ↔ SDS Traceability Matrix](docs/v01/sad_sds_traceability_matrix_v01.md)
- [Documentation Checklist](docs/v01/documentation_checklist.md)

### Spec-Driven Development with OpenSpec

This codebase leverages [OpenSpec](https://github.com/Fission-AI/openspec) to plan, agree on, and implement new features before writing code:

- Living system specifications live in [`openspec/specs/`](openspec/specs/).
- Planned changes live in `openspec/changes/issue-{0000}-{short-title}/` and archive into [`openspec/changes/archive/`](openspec/changes/archive/) once completed.
- Workflow rules and GitHub issue lifecycle hooks are configured in [`openspec/config.yaml`](openspec/config.yaml).

## Contribution

Contributions are welcome! To propose or implement a change:

1. Check existing [GitHub Issues](https://github.com/tohidazizi/pocket-money/issues) or open a new issue describing the bug or feature.
2. Plan the change with [OpenSpec](https://github.com/Fission-AI/openspec) using the project naming convention (`issue-{4-digit-id}-{short-title}` — OpenSpec will automatically check for a matching GitHub issue and confirm before creating the change).
3. Create a feature branch, implement the change with unit/integration/UI tests, and verify:
   ```bash
   dotnet build PocketMoney.slnx -c Release
   dotnet test PocketMoney.slnx -c Release --filter "Category!=E2E"
   openspec validate --all --strict
   ```
4. Open a Pull Request targeting `main` and reference the related issue.

## License

This project is licensed under the **MIT License**.
