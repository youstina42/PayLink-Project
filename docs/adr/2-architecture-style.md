# ADR 0002: Overall Architecture Style

- **Status:** Accepted
- **Date:** 2026-12-17
- **Decision owners:** PayLink project team
- **Scope:** Backend architecture in `src/PayLink.Api`

## Context

PayLink contains business capabilities for authentication, accounts and wallets, biller catalog and integration, fees and commissions, payments, notifications, reconciliation, and reports. The backend is implemented as one ASP.NET Core application (`PayLink.Api`) on .NET 9. Within that host, business capabilities are organized into modules and each module uses layers such as Application, Domain, Infrastructure, and Presentation where applicable.

The system handles financial state changes. Payment processing must coordinate wallet holds, ledger entries, payment state, idempotency, and audit records safely. The project also needs to evolve Notifications and Reconciliation without making notification-provider or broker availability part of the payment transaction.

## Options considered

### Option A — Layered Modular Monolith (selected)

Organize the backend as one deployable application, split into business modules. Keep presentation, application, domain, and infrastructure responsibilities separated. Modules collaborate through application interfaces and selected persisted events/queues. The modules currently share the `PayLinkDbContext` and SQL Server database.

**Advantages**
- Keeps payment and wallet operations within one application and database transaction boundary where required.
- Provides clear business-module organization without the operational overhead of independently deployed services.
- Allows infrastructure details such as RabbitMQ, SQL Server, and biller adapters to sit behind interfaces.
- Supports focused unit and integration tests for module services and their boundaries.

**Trade-offs**
- Modules share one deployment and application composition root.
- A shared `PayLinkDbContext` and database create read/schema coupling; logical ownership is not the same as database-enforced isolation.
- A failure or resource bottleneck in the host can affect multiple modules.

### Option B — Microservices

Deploy each major business capability as an independently running service, potentially with its own database and deployment pipeline.

**Advantages**
- Independent deployment and scaling.
- Stronger runtime and data isolation when each service owns its own database.
- Teams can evolve services with less coordinated release work.

**Trade-offs**
- Requires network contracts, distributed tracing, service discovery/configuration, and more operational infrastructure.
- Financial workflows spanning Payments, Accounts/Wallets, and Fees/Commissions would need carefully designed distributed consistency and failure handling.
- Adds distributed transaction and eventual-consistency concerns that are not justified by the current project scale or implementation.

### Option C — Single-layered application without business modules

Keep one application and separate only by technical layers, with business features sharing broad application and persistence areas.

**Advantages**
- Simple initial project structure and deployment.
- Fewer module boundaries to design.

**Trade-offs**
- Business responsibilities become harder to locate and change independently.
- Cross-feature dependencies can grow implicitly.
- Harder to state and test ownership of payment, notification, and reconciliation behavior.

## Decision

Choose **Option A: Layered Modular Monolith**.

The backend remains one ASP.NET Core API host. Business capabilities are organized under `src/PayLink.Api/Modules/`. Modules use their own application services and interfaces, domain types, infrastructure adapters, and presentation endpoints as appropriate. `Program.cs` is the composition root that registers module services and hosted workers.

Notifications and Reconciliation remain modules in the same host, not independently deployed microservices. Their asynchronous/background work is implemented through hosted workers and RabbitMQ where applicable. This is an evolution of module communication, not a conversion to microservices.

## Consequences

- The project can maintain clear business boundaries while preserving local calls and SQL transactions for core financial operations.
- New code should depend on another module through its application interface rather than directly changing that module's state.
- Shared persistence remains a known limitation. The team should avoid treating the shared `PayLinkDbContext` as permission for arbitrary cross-module writes.
- Independent service deployment and database-per-service are future architectural options, not current capabilities.

## One-page quality analysis: Performance, Availability, and Modifiability

This analysis describes the implemented architecture and repository evidence. It is not a load-test result, uptime certification, or production SLA.

### Performance

The application uses asynchronous database, HTTP-provider, and RabbitMQ operations. Payment provider I/O is performed outside the financial database transaction. Notification workers claim persisted work using conditional SQL updates and perform provider calls outside the claim transaction. RabbitMQ connections/channels are reused for notification messaging. Database constraints, idempotency keys, and atomic claims protect concurrent processing.

These mechanisms support safe concurrency, but they do not prove a throughput figure. The project requirement's target of 100 payments per second for 60 seconds has not been demonstrated by a reproducible benchmark in the repository. SQL Server locking, shared-host resource contention, and external biller latency may limit throughput. A representative load test with realistic provider delays, data volumes, and multiple workers is still required.

### Availability

SQL Server stores payment state, idempotency records, payment history, notification work, and reconciliation job/report state. Notifications persist notification rows before publishing their IDs to RabbitMQ. If RabbitMQ is unavailable, SQL polling can recover pending notifications; expired worker leases can be reclaimed. RabbitMQ consumer retries and a notification dead-letter exchange/queue handle poison or exhausted broker deliveries. Reconciliation uses durable job rows and leases, bounded job retries, and per-biller failure isolation. Interrupted imports can resume from an unprocessed report.

These are recovery mechanisms, not proof of high availability. The API and hosted workers share one deployment; SQL Server and RabbitMQ are runtime dependencies. The repository does not establish multi-region failover, an uptime SLO, or production-provider SLAs. Notification delivery is at-least-once where external providers do not guarantee idempotency, so a narrow duplicate-send window remains if a provider accepts a message and the worker crashes before persisting success.

### Modifiability

The module/layer structure separates business rules from HTTP endpoints, persistence, message transport, and external biller adapters. Biller-specific protocols are behind adapter interfaces; fee calculations use strategies; payment fraud checks use an ordered chain. Notifications observes committed payment-history events rather than being embedded in the payment provider call. Reconciliation delegates financial settlement through `IPaymentReconciliationSettlementService` in Payments.

The main limitation is that modules are not independent deployables: they share a host, `PayLinkDbContext`, and SQL Server schema. Some Reconciliation read paths still query shared payment, biller, and actor data through that context. Therefore, logical module boundaries improve organization and local changeability, but do not provide complete data or deployment isolation.

## Evidence in the repository

- `src/PayLink.Api/Program.cs` — module registration and hosted workers.
- `src/PayLink.Api/Modules/` — business module structure.
- `docs/architecture-quality-analysis.md` — detailed quality analysis and evidence limits.
- `docs/notifications-and-reconciliation.md` — implemented module behavior and known gaps.
- `docker-compose.yml` — local runtime topology.
