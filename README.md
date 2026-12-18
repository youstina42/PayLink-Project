# PayLink

PayLink is a .NET 9 bill-payment and digital-wallet system for the Advanced Software Engineering year-work project. Customers and agents can inquire about bills, pay through configured biller adapters, hold and settle wallet funds, and review payment status and history. SQL Server is the durable source of truth and RabbitMQ supports background notification and reconciliation workflows. A React + TypeScript + Vite frontend is included.

The final report is available as a PDF: **[Final Project Report (PDF)](docs/reports/final-project-report.pdf)**. The editable Markdown source is [`docs/reports/final-project-report.md`](docs/reports/final-project-report.md).

## 1. Project overview

PayLink is a **Layered Modular Monolith**: modules share one ASP.NET Core host and one SQL Server database, communicate through application contracts, and are not independently deployed microservices. See [ADR 0002](docs/adr/2-architecture-style.md). The runtime includes three biller integrations (ElectroCo, AquaCo, and TopUpNet), each backed by a Docker mock; simulated SMS/email/push senders; and filesystem-based reconciliation input.

Scope boundaries: NetCo batch processing, real card processing, live notification gateways, live biller endpoints, and external settlement connectors are not implemented. `GET /openapi/v1.json` is exposed only in the Development environment.

## 2. Implemented features and modules

- **Accounts and Wallet:** registration/verification, ledger-derived balances, top-ups, holds/capture/release, refund requests/approval, account block/unblock, and audit logging.
- **Authentication:** JWT login and authenticated profile/security endpoints.
- **Biller Catalog:** billers, services, required input fields, amount limits, and enable/disable controls.
- **Biller Integration:** ElectroCo v2 (signed REST/JSON with integer piasters), AquaCo (XML), TopUpNet (asynchronous callback), adapter factory, and callback conflict/duplicate handling.
- **Payments:** inquiry, idempotent wallet payments, explicit payment state machine, fraud checks (blocked account, velocity, daily limit), timeout-to-`Unknown` handling, status-query retries, and payment history.
- **Fees and Commissions:** configurable fixed, percentage, tiered, and promotional fee strategies, plus agent commission and daily totals reporting.
- **Notifications:** persisted channel-specific work, retry/lease handling, RabbitMQ delivery, and dead-letter handling; actual SMS/email/push providers are simulated.
- **Reconciliation and Reports:** settlement-file import, discrepancy/conflict review, authorized manual resolution, scheduled daily jobs, and daily totals.

Module source folders are under `src/PayLink.Api/Modules/`. The frontend covers customer, agent, support, and admin workflows. Source inspection shows more than 20 REST route registrations plus `/health`, 14 EF Core migrations, and 31 `DbSet` collections.

## 3. Architecture and technology stack

| Area | Technology / implementation |
|---|---|
| Backend | .NET 9 / ASP.NET Core minimal APIs, modular monolith under `src/PayLink.Api/` |
| Frontend | React 18 + TypeScript + Vite, `frontend/` (run with `npm`; not a Compose service) |
| Database | SQL Server 2022, EF Core migrations, shared `PayLinkDbContext` with logical module ownership |
| Messaging | RabbitMQ 3 with management UI; durable SQL state and RabbitMQ delivery/scheduling |
| Biller mocks | ElectroCo (`127.0.0.1:5101`), AquaCo (`5102`), TopUpNet (`5103`), all built as Docker images |
| Local orchestration | `docker-compose.yml` services: `db`, `rabbitmq`, `demo-init`, `api`, and the three mocks |
| API docs | Development-only OpenAPI JSON at `http://localhost:8080/openapi/v1.json` (Swagger UI is not enabled) |

Named Compose volumes `sqlserver_data` and `rabbitmq_data` preserve local SQL Server and RabbitMQ data. All published ports bind to `127.0.0.1`.

## 4. Prerequisites

- Git.
- Docker Desktop with Docker Compose v2 (Linux containers).
- Node.js 20+ with `npm` for the frontend (the repository includes `frontend/package-lock.json`).
- PowerShell for the commands in this README.
- .NET 9 SDK for local `dotnet format`/build/test commands; it is not required just to run the Docker Compose backend.

## 5. Quick start

> **Clean-clone two-command startup is not currently possible.** The assignment asks the README to let a stranger run the system with two commands. A clean clone still needs a one-time local `.env` file containing secrets that are intentionally not committed, and the frontend is not containerized in `docker-compose.yml` and needs `npm ci` before it can start. No existing Compose service, Dockerfile, or npm script removes those setup steps. The commands below do not modify Compose or production code to hide this gap.

After the one-time setup in [§6 Environment setup](#6-environment-setup), **normal startup uses two commands**:

1. From the repository root, start the backend stack (including `demo-init` and mocks):

   ```powershell
   docker compose up -d --build --wait
   ```

2. In a second PowerShell terminal, start the frontend development server:

   ```powershell
   cd frontend; npm run dev
   ```

Open `http://localhost:5173`. The API is at `http://localhost:8080`, Development OpenAPI at `http://localhost:8080/openapi/v1.json`, biller mocks at `http://127.0.0.1:5101`–`5103`, and RabbitMQ management at `http://localhost:15672`.

Check API/database connectivity with:

```powershell
Invoke-RestMethod http://localhost:8080/health
```

`GET /health` checks only SQL Server connectivity (it returns Healthy/database Connected or HTTP 503); it does not check RabbitMQ or the biller mocks. Compose checks `db` and `rabbitmq` health, and the deployment script additionally checks all three mock `/health` endpoints.

To stop the stack while retaining named volumes:

```powershell
docker compose stop
```

`docker compose down` removes containers and the Compose network but keeps named volumes. Do not run `docker compose down --volumes` or prune volumes unless you intentionally want to destroy local data.

## 6. Environment setup

These steps are required **once per clean clone** (and again after dependency or secret changes). They are the difference between clean-clone setup and normal two-command startup.

1. Create your local `.env` from `.env.example` and replace the placeholder/local-development sample values with your own local values. `.env` is git-ignored; never commit it or reuse local sample values in shared or production environments.

   ```powershell
   Copy-Item .env.example .env
   # Edit .env with a text editor and supply the required local values below.
   ```

   Required Compose variables (Compose fails with a message if these are missing):

   | Variable | Purpose / requirement |
   |---|---|
   | `MSSQL_SA_PASSWORD` | Local SQL Server `sa` password for the Compose database |
   | `RABBITMQ_PASSWORD` | Local RabbitMQ password |
   | `RABBITMQ_USER` | Optional RabbitMQ user; defaults to `paylink` |
   | `ASPNETCORE_ENVIRONMENT` | Set to `Development` for the local demo stack |
   | `ELECTROCO_SIGNING_SECRET` | Local development HMAC signing secret shared by the API and ElectroCo mock |
   | `TOPUPNET_CALLBACK_SECRET` | Local development TopUpNet callback secret; production startup rejects weak/known development values |
   | `JWT_SIGNING_KEY` | Random local signing key of at least 32 characters |

   Optional demo accounts: set `PAYLINK_DEMO_ADMIN_PASSWORD`, `PAYLINK_DEMO_SUPPORT_PASSWORD`, and `PAYLINK_DEMO_AGENT_PASSWORD` (minimum 8 characters each). If one is left blank, `demo-init` skips that staff/agent account while still initializing billers, services, required fields, fee rules, and limits.

   Optional mock/deployment settings also consumed by Compose include `PAYLINK_IMAGE_TAG`, `TOPUPNET_MOCK_CALLBACK_URL`, `ELECTROCO_MOCK_SCENARIO`, `ELECTROCO_MOCK_DELAY_MS`, `AQUACO_MOCK_SCENARIO`, `AQUACO_MOCK_DELAY_MS`, `TOPUPNET_MOCK_SCENARIO`, `TOPUPNET_MOCK_DELAY_MS`, `TOPUPNET_CALLBACK_STATUS`, `TOPUPNET_CALLBACK_REPEAT_COUNT`, and `TOPUPNET_CALLBACK_DELAY_MS`; defaults are defined in `docker-compose.yml`.

   Generate a local signing key in PowerShell if needed:

   ```powershell
   $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
   $bytes = New-Object byte[] 32
   $rng.GetBytes($bytes)
   [Convert]::ToBase64String($bytes)
   $rng.Dispose()
   ```

2. Install frontend dependencies once (or after dependency changes):

   ```powershell
   Push-Location frontend
   npm ci
   Pop-Location
   ```

`demo-init` is a **one-shot Compose initialization service** (`restart: "no"`), not a persistent service or host installer. Compose starts it during `docker compose up`; the API waits for it to complete successfully (`service_completed_successfully`). It runs only in automatic Development mode, applies EF Core migrations, and idempotently creates missing demo billers, services, required fields, fee rules, limits, and any configured demo accounts without overwriting existing records or passwords. It may be started/recreated again by later Compose `up` runs; repeating it is safe because seeding is idempotent.

## 7. Demo accounts and workflows

`demo-init` provisions three fixed demo staff/agent accounts when their passwords are configured in `.env`:

- Admin user ID: `11111111-1111-4111-8111-111111111111`
- Support user ID: `22222222-2222-4222-8222-222222222222`
- Agent user ID: `33333333-3333-4333-8333-333333333333`

Sign in with the user ID and the password you supplied in `.env`. Customers can register through the frontend at `http://localhost:5173/register`; no customer account is hard-coded.

Typical manual workflows:

- **Customer:** register/sign in, view wallet and history, top up, inquire, pay a bill, and request a refund of a completed payment.
- **Agent:** pay on behalf of a customer and earn commission when the payment completes.
- **Support:** search payments by reference, inspect history, review refund requests, block/unblock accounts, and resolve reconciliation discrepancies.
- **Admin:** manage billers/services/fee rules/limits, review daily totals and audits, and inspect/import reconciliation reports.

The developer helper `tools/setup-demo.ps1` is not a clean-clone installer; it requires the .NET SDK and access to the local database. To explicitly reset only the three fixed demo staff/agent passwords in Development (without touching customers or financial data), use your configured `.env` values and run:

```powershell
.\tools\setup-demo.ps1 -ResetDemoPasswords
```

## 8. Build, tests, and coverage

Local .NET workflow:

```powershell
dotnet restore PayLink.sln
dotnet format PayLink.sln --verify-no-changes --no-restore
dotnet build PayLink.sln -c Release --no-restore
dotnet test PayLink.sln -c Release --no-build
```

The two xUnit projects are `tests/PayLink.Tests` and `tests/PayLink.Person1.Api.Tests`. Infrastructure-dependent tests are opt-in and are skipped when their settings are absent; **a skipped test is not a pass**. SQL Server integration tests require `PAYLINK_TEST_SQLSERVER` pointing to a disposable SQL Server where the test identity can create and drop uniquely named test databases. Docker provider tests require `PAYLINK_PROVIDER_INTEGRATION_TESTS=1`, the running API and three mocks, `PAYLINK_ELECTROCO_SIGNING_SECRET` (or `ELECTROCO_SIGNING_SECRET`), and any URL overrides from the test configuration. The live RabbitMQ test requires `PAYLINK_RABBITMQ_INTEGRATION_TESTS=true`, `RABBITMQ_HOST`, `RABBITMQ_PORT`, `RABBITMQ_USER`, and `RABBITMQ_PASSWORD`. Never point integration tests at development or production data you want to keep.

Historical evidence (not re-run during the documentation update) is recorded in:

- [Hard-case and infrastructure results](docs/reports/paylink-hard-case-infrastructure-results.md)
- [Domain coverage report](docs/reports/paylink-domain-coverage.md)
- [Load-test report](docs/reports/paylink-load-test.md)

The latest tracked historical results file (updated 17 December 2026) records **680 passed, 0 failed, 0 skipped** (`PayLink.Tests` 617 + `PayLink.Person1.Api.Tests` 63) against SQL Server, RabbitMQ, the API, and the Docker mocks, plus 4/4 isolated E2E HTTP checks for HC1/HC2/HC3/HC6. Raw TRX/E2E artifacts are not tracked and the run was not repeated; an older report's 676 total is not used. The merged **domain-only** coverage scope (`PayLink.Api.Modules.*.Domain.*`) is **85.96% line (251/292)**, **81.20% branch (108/133)**, and **87.0% method (74/85)**; this is not total-solution coverage. CI collects both projects' Cobertura reports, merges overlapping lines with ReportGenerator, and fails below **70% line**.

## 9. Performance and known limitations

- **NFR-02 performance target not met under the strict predicate:** the historical post-fix benchmark completed 6,000/6,000 payments in 60.19 s (99.68/s overall) with zero recorded errors, timeouts, SQL deadlocks, negative balances, or ledger mismatches. However, the harness returned `targetAchieved = false` (exit code 2): cold-start second 0 had fewer than 100 completions, only 5,972 finished inside `[0, 60s)` (99.53/s), and 28 tail completions finished at +0.19 s. The Brief's **100 payments/second sustained for 60 seconds** target is therefore not claimed as achieved. Raw artifacts are untracked and the benchmark was not re-run; see the [load-test report](docs/reports/paylink-load-test.md).
- **Payment crash recovery:** `PaymentProcessingService.cs` commits the payment/idempotency key before pipeline execution, but replay repairs only terminal `Completed`/`Failed` outcomes. `PaymentRetryWorker.cs` scans only due retry attempts and commissions, so a crash-interrupted `Initiated` or `FundsHeld` payment has no automatic background recovery path.
- **Timeout configuration:** `PaymentsOptions.BillerTimeoutSeconds` is configurable (default 10 s), but `ElectroCoAdapter`, `AquaCoAdapter`, and `TopUpNetAdapter` each hard-code a 10-second `PaymentTimeout`. Configured values above 10 seconds are capped by the adapters; lower values can cancel earlier through pipeline cancellation.
- **Reconciliation queue retry risk:** `RabbitMqReconciliationQueue.cs` uses `BasicNack(..., requeue: true)` on handler exceptions without a bounded reconciliation consumer retry or reconciliation dead-letter queue, allowing repeated redelivery of a poison message. Bounded per-biller job retries exist inside the reconciliation job service.
- **Local development configuration values:** tracked `appsettings.json` and `appsettings.Development.json` contain a developer-machine SQL connection string and local development signing/callback values. No production secrets were observed; treat those values as non-production and rotate/remove them if repository exposure matters.
- **Not production-ready:** the Compose stack uses mock billers, simulated notification senders, filesystem settlement input, and development/demo configuration. CI/deployment workflows are present in source but their live execution, self-hosted runner setup, and rollback were not verified by the documentation update. See the [final project report](docs/reports/final-project-report.md) for the complete gap and compliance matrix.

## 10. CI/CD and deployment

`.github/workflows/ci.yml` restores, verifies formatting, builds Release, starts the Compose stack with CI-only test values, waits for API/mock health, runs both test projects and separately gated provider/RabbitMQ/SQL Server suites, fails if required TRX outputs are missing/empty/skipped/failed, collects and merges domain coverage, enforces the 70% line threshold, uploads coverage, and stops the stack.

`.github/workflows/deploy.yml` is configured to run after a successful CI run caused by a push to `main` on a self-hosted Windows runner with labels `self-hosted, windows, x64, paylink-deploy`. Its script validates that the commit is still current on `main`, requires an external `PAYLINK_DEPLOY_ENV_FILE` outside the checkout, deploys commit-tagged Compose images, and checks SQL Server, RabbitMQ, API `/health`, and all three mock `/health` endpoints. On failure it restores the previous image tag and Compose snapshot; it does **not** roll back database migrations or named volumes, and a first deployment has no previous rollback target. Live GitHub Actions, deployment, rollback, and branch-protection status were not verified locally. See [CI notes](docs/ci.md) and the [deployment comparison](docs/deployment-comparison.md).

## 11. Documentation map

- **[Final Project Report — PDF (primary deliverable)](docs/reports/final-project-report.pdf)**
- [Final Project Report — editable Markdown source](docs/reports/final-project-report.md)
- [Requirements](docs/requirements.md)
- [Design diagrams](docs/design/useCase.md)
- [Design pattern catalogue](docs/design%20patterns/architecture-patterns.md)
- [Architecture decision records](docs/adr/2-architecture-style.md) (ADR 0001–0004 in `docs/adr/`)
- [Prompt log](docs/prompt-log.md)
- [Hard-case and infrastructure results](docs/reports/paylink-hard-case-infrastructure-results.md)
- [Domain coverage report](docs/reports/paylink-domain-coverage.md)
- [Load-test report](docs/reports/paylink-load-test.md)
- [ElectroCo API v2 change report](docs/reports/electroco-api-v2-change-report.md)
- [CI notes](docs/ci.md)
- [Deployment comparison](docs/deployment-comparison.md)
- [Phase-1 report (PDF)](docs/reports/phase-1-report.pdf)

## 12. Repository structure

```text
.github/workflows/       CI and self-hosted local Compose deployment workflows
.github/scripts/         Deployment and rollback script
docs/                    Requirements, design, ADRs, pattern notes, reports (including final PDF)
frontend/                React + TypeScript + Vite UI (outside Compose; started with npm)
mocks/                   ElectroCo, AquaCo, and TopUpNet HTTP mock services
src/PayLink.Api/         ASP.NET Core Layered Modular Monolith API
tests/                   Two xUnit test projects
tools/PayLink.DemoSetup/ Development-only idempotent demo initializer
tools/PayLink.LoadTest/  Load-test harness
tools/setup-demo.ps1     Developer demo/account password reset helper
docker-compose.yml       SQL Server, RabbitMQ, demo-init, API, and three mock billers
PayLink.sln              .NET solution
```

## 13. Troubleshooting

- **Compose reports a missing variable:** supply the required values in the local `.env` (see §6); Compose interpolation errors are intentional for secrets. Do not commit `.env`.
- **API stays unhealthy:** inspect `docker compose ps` and `docker compose logs api db demo-init rabbitmq`. `/health` checks SQL Server only; confirm the `db` container is healthy.
- **Demo staff/agent accounts are missing:** set the desired `PAYLINK_DEMO_*_PASSWORD` values in `.env` and re-run `docker compose up -d --wait`; use `.\tools\setup-demo.ps1 -ResetDemoPasswords` only if you need to reset those fixed demo accounts in Development.
- **OpenAPI is unavailable:** confirm `ASPNETCORE_ENVIRONMENT=Development`; it is intentionally unavailable in Production.
- **Integration tests are skipped:** set the relevant `PAYLINK_TEST_SQLSERVER`, `PAYLINK_PROVIDER_INTEGRATION_TESTS`, or `PAYLINK_RABBITMQ_INTEGRATION_TESTS` settings and start the isolated required services. A skipped test is not a pass.
- **A port is in use:** stop the conflicting process or adjust only a local mapping; do not terminate unrelated processes.
- **Frontend cannot start:** run `npm ci` inside `frontend` and use a Node.js 20+ runtime. The frontend is not part of Docker Compose.
