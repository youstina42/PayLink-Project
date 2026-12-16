# ADR 0001: Event processing for Notifications and Reconciliation

- **Status:** Accepted — evolved in Batch 3 for production reliability
- **Date:** 2026-12-15
- **Decision owners:** PayLink project team

## Context

Payment completion, failure, and prolonged uncertainty (`Unknown`) must be
communicated to customers without allowing an SMS, email, push-provider, or
message-broker outage to alter or roll back a financial transaction. Delivery
retries must survive restarts and multi-instance scaling without duplicating
sends. Reconciliation must accurately match biller settlement files, safely
resolve `Unknown` payments only on authoritative evidence, flag conflicting
terminal states (Hard Case 7) for audited support review, and support both
manual API imports and automated daily scheduling inside the modular monolith.

## Problem

Synchronous notification dispatch could couple wallet capture to provider or
broker availability, while publishing only to RabbitMQ could lose an event
between a payment commit and broker publication. Reconciliation also cannot
use an untrusted settlement row or an absent row as proof that an `Unknown`
payment should be completed or refunded. The design must provide recoverable
module communication without moving financial state changes outside Payments.

## Decision

1. **Event-driven Observer on committed payment history:** Treat committed
   `PAYMENT_HISTORY_EVENTS` rows as the durable event log.
   `PaymentNotificationObserver` observes `Completed`, `Failed`, and initial
   `Unknown` transitions ordered via `PaymentHistoryOrdering`, skips stale
   `Unknown` events once a payment is terminal, and persists durable
   `NOTIFICATIONS` rows protected by a `(PaymentHistoryEventId, ChannelCode)`
   unique index before publishing wake-up IDs.
2. **RabbitMQ with connection reuse, publisher confirms, and DLQ:** Use
   RabbitMQ as the asynchronous notification delivery queue inside the existing
   Docker Compose topology. `RabbitMqNotificationQueue` reuses a single managed
   `IConnection` and thread-safe publisher-confirmed `IChannel`, acknowledges
   deliveries only after the SQL Server outcome is persisted, bounds transient
   consumer retries, and routes malformed/poison or retry-exhausted messages to
   `paylink.notifications.dlx` / `paylink.notifications.dlq`. SQL polling
   recovers any notifications created while RabbitMQ is unavailable.
3. **Atomic SQL leases for multi-worker concurrency:** Notification workers
   claim due rows atomically (`Status = PROCESSING`, `ClaimOwner`,
   `ClaimedUntil`) via SQL conditional `UPDATE`, execute provider I/O outside
   any database transaction, pass `Notification.Id` as a provider idempotency
   key, and reclaim expired leases after worker crashes.
4. **Authoritative `Unknown` payment settlement via Payments seam:**
   `ReconciliationService` delegates financial transitions exclusively through
   `IPaymentReconciliationSettlementService` in the Payments module, preserving
   `PaymentConcurrencyGate`, canonical `WALLETS -> PAYMENTS` SQL locking,
   exactly-once hold capture/release, isolated agent commission processing, and
   atomic financial audits. Settlement rows and file absence are not financial
   evidence. Reconciliation may settle an `Unknown` payment only from a
   definitive `IPaymentBillerAdapter.QueryStatusAsync` response for that persisted
   payment; the query contract must never submit a new payment, and its default
   implementation returns `Unknown`. Ambiguous `NotFound`, unsupported, pending,
   or unknown responses preserve the hold and create a support-review
   discrepancy. File markers, age thresholds, retry exhaustion, and caller
   flags cannot establish settlement completeness.
5. **Durable import idempotency and scheduled daily reconciliation:**
   Settlement imports enforce size/row/schema validation before database writes
   and deduplicate identical uploads via SHA-256 `ContentHash` + unique index
   `(BillerId, FileDate, ContentHash)`, while corrected files create new
   revisions without overwriting prior reports. An identical replay with open
   `Unknown` discrepancies may append a report after another provider status
   query; prior reports remain unchanged and no second settlement file or
   financial transaction is created. Each report persists `IsProcessed`:
   imports commit an incomplete report before matching and mark it processed
   only in the same transaction that persists its final summary and
   discrepancies. An identical replay resumes an incomplete report instead
   of treating it as a completed duplicate. The migration classifies existing
   reports as complete only when their persisted summary or discrepancies
   provide completion evidence; an ambiguous zero-match report remains
   resumable. Completed duplicates are persisted as `SKIPPED_DUPLICATE` job
   runs, while an incomplete replay that another worker has not yet completed
   remains retryable. `DailyReconciliationWorker`
   coordinates nightly per-biller runs via `RECONCILIATION_JOB_RUNS` atomic
   leases and `ISettlementFileSource`, isolating per-biller failures and
   handling missing files without inventing financial outcomes.
6. **Audited Support/Admin Reconciliation APIs:** All reconciliation endpoints
   enforce JWT roles (`Admin`, `Support`, `SupportEmployee`) plus persisted
   `USERS` verification, require a reason and explicit non-financial decision
   on manual discrepancy resolution, guard concurrent updates with `RowVersion`,
   and emit atomic `AuditLogEntry` records.

## Consequences

- Financial transactions remain completely decoupled from notification
  providers and RabbitMQ availability.
- Multiple API replicas can run `NotificationWorker` and
  `DailyReconciliationWorker` safely without duplicate notification claims,
  duplicate settlement imports, or duplicate financial settlement under
  concurrent retries/callbacks/reconciliation.
- **External idempotency limitation:** RabbitMQ and lease-based SQL recovery
  provide at-least-once delivery. Although `Notification.Id` is forwarded to
  `INotificationSender`, if an external SMS/email/push provider does not
  support idempotency keys and a worker crashes after the provider accepts the
  request but before SQL Server records `DELIVERED`, a duplicate external
  message can still be sent once the lease expires.
- Simulated notification senders and `FileSystemSettlementFileSource` remain
  replaceable infrastructure adapters; live telecom/push provider integrations
  and SFTP/HTTPS settlement connectors can be plugged in via DI without
  modifying domain or application logic.

## Alternatives considered

- **Send notifications inside the payment transaction:** Rejected — provider
  latency or outages would delay or roll back financial settlement (violating
  Hard Case 5).
- **Publish only to RabbitMQ without a SQL `NOTIFICATIONS` outbox:** Rejected —
  broker outages between payment commit and publish would silently lose
  customer notifications.
- **Split Notifications and Reconciliation into separate microservices:**
  Rejected — adds unnecessary operational and distributed-transaction overhead
  when the modular monolith already isolates modules cleanly behind interfaces
  and durable SQL Server leases.
- **Add a RabbitMQ settlement-processing flow:** Rejected — Reconciliation
  already has a separately owned application service, scheduled worker, file
  source, durable job leases, and a Payments settlement interface. A broker
  would add another retry/idempotency boundary without improving the current
  synchronous import/report workflow.
- **Auto-refund any `Unknown` payment absent from a settlement file:**
  Rejected — partial, delayed, or non-final settlement files could refund a
  payment the biller actually processed, causing financial loss. Final markers
  and elapsed time cannot prove completeness; only an exact, definitive
  non-resubmitting provider status query can confirm nonpayment.
- **Infinite RabbitMQ `BasicNack(requeue: true)` on consumer errors:**
  Rejected — causes tight poison-message spin loops; replaced with explicit
  bounded retries and a durable dead-letter queue (`paylink.notifications.dlq`).

## Advantages

- Payment outcomes are durably recorded before asynchronous notification work;
  RabbitMQ outages do not lose the SQL source of truth.
- Leases, unique constraints, content hashes, and bounded retries support
  recovery and multi-instance processing without trusting process-local state.
- Reconciliation delegates any financial resolution to the Payments boundary,
  retaining the wallet/payment lock order and existing ledger invariants.
- The modules remain within the selected Layered Modular Monolith; no
  distributed transaction or independently operated microservice is required.

## Disadvantages and trade-offs

- SQL Server and RabbitMQ add operational dependencies. Notification polling
  adds eventual-delivery latency when the broker is unavailable.
- At-least-once delivery cannot guarantee exactly-once external sends if a
  provider does not accept idempotency keys; the accepted-send/crash window is
  documented above.
- The daily reconciliation worker and API share a host and deployment. Worker
  scaling and API scaling are therefore coupled at the process/configuration
  level even though durable SQL leases coordinate multiple instances.
- A filesystem settlement source is implemented; production SFTP/HTTPS
  connectors and live SMS/email/push providers remain deployment/integration
  work.

## Module communication summary

- Payment history remains the durable event source. Notifications is an
  asynchronous observer of that source; RabbitMQ is used for notification
  wake-ups and delivery, not as the financial system of record.
- Reconciliation is service-based inside the monolith and calls
  `IPaymentReconciliationSettlementService` for payment outcomes. It does not
  publish settlement decisions to RabbitMQ or mutate wallets directly. Its
  current payment, biller, and persisted-actor read projections still use the
  shared `PayLinkDbContext`; these are known modular-monolith coupling rather
  than independent service contracts.
- The module-specific checks and remaining production-provider gaps are
  recorded in [`notifications-and-reconciliation.md`](../notifications-and-reconciliation.md).
