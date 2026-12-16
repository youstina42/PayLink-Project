# ADR 0002: Layered Modular Monolith

- **Status:** Accepted
- **Date:** 2026-12-16
- **Decision owners:** PayLink project team

## Context

PayLink is a financial application whose payment lifecycle, wallet holds,
ledger, commissions, callbacks, notifications, and settlement matching must
remain consistent. The assignment selects Layered Architecture within a
Modular Monolith while requiring Notifications and Reconciliation to evolve
toward event-driven or service-based communication.

The implementation has one ASP.NET Core API host (`PayLink.Api`) and business
modules under `src/PayLink.Api/Modules/`. Modules contain layered
Application/Domain/Infrastructure/Presentation code where relevant. `Program.cs`
is the composition root. The host runs API routes and background workers
against one SQL Server database and a shared `PayLinkDbContext`.

## Problem

The design must allow provider, notification, and reconciliation concerns to
evolve independently without introducing deployment and distributed
transaction complexity that would put wallet correctness at risk.

## Decision

Keep one deployable application with explicit business modules and layered
responsibilities. Use in-process application interfaces for synchronous
cross-module financial operations. Use persisted payment-history events plus
`PaymentNotificationObserver` for asynchronous notification decisions; persist
notification rows before publishing RabbitMQ wake-up messages. Use RabbitMQ
for Notifications only. Keep Reconciliation as an application service plus
scheduled worker and settlement-file source; delegate financial outcomes to
the Payments service interface. Reconciliation currently reads some payment,
biller, and persisted-actor data through the shared context; this is a known
read-coupling limitation, not a claim of fully enforced module isolation.

The actual design is not a set of microservices and is not a fully
event-sourced system. Payment history is an append-only event record for audit
and notification observation; the `Payment` row remains the current state.

## Alternatives considered

1. **Layered monolith without module boundaries:** Rejected because shared
   service logic and provider details would be more likely to leak into
   payment orchestration, notifications, and reconciliation.
2. **Microservices for Notifications and Reconciliation:** Rejected for the
   current scope. It would add network failure modes, distributed identity and
   deployment concerns, and cross-service financial consistency requirements.
3. **Broker-only event-driven services:** Rejected because a broker outage
   between payment commit and publish could lose a customer event unless an
   outbox or equivalent durable store were added; it also does not replace the
   SQL payment system of record.

## Advantages

- One deployment and database transaction boundary preserve simple,
  auditable payment and wallet operations.
- Module contracts allow different internal evolution while sharing a host.
- Durable event rows, SQL polling, RabbitMQ, and worker leases provide
  recoverable asynchronous notifications.
- Reconciliation calls Payments through a narrow service interface for
  financial transitions and cannot mutate wallets directly.

## Disadvantages and trade-offs

- All modules share a process, release cadence, and central composition root.
- Module separation is partly conventional: the shared project and
  `PayLinkDbContext` do not enforce compile-time or database-level isolation.
- Some cross-module read projections still query the shared context directly;
  introducing module-owned read contracts is future boundary-hardening work.
- RabbitMQ improves asynchronous delivery but adds operations and still
  provides at-least-once, not universal exactly-once, external delivery.
- A worker failure or resource spike shares host capacity with HTTP traffic;
  no independent scaling boundary exists.

## Consequences

- New modules should preserve the existing folder/layer conventions and use
  explicit interfaces at cross-module boundaries.
- Do not add a microservice or new broker flow without a concrete requirement
  and an explicit consistency/recovery design.
- Any future extraction must define data ownership, event contracts,
  idempotency, retries, and migration from the shared database before changing
  deployment boundaries.
- Quality and evidence limits are summarized in
  [`architecture-quality-analysis.md`](../architecture-quality-analysis.md).
