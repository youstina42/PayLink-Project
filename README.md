# PayLink

PayLink is a .NET 9 bill-payment and digital-wallet backend built for the
Advanced Software Engineering year-work project. Customers and agents can
inquire about bills and pay through configured biller adapters. SQL Server is
the durable source for users, wallet ledger movements, payments, audit records,
and notification/reconciliation work. RabbitMQ carries notification wake-ups.

The selected architecture is a **Layered Modular Monolith**: modules share one
ASP.NET Core host and database, communicate through application contracts, and
are not independently deployed microservices. See
[`docs/adr/0002-layered-modular-monolith.md`](docs/adr/0002-layered-modular-monolith.md).

## What is implemented

- Accounts, JWT authentication, ledger-derived wallet balances, top-ups, account controls, and refund management.
- Biller catalog and ElectroCo v2, AquaCo XML, and TopUpNet callback integrations, with Docker mocks.
- Bill inquiries, idempotent wallet payments, payment history, unknown-outcome retries, and fraud checks.
- Configurable fixed, percentage, tiered, and promotional fees; auditable agent commissions.
- Durable asynchronous notifications through SQL-backed work records and RabbitMQ.
- Settlement-file reconciliation, discrepancy review, and daily payment totals.

The SMS, email, and push sender adapters simulate delivery. Reconciliation's
scheduled settlement source is filesystem-based. NetCo batch processing and
live notification providers are not implemented. See the
[FR-1–FR-28 compliance matrix](docs/reports/fr-1-to-fr-28-compliance-matrix.md)
for evidence and remaining limitations.

## Requirements and design

The checked-in requirements are in [`docs/requirements.md`](docs/requirements.md).
Some priorities present in the original assignment are not present in the
tracked requirements file; the compliance matrix records only priorities
supported by repository evidence and does not infer missing ones.

Useful architecture and API documents:

- [Production endpoint inventory](docs/api-endpoint-inventory.md)
- [Detailed payment API contract](docs/payment-api-reference.md)
- [Payment lifecycle and idempotency](docs/payment-processing.md)
- [Accounts and wallet](docs/accounts-and-wallet.md)
- [Fees and commissions](docs/fees-and-commissions.md)
- [Notifications and reconciliation](docs/notifications-and-reconciliation.md)
- [Deployment](docs/deployment.md)
- [CI workflow](docs/ci.md)

OpenAPI is generated at `GET /openapi/v1.json` in Development only; no
Swagger UI is configured. The simulated-card endpoint is also Development /
Testing-only and is not a real payment-card integration.

## Prerequisites

- Git
- .NET 9 SDK
- Docker Desktop with Docker Compose v2
- PowerShell

Clone the repository and enter its root:

```powershell
git clone https://github.com/youstina42/PayLink-Project.git
Set-Location .\PayLink-Project
```

### One-time local environment configuration

Create `.env` only if one does not already exist. Do not overwrite another
developer's local configuration:

```powershell
if (-not (Test-Path .env)) { Copy-Item .env.example .env }
```

Set unique local-only values for `MSSQL_SA_PASSWORD`, `RABBITMQ_PASSWORD`,
`JWT_SIGNING_KEY`, `TOPUPNET_CALLBACK_SECRET`, and `ELECTROCO_SIGNING_SECRET`.
Use a cryptographically secure random value of at least 32 bytes for signing
keys/secrets; keep `.env` out of Git and do not paste it into tickets or logs.
For example, generate one value in PowerShell:

```powershell
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
$bytes = New-Object byte[] 32
$rng.GetBytes($bytes)
[Convert]::ToBase64String($bytes)
$rng.Dispose()
```

`docker-compose.yml` requires the environment variables above. Do not use CI,
sample, or predictable values outside local testing. The repository does not
provide a demo-data seeder; register test users and configure catalog records
through the documented authenticated APIs or an isolated test fixture.

## Start the complete local stack

After prerequisites and `.env` are prepared, the reproducible startup is these
two commands:

```powershell
docker compose build
docker compose up --detach
```

Compose starts SQL Server, RabbitMQ, the API, and ElectroCo/AquaCo/TopUpNet
mocks. The API applies EF Core migrations at startup. Compose publishes service
ports only on loopback; do not expose SQL Server, RabbitMQ, or mock ports to the
internet.

Check API/database health:

```powershell
Invoke-RestMethod http://localhost:8080/health
```

Development OpenAPI JSON is at
[`http://localhost:8080/openapi/v1.json`](http://localhost:8080/openapi/v1.json).
`GET /health` checks the API's SQL Server connection; it is not a provider or
RabbitMQ end-to-end health assertion.

### Safe shutdown

Stop containers without deleting data:

```powershell
docker compose stop
```

`docker compose down` removes containers and the Compose network but retains
named SQL Server and RabbitMQ volumes. Never use `docker compose down --volumes`
or `docker volume prune` for this project unless a separately approved,
specific data-disposal procedure is in place.

## Build and tests

```powershell
dotnet restore PayLink.sln
dotnet format PayLink.sln --verify-no-changes --no-restore
dotnet build PayLink.sln -c Release --no-restore
dotnet test PayLink.sln -c Release --no-build
```

The two xUnit projects are `tests/PayLink.Tests` and
`tests/PayLink.Person1.Api.Tests`. SQL Server tests require
`PAYLINK_TEST_SQLSERVER` to point to a disposable SQL Server instance where
the test identity may create and drop uniquely named test databases. Provider
tests require `PAYLINK_PROVIDER_INTEGRATION_TESTS=1` and the three mocks/API to
be running. The live RabbitMQ test requires
`PAYLINK_RABBITMQ_INTEGRATION_TESTS=true` and RabbitMQ connection variables.
Without these opt-ins, xUnit marks the corresponding tests skipped; the CI
workflow now separately runs and validates non-empty, zero-skip result files
for those required suites. Do not point integration tests at a development or
production database.

## Coverage

CI measures the union of domain lines instrumented by both test projects,
merges Cobertura with ReportGenerator, and fails below 70% line coverage. The
reported historical measurement is 85.9% (251/292 lines) and 81.2% (108/133
branches); it is not a measurement from the current documentation-only audit.
Use [`docs/reports/paylink-domain-coverage.md`](docs/reports/paylink-domain-coverage.md)
for the exact reproduction commands and scope.

## Performance harness

The actual HTTP load harness is in `tools/PayLink.LoadTest`. It requires
isolated test data, pre-funded test accounts through approved audited flows,
and unique idempotency keys; it never writes wallet balances directly. The
100 payments/second for 60 seconds target has not been measured. Safe setup,
the exact reproduction command, and result fields are documented in
[`docs/reports/paylink-load-test.md`](docs/reports/paylink-load-test.md).

## CI and deployment

`.github/workflows/ci.yml` runs formatting, Release build, both test projects,
SQL Server, Docker provider, and live RabbitMQ tests, merges domain coverage,
and builds the Compose images. After successful CI for a push to `main`,
`.github/workflows/deploy.yml` uses a Windows self-hosted runner on the team's
laptop to build and deploy the complete Compose stack, then checks SQL Server,
RabbitMQ, all mock containers, and the API health endpoint. A failed
deployment attempts to restore the previous tagged application and mock
images; it does not roll back database migrations or delete persistent
volumes. The pipeline has not yet been verified on the deployment laptop. See
[`docs/ci.md`](docs/ci.md) and [`docs/deployment.md`](docs/deployment.md).

The project has no approved production cloud SKU/region, public biller
credentials, live notification-provider credentials, or external settlement
connector. The mock-backed Compose stack is for development and demonstrations,
not real financial processing.

## Troubleshooting

- **Compose says a required variable is missing:** create/complete `.env` from
  `.env.example`; do not edit the existing file blindly or commit it.
- **API stays unhealthy:** inspect `docker compose ps` and
  `docker compose logs api db`; migrations run at API startup. Preserve the
  named volumes and address the reported error rather than resetting data.
- **A port is already in use:** stop only the identified process or change a
  documented local port mapping; do not kill processes by name.
- **OpenAPI is unavailable:** confirm the API is running in Development and
  request `/openapi/v1.json`; production intentionally does not expose it.
- **Infrastructure tests are skipped:** set the specific opt-in variables
  and start the required isolated services; a skipped test is not a pass.
- **No initial fee rules or catalog data:** the repository has no seed command.
  Add active biller/service data and fee rules through authorized, isolated
  setup; do not invent persisted service IDs.

## Repository layout

```text
PayLink-Project/
├── .github/workflows/       CI and local Compose deployment
├── docs/                    Requirements, API, architecture, test, and ops docs
├── mocks/                   ElectroCo, AquaCo, and TopUpNet HTTP mocks
├── src/PayLink.Api/         Layered modular ASP.NET Core API
├── tests/                   Two xUnit test projects
├── tools/PayLink.LoadTest/  Safe production-route load harness
├── docker-compose.yml
└── PayLink.sln
```
