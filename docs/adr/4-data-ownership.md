# ADR 0004: Module Data Ownership

- **Status:** Accepted — logical ownership within the current shared database
- **Date:** 2026-12-17
- **Decision owners:** PayLink project team
- **Scope:** SQL Server data responsibilities across PayLink business modules

## Context

PayLink currently uses one SQL Server database (`PayLinkDB`) and one Entity Framework Core context (`PayLinkDbContext`) for the backend. The context maps entities from multiple business modules into the same schema. This makes a database-per-module decision inaccurate for the current implementation.

The project still needs explicit ownership rules so that a module's business data is changed through the module responsible for it. These rules are logical boundaries in the current modular monolith; they are not enforced by separate databases, database users, schemas, or independent persistence assemblies.

## Options considered

### Option A — One shared database and unrestricted shared access

All modules can read and write any mapped entity through the shared `PayLinkDbContext`.

**Advantages**
- Simple configuration and deployment.
- Straightforward foreign keys and transactions across related financial records.
- No cross-database coordination.

**Trade-offs**
- Any module can accidentally bypass another module's business rules.
- Schema changes can affect many modules.
- Ownership becomes unclear and cross-module coupling increases.

### Option B — Separate database per module

Each business module owns a separate database and exposes data through APIs or messages.

**Advantages**
- Stronger data isolation and independent schema evolution.
- Clear technical enforcement of ownership.
- Services can be deployed and scaled independently.

**Trade-offs**
- Requires distributed communication and cross-database consistency.
- Financial operations involving Payments, Wallets, Ledger, and Commissions would become more complex.
- Adds operational and deployment overhead not present in the current project.

### Option C — Shared database with logical module ownership (selected)

Keep the existing SQL Server database and `PayLinkDbContext`, but assign each group of tables to one owning module. Other modules should use the owning module's application interface for state changes. Cross-module reads that still use the shared context are documented as current coupling and should be reduced over time.

**Advantages**
- Matches the implementation that is actually present.
- Preserves local transactions and foreign-key relationships needed by financial operations.
- Provides explicit ownership guidance without claiming nonexistent database isolation.

**Trade-offs**
- Ownership depends on code review, conventions, and tests rather than separate database credentials.
- Shared-context reads remain a coupling point.
- A future move to separate databases will require explicit contracts and data migration.

## Decision

Choose **Option C: Shared database with logical module ownership**.

`PayLinkDbContext` remains the persistence context for the current application. Each module is the authoritative owner of its business state and business rules. Other modules must not directly perform writes to another module's tables. Cross-module state changes go through the owning module's application interface.

## Logical ownership map

| Owning module | Primary data / tables | Ownership responsibility |
|---|---|---|
| Authentication | `USERS` and authentication-related persisted identity data | User identity records and authentication-related account access. `CUSTOMERS` and `AGENTS` are profile/role extensions used by the account and business modules; identity verification must use persisted user records. |
| Accounts and Wallets | `ACCOUNTS`, `ACCOUNT_BLOCKS`, `WALLETS`, `LEDGER_ENTRIES`, `FUNDS_HOLDS`, `TOP_UPS` | Account access, wallet state, ledger postings, funds holds, and top-up financial records. |
| Biller Catalog | `BILLERS`, `BILLER_SERVICES`, `REQUIRED_FIELDS` | Biller and service catalog definitions and required bill-inquiry fields. |
| Biller Integration | Provider-specific adapter configuration and external integration behavior; no independent provider database is present | Protocol and provider communication. Provider responses are translated through adapter contracts; PayLink financial records remain owned by the relevant business modules. |
| Fees and Commissions | `FEE_RULES`, `PROMOTIONS`, `AGENT_COMMISSIONS` | Fee rules, promotions, fee calculation behavior, and agent commission records/processing. |
| Payments | `PAYMENTS`, `IDEMPOTENCY_KEYS`, `PAYMENT_HISTORY_EVENTS`, `RETRY_ATTEMPTS`, `CALLBACKS`, `REFUND_REQUESTS` | Payment lifecycle, idempotency, payment history, retry state, callback processing, and payment/refund state transitions. |
| Notifications | `NOTIFICATIONS` | Notification content/status, channel, delivery attempts, retry scheduling, and worker claim state. Payment-history events are observed as source events; Notifications does not own payment state. |
| Reconciliation | `SETTLEMENT_FILES`, `SETTLEMENT_ROWS`, `RECONCILIATION_REPORTS`, `RECONCILIATION_DIFFERENCES`, `RECONCILIATION_JOB_RUNS` | Imported settlement evidence, report/discrepancy records, manual resolution audit context, and scheduled reconciliation job state. Reconciliation does not own payment or wallet state. |
| Reports | No separate report-owned financial source tables are established by the inspected context mapping | Report/query services read data owned by the business modules and must not become an alternate writer for financial records. |

`AUDIT_LOG_ENTRIES` is a cross-cutting audit record set. The module performing an audited operation is responsible for writing the corresponding audit entry in the same transaction as that operation where the implementation requires atomicity. The audit table is not a reason to move ownership of the underlying business entity.

The table map reflects the entity-to-table mappings in `PayLinkDbContext` and the module services inspected in this archive. Some entity relationships cross module boundaries by foreign key. The map describes logical ownership, not separate schemas or database permissions.

## Rules for cross-module data access

1. **Writes stay with the owner.** A module must not directly update another module's aggregate/table to bypass its validation, concurrency, audit, or transaction rules.
2. **Use application interfaces for cross-module state changes.** Reconciliation uses `IPaymentReconciliationSettlementService` to request a financial outcome from Payments. It does not write `PAYMENTS`, `WALLETS`, `FUNDS_HOLDS`, or `LEDGER_ENTRIES` itself.
3. **Events are facts, not commands to mutate another module's database.** Notifications observes committed `PAYMENT_HISTORY_EVENTS` and owns its resulting `NOTIFICATIONS` rows. It does not change payment state.
4. **Keep source-of-truth ownership clear.** A settlement CSV row is reconciliation evidence, not authority to directly set a payment state. Payments validates definitive provider status before applying a financial transition.
5. **Document read coupling.** Reconciliation currently reads payment, biller, and persisted actor data through the shared `PayLinkDbContext`. This is a known limitation. Such reads must remain read-only and must not become cross-module writes.
6. **Audit with the operation.** Where a business action requires an audit record, the owning service writes the audit record as part of the relevant transaction.

## Consequences

- The ADR accurately describes the current single-database implementation while establishing rules for future module separation.
- Financial consistency remains achievable within the existing database transaction boundary.
- Module ownership is a design rule rather than a database-enforced security boundary.
- Future extraction into separate services/databases should begin with stable application contracts and explicit read models, then migrate one ownership area at a time.
- The current shared `PayLinkDbContext` and cross-module read queries remain technical debt to manage, not evidence that every module owns every table.

## Evidence in the repository

- `src/PayLink.Api/Data/PayLinkDbContext.cs` — all mapped `DbSet` entities and SQL table names.
- `src/PayLink.Api/Modules/Payments/Application/Services/PaymentReconciliationSettlementService.cs`
- `src/PayLink.Api/Modules/Notifications/Application/Services/PaymentNotificationObserver.cs`
- `src/PayLink.Api/Modules/Reconciliation/Application/Services/ReconciliationService.cs`
- `docs/notifications-and-reconciliation.md`
