# ADR 0003: Data Ownership and Transaction Boundaries

- **Status:** Accepted
- **Date:** 2026-12-16
- **Decision owners:** PayLink project team

## Context

PayLink's module code uses one SQL Server database, one EF Core
`PayLinkDbContext`, and centrally managed migrations. Some financial
operations intentionally span payments, wallets, holds, ledger entries, and
commissions. Notifications and reconciliation also need durable work state
and restart-safe recovery.

## Problem

The architecture needs explicit logical ownership and transaction rules so
modules do not bypass the Payments/Accounts financial boundary or treat
asynchronous state as authoritative when it is not. Current shared persistence
means logical ownership is not enforced by separate databases.

## Decision

Keep the shared SQL Server database and centrally managed `PayLinkDbContext`
for the current modular monolith. Treat each module as the logical owner of
its business records and access another module's financial behavior through
its application interface. Do not claim physical database isolation.

| Logical owner | Current records / responsibilities |
|---|---|
| Accounts and Wallet | `Customer`, `Agent` profile associations, `Account`, `Wallet`, `LedgerEntry`, `FundsHold`, `TopUp`, `RefundRequest`, `LimitRule`; shared identity/profile and wallet/ledger operations |
| Biller Catalog | `Biller`, `BillerService`, `RequiredField` |
| Payments | `Payment`, `IdempotencyKey`, `PaymentHistoryEvent`, `RetryAttempt`, provider `Callback`; lifecycle, references, event history, retry/callback orchestration |
| Fees and Commissions | `FeeRule`, `Promotion`, `AgentCommission`; historical payment fee values remain snapshots on `Payment` |
| Notifications | `Notification`; delivery attempts, channel status, leases, and retries |
| Reconciliation | `SettlementFile`, `SettlementRow`, `ReconciliationReport`, `ReconciliationDifference`, `ReconciliationJobRun` |
| Cross-cutting | `User` is the persisted actor/role record used by Authentication and authorization. `AuditLogEntry` is a shared audit record written by multiple modules. Ownership is intentionally shared at the current schema level. |

Migrations and the EF model remain centralized. Module code should prefer
interfaces and DTOs over direct cross-module entity mutation. Existing direct
read queries over the shared context are also a known coupling, not evidence
of separate storage ownership or a fully enforced module boundary. In
particular, Reconciliation reads payment, biller, and persisted-actor data
through the shared context; financial changes still go through the Payments
settlement interface.

## Transaction and concurrency rules

- **Payment lifecycle:** `PaymentExecutionPipeline` uses serializable
  transactions for critical payment/wallet work and the established
  `WALLETS -> PAYMENTS` lock order. Idempotency keys and database uniqueness
  constraints protect repeated requests; wallet holds, captures/releases,
  payment transitions, ledger entries, and history/audit writes are committed
  according to the existing pipeline boundaries.
- **Unknown settlement:** Reconciliation calls
  `IPaymentReconciliationSettlementService`; it does not write wallet balances
  or settle a payment solely from CSV claims or file absence. The Payments
  boundary performs the financially relevant transaction under its locking
  rules.
- **Reconciliation persistence:** Import/finalization operations use explicit
  read-committed SQL transactions, unique constraints for content/import
  identity, and row versions for concurrent difference decisions. Reports are
  created with `IsProcessed = false` and marked complete atomically with the
  final summary/discrepancies. Identical retries resume incomplete reports;
  completed duplicates remain no-ops. The migration backfills legacy reports
  from their persisted summary/difference evidence and leaves ambiguous reports
  eligible for recovery. Database transactions do not remain open during
  external provider status calls.
- **Notifications:** Payment history events are committed with their payment
  transition. The observer later stores notification rows; a unique
  event/channel constraint prevents duplicate notification creation.
  `NotificationService` claims a due notification through a conditional SQL
  update and performs provider I/O outside the database transaction. A
  persisted notification ID is sent as the idempotency key.
- **Background jobs:** Notification and reconciliation workers use durable SQL
  leases and bounded retry policies so another process can recover abandoned
  work. RabbitMQ is a notification delivery/wakeup mechanism, not the source
  of financial truth.

## Alternatives considered

1. **Separate database per module now:** Rejected because it would require
   distributed consistency or compensating flows for wallet holds, payment
   transitions, and commissions, increasing risk without an independent
   deployment requirement.
2. **One unowned shared schema:** Rejected because it leaves no clear
   responsibility for invariants, migrations, or cross-module writes.
3. **Full event sourcing for every module:** Rejected because the current
   system uses conventional current-state rows plus targeted payment history
   and durable job/outbox-like records; replacing all persistence is
   unnecessary for the assignment.

## Advantages

- Financially coupled writes retain a local SQL transaction and established
  locking discipline.
- Logical ownership identifies which module evolves each record family.
- Durable database records support replay detection, worker recovery, and
  auditability without making RabbitMQ authoritative.

## Disadvantages and trade-offs

- The shared context and foreign keys make physical data isolation impossible
  and permit cross-module coupling at compile time.
- Central migrations require coordinated releases and careful historical-data
  preflight.
- Logical ownership is not yet enforced for cross-module read projections;
  replacing shared-context reads with module-owned DTO/query contracts remains
  boundary-hardening work.
- Async notification delivery is at-least-once where downstream providers
  lack idempotency support.

## Consequences

- Preserve existing wallet/ledger rules and keep new financial changes behind
  Accounts/Payments services.
- Keep external I/O outside financial transactions; persist durable intent and
  recover through unique constraints, leases, and bounded retries.
- A future service extraction requires a separate ADR for data migration,
  ownership enforcement, event/outbox contracts, and consistency guarantees.
