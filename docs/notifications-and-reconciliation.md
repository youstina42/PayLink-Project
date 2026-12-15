# Notifications and Reconciliation

## Architecture

### Event-driven Notifications (Observer + Durable Outbox + RabbitMQ)

The payment pipeline records every state transition in `PAYMENT_HISTORY_EVENTS`
inside the payment database transaction and never calls notification providers
or RabbitMQ synchronously. `PaymentNotificationObserver` (Observer pattern)
reads committed `Completed`, `Failed`, and initial `Unknown` (`FromState !=
Unknown`) events ordered deterministically via `PaymentHistoryOrdering.Order`,
skips stale `Unknown` transitions when a payment is already terminal, and
persists channel-specific notification rows (`SMS`, optional `EMAIL`, and
`PUSH`) before publishing their IDs to RabbitMQ.

- **Durable SQL source of truth:** Every notification row is persisted in
  `NOTIFICATIONS` before broker publication. A `(PaymentHistoryEventId,
  ChannelCode)` filtered unique index prevents concurrent observers from
  creating duplicate channel notifications for the same payment transition.
- **Reusable RabbitMQ transport & DLQ:** `RabbitMqNotificationQueue` maintains
  a reusable `IConnection` and thread-safe publisher-confirmed `IChannel`
  instead of opening a new TCP connection per message. Messages are durable and
  persistent. Consumers acknowledge (`BasicAckAsync`) only after the database
  processing outcome is committed. Malformed/poison payloads and deliveries
  that exhaust `Notifications:RabbitMqConsumerMaxTransientRetries` (default `3`)
  are routed to the durable dead-letter exchange/queue
  (`paylink.notifications.dlx` / `paylink.notifications.dlq`) with failure
  headers rather than being requeued infinitely. If RabbitMQ is unavailable,
  `NotificationWorker` continues periodic SQL Server polling and automatically
  reconnects when the broker returns.
- **Multi-worker concurrency & Hard Case 5 retries:** Workers claim due
  notifications atomically via conditional SQL `UPDATE` (`Status = PROCESSING`,
  `ClaimOwner`, `ClaimedUntil`) and release database transactions before making
  external provider calls. Crashed or abandoned claims are recovered once
  `ClaimedUntil` expires. Each `INotificationSender` receives the persisted
  `Notification.Id` as an idempotency key; providers that lack native
  idempotency keys remain subject to at-least-once delivery if a worker crashes
  after provider acceptance and before outcome persistence. Failed sends retry
  up to `Notifications:MaxRetries` (default `3`, delays `[1, 2, 4]` minutes via
  `TimeProvider`) before marking the row `UNDELIVERED`. An SMS outage never
  blocks payment completion, wallet capture, or sibling push/email delivery.

### Provider and contact configuration

The SMS, email, and push sender adapters currently simulate delivery and emit
structured logs without exposing credentials or secrets. Automatic payment-event
notifications create SMS and email when the customer has the corresponding
contact address, plus a push notification addressed by customer ID. Customer
registration accepts an optional email address (`PUT
/api/accounts/customers/{customerId}/email-address` updates or clears it).
Production push-token resolution and live provider credentials remain external
deployment prerequisites.

## Reconciliation Architecture

Reconciliation compares biller settlement CSV files against PayLink's persisted
payments and produces auditable reports and discrepancies for support review.

### Matching and History Ordering

- Payments are matched strictly by biller identity, settlement period
  (`[fileDate, fileDate + 1d)` with `±1d` cross-midnight grace for the same
  biller), `Payment.Reference` or `Payment.ProviderReference`, `Amount`, and
  `Currency` (`EGP`). Unrelated payments are never matched solely by amount,
  and payments belonging to another biller are flagged as `WRONG_BILLER`.
- Pre-dispatch `Rejected`/`Initiated` payments and confirmed `Failed`/`Refunded`
  payments absent from a settlement file are not falsely flagged as
  `MISSING_FROM_SETTLEMENT`.
- Historical payment states are resolved deterministically using
  `PaymentHistoryOrdering.Order(...)` (never random GUID sorting).

### Safe Settlement Resolution of `Unknown` Payments

Financial state transitions are delegated through
`IPaymentReconciliationSettlementService` in the Payments module, which reuses
`PaymentConcurrencyGate`, canonical `WALLETS -> PAYMENTS` SQL locking,
`IAccountsAndWalletService.ProcessPaymentOutcomeAsync`, and isolated
`IFeesAndCommissionsService.ProcessAgentCommissionAsync`:

- Settlement CSV rows—including `PAID` and `FAILED` rows in authenticated
  Support/Admin uploads—are claims, not independently verified provider evidence.
  Before resolving an `Unknown` payment, reconciliation calls the existing
  biller adapter's non-resubmitting `QueryStatusAsync` using the persisted payment
  reference and persisted provider reference. The adapter's default status query
  returns `Unknown`; it never falls back to `SendAsync`.
- A provider-confirmed success with a matching settlement amount/currency
  transitions `Unknown -> Completed`, captures the existing hold once while
  preserving original fee/total snapshots, processes agent commission once,
  cancels pending retries, records an atomic `ReconciliationPaymentCompleted`
  audit, and triggers `PaymentCompleted` notifications. A provider-confirmed
  failure transitions `Unknown -> Failed -> Refunded`, releases the hold once,
  and records an atomic `ReconciliationPaymentRefunded` audit. A `NotFound`/404,
  `PENDING`, `UNKNOWN`, unsupported query, or ambiguous response is not proof of
  nonpayment.
- **Absence is never evidence by itself.** A closed date, `.final` sidecar,
  elapsed payment age, exhausted retries, missing row, or manually supplied
  finality flag cannot prove completeness, origin, finality, biller identity,
  and period coverage together. The filesystem source therefore never marks
  files authoritative-final, and the legacy `IsAuthoritativeFinal` value is
  persisted as `false`. An absent `Unknown` payment is queried directly with the
  provider; if the provider cannot definitively confirm its outcome, its hold
  remains active and `UNKNOWN_AWAITING_REVIEW` is created. If the provider
  confirms success despite the missing settlement row, PayLink captures the
  hold and reports `MISSING_FROM_SETTLEMENT`.
- Reconciliation never resubmits payments to billers. Already terminal
  `Failed`/`Refunded` payments are never recharged or converted to `Completed`;
  conflicting settlement rows produce support-review discrepancies.

### Hard Case 7 and Manual Discrepancy Resolution

If a settlement file lists a payment as `PAID` while PayLink recorded `Failed`
or `Refunded`, Reconciliation flags `STATUS_MISMATCH` (or
`STATUS_AND_AMOUNT_MISMATCH`) with sanitized `EvidenceJson` and **never**
auto-converts the terminal payment to `Completed` or recharges the customer.
Support/Admin resolution requires a persisted staff actor, a non-empty reason,
and an explicit non-financial decision (`REVIEWED_NO_FINANCIAL_CHANGE`,
`ESCALATED_TO_BILLER`, or `CONFIRMED_DISCREPANCY`). Duplicate or concurrent
resolutions fail with `409 Conflict` (`RowVersion` optimistic concurrency) and
write an atomic `ReconciliationDifferenceResolved` audit log entry.

### Import Validation, Idempotency, and Automated Daily Reconciliation

- CSV imports enforce configurable byte (`MaxSettlementFileBytes`, default 5 MiB)
  and row (`MaxSettlementRows`, default 100,000) limits, validate headers,
  references, decimal precision (max 2 decimal places), statuses, and currency
  before touching the database.
- A SHA-256 `ContentHash` plus filtered unique index on
  `(BillerId, FileDate, ContentHash)` makes identical replays idempotent across
  concurrent workers (`IsDuplicateReplay = true`, HTTP `200 OK`). If the latest
  report contains unresolved `Unknown` payments, an identical replay may perform
  a separately audited provider-status recheck and append a report without
  duplicating the settlement file or rows; prior reports and differences remain
  intact. Corrected files with a different hash create a new `RevisionNumber`.
- `DailyReconciliationWorker` + `DailyReconciliationJobService` run nightly
  using `TimeProvider`, `ISettlementFileSource` (`FileSystemSettlementFileSource`
  when `Reconciliation:SettlementDirectory` is configured), and durable
  `RECONCILIATION_JOB_RUNS` lease claims so multiple instances never process
  the same `(BillerId, ReportDate)` simultaneously, unavailable files are
  recorded as `NO_FILE` without inventing financial outcomes, one biller's
  failure is isolated from others, and transient failures use bounded retries.
  Jobs skipped because identical content was already processed use
  `SKIPPED_DUPLICATE`; only newly processed reports count as generated.

## Authentication

`POST /api/auth/token` exchanges `userId` and `password` for a short-lived JWT.
All notification and reconciliation endpoints require a bearer token. Customers
may access only their own notifications. All reconciliation routes verify both
JWT roles (`Admin`, `Support`, `SupportEmployee`) and the persisted user record
in `USERS` — client-supplied actor IDs are never trusted.

## Notification API

In Development, the generated OpenAPI document is available at
`GET /openapi/v1.json`.

| Method | Path | Purpose |
|---|---|---|
| `POST` | `/api/notifications` | Queue SMS, email, or push notification delivery |
| `GET` | `/api/notifications/{id}` | Read notification status and retry information |
| `GET` | `/api/notifications/customer/{customerId}` | List notifications for a customer |

Built-in templates: `PaymentCompleted`, `PaymentFailed`,
`PaymentFailedWithReason`, `PaymentPending`, and `PaymentUnknown`.

## Reconciliation API

All reconciliation endpoints require a bearer token belonging to a persisted
`Admin`, `Support`, or `SupportEmployee` user and return RFC 7807
`ProblemDetails` on errors.

| Method | Path | Purpose |
|---|---|---|
| `POST` | `/api/reconciliation/settlement-files?billerId={id}&fileDate=YYYY-MM-DD` | Import a CSV body (`Content-Type: text/csv`) idempotently (`201 Created` or `200 OK` on identical replay). Manual uploads are **never** authoritative-final: clients cannot assert finality |
| `GET` | `/api/reconciliation/reports?billerId=&fromDate=&toDate=&hasDifferences=&page=1&pageSize=20` | List reconciliation reports with pagination and filters |
| `GET` | `/api/reconciliation/reports/{reportId}` | Read a report and its differences |
| `GET` | `/api/reconciliation/reports/{reportId}/differences?resolved=&differenceType=&page=1&pageSize=50` | List report discrepancies with pagination and filters |
| `GET` | `/api/reconciliation/differences/open` | List unresolved differences for support |
| `GET` | `/api/reconciliation/differences/{differenceId}` | Read discrepancy details, sanitized evidence, and resolution audit fields |
| `POST` | `/api/reconciliation/differences/{differenceId}/resolve` | Record an authorized manual resolution (`ResolveDifferenceRequest { reason, decision }`) |

CSV files require `Reference` (`PaymentReference`/`SettlementReference`),
`Amount` (`Total`), and `Status` (`PaymentStatus`) headers, and optionally
support `ProviderReference` (`BillerReference`) and `Currency`.

## Running with Docker Compose

Copy `.env.example` to `.env`, replace the placeholder passwords/secrets with
local values, then run:

```powershell
docker compose up --build
```

Compose starts SQL Server, RabbitMQ, the API, and biller mocks. RabbitMQ's
management UI is exposed on `http://localhost:15672`. Do not use placeholder
secrets outside local development.
