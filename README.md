
# PayLink — Phase 1

PayLink is a bill-payment and digital-wallet backend project developed as part of the Advanced Software Engineering year work project.

The system is designed to allow customers to pay utility bills (electricity, water, mobile, and internet) from a digital wallet, either directly or through agents. The project focuses on reliable money handling, biller integration, payment tracking, and handling failures safely.

> **Current scope:** This repository documents and prepares the Phase 1 requirements, design, and DevOps foundation. The remaining design diagrams are still being worked on. The complete payment system and its business functionality are part of Phase 2.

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

## Design Documentation

The design source files are stored in [`docs/design/`](docs/design/). Diagrams are written in Mermaid so they can be reviewed and updated as the design develops.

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
| Containerization | Docker and Docker Compose |
| CI | GitHub Actions |
| Testing | xUnit |

The selected backend technology is .NET. The database and application are prepared to run locally using Docker Compose.

## Repository Structure

```text
PayLink-Project/
├── .github/
│   └── workflows/
│       └── ci.yml
├── docs/
│   ├── design/
│   │   ├── ClassDiagram.md
│   │   ├── ER_Diagram.md
│   │   ├── useCase.md
|   |   |── Payment_State_Diagram
│   │   └── SequenceDiagram/
│   │       └── PayBill.md
|   |       └── Refund_Sequence_Diagram.md
│   ├── reports/
│   │   └── phase-1-report.pdf
│   ├── requirements.md
│   └── prompt-log.md
├── src/
│   └── PayLink.Api/
│       ├── Data/
│       │   └── PayLinkDbContext.cs
│       ├── Program.cs
│       ├── Dockerfile
│       └── PayLink.Api.csproj
├── tests/
│   └── PayLink.Tests/
│       ├── MoneyTests.cs
│       └── PayLink.Tests.csproj
├── docker-compose.yml
├── PayLink.sln
└── README.md
```

## DevOps Foundation

### Docker Compose

The current Docker Compose configuration starts:

- **PayLink API** — ASP.NET Core application.
- **SQL Server** — database service with a health check.
- A persistent Docker volume for SQL Server data.

### GitHub Actions

The current workflow is located at `.github/workflows/ci.yml`. It runs on pushes and performs:

1. Checkout repository.
2. Set up .NET 9.
3. Restore dependencies.
4. Check code formatting using `dotnet format`.
5. Build the solution.
6. Run the automated tests.

This is the Phase 1 CI foundation. Additional pipeline capabilities required for the final phase will be added as the project develops.

## Run Locally

### Prerequisites

- [Git](https://git-scm.com/)
- [Docker Desktop](https://www.docker.com/products/docker-desktop/)

### Start the application and database

```bash
git clone https://github.com/youstina42/PayLink-Project.git
cd PayLink-Project
docker compose up --build
```

After the containers start, open:

```text
http://localhost:8080/health
```

The expected response is:

```text
PayLink is running
```

To stop the containers, press `Ctrl + C`. To stop and remove the containers created by Compose, run:

```bash
docker compose down
```

The SQL Server data is stored in the `sqlserver_data` Docker volume and is not removed by the command above.

## Current Phase 1 Status

Phase 1 focuses on requirements, design, and the DevOps foundation. The current repository contains:

- Requirements documentation.
- Initial Mermaid design diagrams.
- A .NET 9 ASP.NET Core application skeleton.
- SQL Server configuration through Entity Framework Core.
- A Dockerfile and Docker Compose configuration.
- A GitHub Actions workflow for formatting, building, and testing.
- An xUnit test project.
- A Phase 1 report PDF.
- A prompt-log template.


The current API is a starting skeleton; the full PayLink payment and wallet functionality is not yet implemented in this phase.


