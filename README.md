
# PayLink

PayLink is a bill-payment and digital-wallet backend project developed as part of the Advanced Software Engineering year work project.

The ASP.NET Core API supports wallet-backed bill payments, biller integrations, payment tracking and retries, customer notifications, and settlement reconciliation. The implementation uses SQL Server for durable financial and workflow records, and RabbitMQ to wake the asynchronous notification worker.

---


## Project Objectives

PayLink is intended to:

- Allow customers to pay utility bills using their digital wallets.
- Support agents who make payments on behalf of customers.
- Record wallet movements through ledger entries.
- Prevent duplicate charges and negative wallet balances.
- Integrate with billers that use different communication protocols.
- Handle payment failures, timeouts, callbacks, and retries.
- Apply service fees and agent commissions according to the project rules.
- Provide notifications, audit records, and reconciliation reports.

## Main Stakeholders

| Stakeholder | Responsibility / Interest |
|---|---|
| Customers | Pay bills, manage their wallets, and view payment history. |
| Agents | Make payments on behalf of customers and handle cash top-ups. |
| Billers | Receive bill payments and provide payment or settlement results. |
| Admins | Manage billers, services, fees, and payment limits. |
| Support Employees | Search payments, manage account blocks, approve refunds, and review reconciliation differences. |
| PayLink Management | Monitor the service, revenue, fraud, and operational performance. |
| Regulators | Ensure safe and traceable handling of customer funds. |

## Requirements

The requirements documentation is available in [`docs/requirements.md`](docs/requirements.md).

It includes:

- Project summary and stakeholders.
- Functional requirements represented as user stories.
- Acceptance criteria written in Given / When / Then scenarios.
- Priorities (Must, Should, and Could).
- Measurable non-functional requirements.

The requirements cover the project modules, including Accounts and Wallet, Biller Catalog, Payment Processing, Biller Integration, Fees and Commissions, Notifications, Fraud Checks, and Reconciliation.

## Implemented modules

- **Authentication** — short-lived JWT tokens issued from user ID and password credentials.
- **Accounts and Wallet** — customer registration, wallets, ledger-backed balances, account controls, refunds, and wallet top-ups.
- **Biller Catalog and Integration** — biller/service configuration, provider adapters, callback handling, and local biller mocks.
- **Payment Processing** — idempotent payment execution, funds holds/capture/release, payment history, retries, and fraud checks.
- **Fees and Commissions** — fee quotes, fee rules, promotions, and commission records.
- **Notifications** — SMS, email, and push channel adapters, message templates, payment-event observation, RabbitMQ wake-ups, and retry/undelivered handling. Provider adapters are simulated.
- **Reconciliation** — manual CSV settlement import, reference/status/amount matching, persisted reports, and support review of differences.

## Design Documentation

The design source files are stored in [`docs/design/`](docs/design/). Diagrams are written in Mermaid so they can be reviewed and updated as the design develops.

Notifications and Reconciliation implementation details, API routes, and the
accepted event-processing ADR are documented in
[`docs/notifications-and-reconciliation.md`](docs/notifications-and-reconciliation.md)
and [`docs/adr/0001-notifications-and-reconciliation-event-processing.md`](docs/adr/0001-notifications-and-reconciliation-event-processing.md).

| Diagram | File |
|---|---|
| Use-case diagram | [`useCase.md`](docs/design/useCase.md) |
| Domain class diagram | [`ClassDiagram.md`](docs/design/ClassDiagram.md) |
| ER diagram | [`ER_Diagram.md`](docs/design/ER_Diagram.md) |
| Pay a bill sequence diagram | [`SequenceDiagram/PayBill.md`](docs/design/SequenceDiagram/PayBill.md) |
| Refund a failed payment sequence diagram | [`Refund_Sequence_Diagram.md`](docs/design/SequenceDiagram/Refund_Sequence_Diagram.md) |
| Payment state diagram | [`Payment_State_Diagram.md`](docs/design/Payment_State_Diagram.md) |

## Payment and API Documentation

- [Payment processing, lifecycle, and fraud checks](docs/payment-processing.md)
- [Payment-related API routes and OpenAPI scope](docs/payment-api-reference.md)
- [Accounts, Wallet, Fees, and Commissions API mappings](docs/person1-api.md)
- [Payment idempotency behavior](docs/payment-idempotency.md)

The payment service currently has no payment-creation HTTP route. The API
reference distinguishes routes mapped by the application host from module
mappings that are not registered there.


## Technology Stack

| Area | Technology |
|---|---|
| Backend | .NET 9 / ASP.NET Core |
| Language | C# |
| Database | Microsoft SQL Server 2022 |
| ORM | Entity Framework Core |
| Messaging | RabbitMQ |
| Authentication | JWT bearer |
| Containerization | Docker and Docker Compose |
| CI | GitHub Actions |
| Testing | xUnit |

The API applies EF Core migrations at startup. Customer notifications are processed asynchronously so delivery failures do not interrupt payment execution.

## Repository Structure

```text
PayLink-Project/
├── .github/
│   └── workflows/
│       ├── ci.yml
│       └── deploy.yml
├── docs/
│   ├── adr/
│   ├── design/
│   ├── deployment.md
│   ├── requirements.md
│   └── notifications-and-reconciliation.md
├── src/
│   └── PayLink.Api/
│       ├── Data/
│       ├── Migrations/
│       └── Modules/
│       ├── Program.cs
│       ├── Dockerfile
│       └── PayLink.Api.csproj
├── tests/
│   └── PayLink.Tests/
│   └── PayLink.Person1.Api.Tests/
├── docker-compose.yml
├── PayLink.sln
└── README.md
```

## API overview

The API is grouped by module. Important route families include:

- `POST /api/auth/token` — issue a JWT access token for active non-`System` accounts.
- `/api/accounts/*` — customer, account, and wallet operations.
- `/api/billers/*`, `/api/admin/billers`, and `/api/biller-callbacks/*` — active customer biller catalog, Admin-protected catalog management with audit logging, and provider callbacks.
- `/api/fees/*` and `/api/admin/fees/*` — fee quotes, rules, and promotions.
- `/api/notifications/*` — authenticated notification creation and status/list retrieval. Customers can access only their own notifications; support/admin roles can access customer records.
- `/api/reconciliation/*` — settlement import and report/difference review; requires an Admin, Support, or SupportEmployee token.
- `GET /health` — API and database health.

In Development, OpenAPI is available at `GET /openapi/v1.json`, and `Cors:AllowedOrigins` allows `http://localhost:5173` and `https://localhost:5173`. Production uses the real `PaymentBillerAdapter` by default (`Payments:UseSimulatedBillerAdapter` is Development/Testing opt-in only). See the module documentation for notification and reconciliation request formats.

## Docker Compose

Compose starts the API, SQL Server 2022, RabbitMQ, and the ElectroCo, AquaCo, and TopUpNet mock billers. SQL Server and RabbitMQ use persistent volumes; SQL Server, RabbitMQ, and the mocks expose local health endpoints/ports.

Copy `.env.example` to `.env`, replace every placeholder with local-only values, and keep `.env` untracked:

```powershell
Copy-Item .env.example .env
```

Set `JWT_SIGNING_KEY` to a private random value of at least 32 bytes. Never use the CI-only or example values outside local testing.

## Run Locally

### Prerequisites

- [Git](https://git-scm.com/)
- [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)
- [Docker Desktop](https://www.docker.com/products/docker-desktop/)

### Start the application

```powershell
docker compose up --build
```

After the containers are healthy, check:

```text
http://localhost:8080/health
```

The health endpoint returns JSON indicating API and database status. Stop the stack with `Ctrl+C`; remove containers with:

```powershell
docker compose down
```

The SQL Server and RabbitMQ data volumes are retained by this command.

## Tests and CI

Run the full solution tests locally:

```powershell
dotnet test PayLink.sln
```

The xUnit projects cover application/unit behavior, API contracts and authorization, payment workflows, notification retries, and reconciliation. SQL Server and Docker provider integration tests require their corresponding services.

GitHub Actions runs from `.github/workflows/ci.yml` on pushes and pull requests. It checks formatting, builds the solution, starts a temporary Compose environment, waits for service health, runs tests and provider/SQL integration checks, and enforces a **70% line-coverage threshold for domain classes**. That threshold is not an overall-application coverage target; the workflow uploads a coverage report artifact.

After a successful CI run for a push to `main`, `.github/workflows/deploy.yml` deploys that tested commit to the configured Linux Docker host over SSH, checks `/health`, and restores the previous release if deployment or health verification fails. See [`docs/deployment.md`](docs/deployment.md) for VM setup, required GitHub secrets, and operational limits.

The Compose stack includes simulated biller services for project development and demonstration; it is not configured to process real biller transactions. Compose-published ports bind to loopback, and the API should be exposed externally only through a separately configured HTTPS reverse proxy.


