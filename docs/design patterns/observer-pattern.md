# Observer Pattern: Payment Notifications

This document describes the Observer Pattern as implemented by `PaymentNotificationObserver` in the Notifications module. It is based on the checked-in source, Batch 3 prompt-log entry, and tests. It distinguishes the persisted payment-history event from an in-memory callback or direct provider send.

## 1. Problem

Payment outcomes must generate customer notifications for relevant state changes, including Completed, Failed, and a transition into Unknown. However, payment processing must not wait for an SMS, email, or push provider to deliver a message. A provider outage must not roll back a payment or block the financial workflow.

Directly calling notification senders from the payment transaction would couple financial settlement to external delivery latency and availability. A simple in-memory observer would also risk losing work if the process stopped before the notification was persisted.

The Observer Pattern allows Notifications to observe committed payment-history events and react by creating durable notification records. RabbitMQ is used to wake up delivery workers; SQL Server remains the recoverable source of notification work.

## 2. Original code and TDD RED

The checked-in archive does not include the parent source tree or a RED-stage diff for the original Observer implementation. Therefore, the exact earlier notification implementation cannot be quoted from this archive.

The Batch 3 prompt-log entry documents the work to support `PaymentUnknown`, suppress stale events, and deduplicate concurrent observation. It also records the reliability work added around SQL-backed notification leases and RabbitMQ. The record is an implementation/task history, not a preserved full RED-stage source diff.

The Observer should not be described as an in-memory event callback attached to the payment transaction. The current implementation observes persisted payment-history rows after they have been committed.


## 3. AI response and implementation history

The Batch 3 prompt-log entry (15-12-2026, Backend Batch 3 — Reconciliation, Notifications and RabbitMQ Reliability) records the implementation of:

- `PaymentNotificationObserver`
- `NotificationService`
- `NotificationWorker`
- `RabbitMqNotificationQueue`
- notification sender adapters and configuration
- durable SQL notification processing leases
- RabbitMQ publisher confirms, bounded retries, and a dead-letter queue

The same entry records 19 new tests across the Batch 3 regression, notification/RabbitMQ, and SQL Server test files. The final observer implementation is in `Notifications/Application/Services/PaymentNotificationObserver.cs`; payment-history event persistence is represented by `PaymentHistoryEvent` in `Data/Entities.cs`.

## 4. Critique and corrections

### Durable observation and event ordering

- **Observed behavior:** the observer queries committed `PaymentHistoryEvent` rows and selects transitions to Completed, Failed, and Unknown when the payment newly entered Unknown.
- **Observed behavior:** events are ordered per payment using `PaymentHistoryOrdering`, including sequence ordering when timestamps are identical.
- **Observed behavior:** a stale Unknown event is skipped if the payment has already reached a terminal outcome. This prevents a late “still processing” notification from contradicting a completed or failed payment.
- **Observed behavior:** the observer creates channel-specific `Notification` rows in SQL Server before publishing notification IDs to RabbitMQ.
- **Observed behavior:** a unique payment-history-event/channel constraint prevents duplicate notification rows when multiple observer instances process the same event concurrently.
- **Human critique:** the persisted history event is the recoverable source. RabbitMQ is a wake-up/delivery transport, not the authoritative record of payment state or notification content.

### Delivery reliability and remaining limitations

- Notification workers claim rows through SQL processing leases and persist delivery state after sender attempts.
- RabbitMQ uses persistent messages, publisher confirms, bounded transient retries, and a dead-letter queue for poison messages.
- SQL polling can recover pending notification rows if publishing or RabbitMQ is unavailable.
- The notification sender adapters in this project simulate delivery; live SMS/email/push provider integration is not implemented.
- Because publishing and an external provider send cannot be made one atomic transaction with the SQL record, delivery is at-least-once. If a provider accepts a message and the worker crashes before success is persisted, a duplicate external send remains possible when the provider does not support idempotency.

## 5. Final implementation

### Responsibilities

- **`PaymentHistoryEvent`** records payment state transitions and acts as the durable source event for downstream notification observation.
- **`PaymentNotificationObserver`** reads relevant committed history events, orders them per payment, suppresses stale Unknown events, creates channel-specific notification records, and publishes their IDs.
- **`Notification`** stores the durable delivery work, including event/payment/customer references, channel, recipient, template, status, and retry/attempt state.
- **`INotificationQueue`** abstracts notification ID publication and consumption.
- **`RabbitMqNotificationQueue`** transports notification identifiers and handles publisher confirms, delivery acknowledgement, bounded transient retries, and poison-message dead lettering.
- **`NotificationWorker`** consumes notification IDs, claims durable SQL rows, invokes the configured sender, and persists delivery/retry outcomes.
- **`NotificationService`** coordinates notification processing and sender selection.

```mermaid
classDiagram
    class PaymentHistoryEvent
    class PaymentNotificationObserver {
        -db PayLinkDbContext
        -queue INotificationQueue
        +ProcessPendingEventsAsync()
    }
    class Notification {
        +PaymentHistoryEventId Guid
        +PaymentId Guid
        +ChannelCode int
        +Status string
        +RetryCount int
        +AttemptCount int
    }
    class INotificationQueue {
        <<interface>>
        +PublishAsync(notificationId)
        +ConsumeAsync(handler)
    }
    class RabbitMqNotificationQueue
    class NotificationWorker {
        +ExecuteAsync()
    }
    class NotificationService
    PaymentHistoryEvent --> PaymentNotificationObserver : observed
    PaymentNotificationObserver --> Notification : creates
    PaymentNotificationObserver --> INotificationQueue : publishes ID
    INotificationQueue <|.. RabbitMqNotificationQueue
    NotificationWorker --> INotificationQueue : consumes
    NotificationWorker --> NotificationService : processes
    NotificationWorker --> Notification : claims and updates
```

The sequence is:

```mermaid
sequenceDiagram
    participant P as Payments
    participant DB as SQL Server
    participant O as PaymentNotificationObserver
    participant Q as RabbitMQ
    participant W as NotificationWorker
    participant S as Sender
    P->>DB: Commit payment state and history event
    O->>DB: Read committed relevant history events
    O->>DB: Insert channel notification rows
    O->>Q: Publish notification IDs
    W->>Q: Consume notification ID
    W->>DB: Claim notification row with lease
    W->>S: Send outside database transaction
    S-->>W: Delivery result
    W->>DB: Persist delivered/retry/undelivered state
    W-->>Q: Acknowledge after durable processing
```

## 6. Benefits and trade-offs

The Observer Pattern separates notification creation from payment settlement. Durable event rows and notification records allow observation and delivery to recover after worker or broker interruptions. Event ordering, stale-event suppression, and a unique event/channel constraint protect against contradictory or duplicate notification records.

The design is eventually consistent: notifications are not delivered synchronously with payment settlement. It requires SQL polling, RabbitMQ, worker leases, retry policies, and monitoring. External sender delivery is currently simulated, and the narrow provider-accepted/SQL-not-recorded crash window can still produce a duplicate send without provider idempotency.

## 7. Testing evidence

Focused tests include:

- [`PaymentNotificationObserverTests.cs`](../tests/PayLink.Tests/Notifications/PaymentNotificationObserverTests.cs)
  - `Terminal_payment_event_queues_notifications_once`
- [`Batch3NotificationsAndRabbitMqTests.cs`](../tests/PayLink.Tests/Batch3NotificationsAndRabbitMqTests.cs)
  - `HardCase2_and_HardCase3_observer_notifies_unknown_timeout_then_final_outcome_and_aquaco_refusal_reason`
  - `HardCase5_sms_outage_does_not_block_payment_completion_or_push_and_retries_three_times_using_time_provider`
  - `Expired_processing_lease_is_recovered_after_worker_crash`
  - `RabbitMq_queue_reuses_single_connection_and_confirmed_channel_and_recovers_after_broker_disconnect`
  - `RabbitMq_consumer_dead_letters_malformed_poison_messages_and_bounds_transient_retries`
  - `RabbitMq_live_broker_publishes_consumes_and_dead_letters_poison_message`

The live RabbitMQ test is opt-in and requires `PAYLINK_RABBITMQ_INTEGRATION_TESTS=true` and RabbitMQ connection variables. Offline skipped results do not establish that a live broker test was executed.

## Related architecture documentation

The implemented-pattern inventory is in [`architecture-patterns.md`](./architecture-patterns.md). The full Notifications and Reconciliation behavior is described in [`notifications-and-reconciliation.md`](./notifications-and-reconciliation.md), and the RabbitMQ deployment is described in [`deployment.md`](./deployment.md).
