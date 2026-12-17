# ADR 0003: Communication Between PayLink Modules

- **Status:** Accepted
- **Date:** 2026-12-17
- **Decision owners:** PayLink project team
- **Scope:** In-process module calls, payment-history observation, and RabbitMQ workflows

## Context

PayLink needs communication that preserves financial consistency while keeping non-financial background work from blocking payment processing. In particular:

- Payment completion, failure, and initial `Unknown` outcomes must create customer notifications without making payment success depend on notification delivery.
- Notifications must survive broker/worker restarts and support retry and concurrent workers.
- Reconciliation imports and daily jobs must be recoverable and must delegate financial state changes to Payments rather than directly changing wallet/payment state.
- The project runs SQL Server, RabbitMQ, the API, and biller mocks in Docker Compose.

## Options considered

### Option A — Direct synchronous in-process calls for all workflows

A payment service would call notification senders directly, and reconciliation would perform all work synchronously in the request/payment flow.

**Advantages**
- Simple control flow and immediate return values.
- No message broker is needed for those interactions.
- Easier to trace a single request in a debugger.

**Trade-offs**
- A slow or unavailable SMS/email/push provider could delay payment completion or cause unrelated work to fail.
- Long-running reconciliation work would occupy request processing resources.
- Work could be lost if the process stops before it finishes unless additional durable job storage is added.

### Option B — Message broker for all module communication

Every interaction between modules would be sent through RabbitMQ, including operations that need an immediate result or must participate in a financial transaction.

**Advantages**
- Loose runtime coupling between message producers and consumers.
- Asynchronous processing and independent consumer scaling.
- Broker queues can buffer work while consumers are temporarily unavailable.

**Trade-offs**
- Adds eventual consistency and more complicated request/reply flows.
- Makes operations that need immediate results harder to implement.
- Does not by itself provide atomic consistency between a SQL transaction and message publication; an outbox or equivalent reliability mechanism is needed.
- Adds broker infrastructure to interactions that can remain simple in-process calls.

### Option C — Hybrid communication (selected)

Use direct application-interface calls for operations that need an immediate result or belong to a financial transaction. Use persisted events and RabbitMQ for background work such as notification delivery and scheduled reconciliation dispatch. Keep durable SQL records as the source of recoverable work.

**Advantages**
- Preserves local transaction boundaries for core payment and wallet operations.
- Keeps notification provider calls outside the payment request's critical path.
- Allows background workers to retry and recover work.
- Avoids forcing every module interaction through the broker.

**Trade-offs**
- Requires clear rules about which interactions are synchronous and which are asynchronous.
- Requires durable state, retry policies, idempotency, and monitoring for queued work.
- SQL and RabbitMQ must be operated together.

## Decision

Choose **Option C: Hybrid communication**.

Modules remain in the same ASP.NET Core host. They use application interfaces for direct calls where an immediate result or shared transaction is needed. Notifications and Reconciliation use RabbitMQ for their background workflows, with SQL Server records supporting durability and recovery.

### Notifications communication

1. Payments records payment-history events in `PAYMENT_HISTORY_EVENTS` as part of its payment processing.
2. `PaymentNotificationObserver` observes committed payment-history events.
3. The observer creates durable, channel-specific `NOTIFICATIONS` records in SQL Server.
4. The notification queue publishes notification identifiers to RabbitMQ.
5. `NotificationWorker` consumes queued work, claims the corresponding SQL records, and sends through the configured channel sender.
6. Delivery status and retry state are persisted. Failed work is retried according to the configured policy; exhausted broker deliveries can be routed to the notification dead-letter queue.
7. If RabbitMQ is unavailable, SQL polling can recover pending notification records.

The payment flow does not wait for the external notification provider to deliver the message.

### Reconciliation communication

1. `DailyReconciliationWorker` schedules/publishes a date-based reconciliation request to the durable `paylink.reconciliation` queue.
2. `ReconciliationQueueWorker` consumes the request and invokes `DailyReconciliationJobService`.
3. The job service creates/updates durable job state and runs reconciliation processing.
4. Settlement data is read through the configured settlement-file source. The current implementation uses `FileSystemSettlementFileSource`.
5. Reconciliation compares settlement evidence with PayLink payment information and records reports and differences.
6. When a financial outcome must be applied, Reconciliation calls Payments through `IPaymentReconciliationSettlementService`. It does not directly update payment, wallet, hold, or ledger state.

Manual reconciliation/import operations can call the reconciliation application service directly; they do not need to be routed through the daily scheduling queue.

## Docker Compose deployment

The local Compose environment includes:

- `api` — the PayLink ASP.NET Core application and hosted workers.
- `database` — SQL Server 2022.
- `rabbitmq` — RabbitMQ with its management interface.
- Biller mock services, including ElectroCo, AquaCo, and TopUpNet.

The API depends on the database and RabbitMQ health checks. The broker is therefore part of the local runtime topology for the asynchronous workflows.

Start the environment from the project root with:

```bash
docker compose up --build
