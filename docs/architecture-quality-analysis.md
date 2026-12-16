# Architecture Quality Analysis

**Scope:** Current PayLink backend, a Layered Modular Monolith hosted by
`PayLink.Api`. This is a code-and-test evidence review, not a load test or
availability certification.

## Performance

The design uses asynchronous HTTP, provider, database, and RabbitMQ operations.
The Payments pipeline applies database-side wallet/ledger work and performs
provider I/O outside financial transactions; Notifications likewise claim a
SQL lease, call the sender outside a database transaction, then persist the
result. RabbitMQ connections/channels are reused. Daily report counts, sums,
and biller grouping execute through EF/SQL queries.

Payment and notification concurrency use database locking/conditional updates,
unique constraints, and durable leases rather than relying solely on
single-process locks. These safeguards protect correctness under concurrency;
they are not throughput measurements. The original NFR-02 target is 100
payments per second sustained for one minute against mock billers. No
reproducible benchmark result or latency distribution was found in the
repository. Therefore no throughput, latency, or capacity claim is made.

**Trade-off:** SQL Server serialization/locking and external biller latency
bound throughput. Benchmarking with representative data, provider latency,
and multiple worker/API instances is still required to evaluate the NFR.

## Availability and recovery

Payment state, idempotency keys, wallet/ledger records, and ordered
`PaymentHistoryEvent` rows persist in SQL Server. Notification rows are
persisted before RabbitMQ publication; the notification worker polls SQL when
RabbitMQ is unavailable, reconnects to the broker, and reclaims expired
processing leases. Transient delivery failures receive one initial attempt
plus three configured retries; exhausted records become `UNDELIVERED`.

Reconciliation uses durable per-biller/date job rows and leases. It retries
boundedly, records missing files, isolates a biller's failure from other
billers, and can reclaim expired `RUNNING` jobs. Identical settlement imports
are protected by content hashes and unique indexes; corrected content creates
a later revision. A persisted report-completion marker lets a retry resume an
import interrupted after the file/report claim; the final summary and
discrepancies commit atomically with that marker. Unknown payments remain held
unless the payment-status adapter provides a definitive result.

Existing regression tests cover observer replay, SMS failure isolation,
retry exhaustion and recovery, expired notification leases, RabbitMQ
reconnection/consumer retry behavior, duplicate reconciliation imports,
corrected-file revisions, per-biller failure isolation, and expired job-lease
recovery. A focused regression test now covers an import interrupted after its
initial report is persisted and successful replay of the same file. SQL Server
and live RabbitMQ execution is environment-dependent;
an in-memory/fake-broker pass does not prove production service availability.
The API and hosted workers share a deployment; no multi-region design, uptime
SLO, failover measurement, or external provider SLA is established here.

**Trade-off:** Durable recovery favors correctness and eventual processing
over immediate notification. RabbitMQ and SQL Server are additional runtime
dependencies, and delivery remains at-least-once where external providers do
not offer idempotency.

## Modifiability

The repository is organized by business module and by
Application/Domain/Infrastructure/Presentation layers. Biller Integration
isolates protocol-specific adapters behind a shared interface and factory.
Fees use separate strategies; payment transitions use explicit state
behaviors; fraud checks have a deterministic chain. Notifications observes
persisted payment events. Reconciliation delegates uncertain financial
settlement through a Payments interface instead of editing wallet balances.

The ElectroCo v2 change is concrete evidence of protocol isolation: commit
`32a67c7` modified integration adapter/configuration, mock, integration
documentation, and relevant provider tests, but did not change Payments,
Accounts, Fees, Notifications, or Reconciliation production modules.

**Trade-off:** This is not a set of independently deployable services. The
application uses a shared `PayLinkDbContext`, shared SQL Server database, and
central composition root, so module data ownership is documented but not
enforced by separate databases or assemblies. Transactions and direct
cross-module interfaces are simpler and safer for current financial flows,
but schema and deployment changes remain coordinated.

## Evidence reviewed

- `docs/requirements.md` (including NFR-02).
- `docs/notifications-and-reconciliation.md` and `docs/adr/`.
- `PaymentExecutionPipeline`, `PaymentNotificationObserver`,
  `NotificationService`, `NotificationWorker`, `RabbitMqNotificationQueue`,
  `DailyReconciliationWorker`, `DailyReconciliationJobService`, and
  `ReconciliationService`.
- `Batch3NotificationsAndRabbitMqTests`,
  `Batch3ReconciliationRegressionTests`, and their SQL Server integration
  counterparts.
- Git change history for the ElectroCo v2 adapter update.
