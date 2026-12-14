# Notifications and Reconciliation

## Architecture

The payment pipeline records each state transition in `PAYMENT_HISTORY_EVENTS`
as part of the payment database transaction. It does not call notification
providers or RabbitMQ. The notification worker observes committed `Completed`
and `Failed` events, creates SMS and push notification records, and publishes
their IDs to the durable `paylink.notifications` RabbitMQ queue.

The notification table is the source of truth. RabbitMQ is a wake-up mechanism:
the worker also polls SQL Server, so a broker outage does not lose a notification.
The `(PaymentHistoryEventId, ChannelCode)` unique index prevents the same
payment event from creating duplicate channel notifications. Queue delivery is
at least once; a provider that accepts a message immediately before a worker
failure may receive a duplicate.

`NotificationWorker` and `ReconciliationService` are separate application
modules hosted by the PayLink API. RabbitMQ is a separate Compose service; the
worker retries broker connections and continues SQL polling while RabbitMQ is
unavailable. The settlement import/report path is request-driven rather than
scheduled.

### Provider and contact configuration

The SMS, email, and push sender adapters currently simulate successful delivery
by writing to the application log. They are replaceable provider adapters, not
live integrations. Manual notification requests support all three channels.
Automatic payment-event notifications create SMS and email when the customer
has the corresponding contact address, plus a push notification addressed by
customer ID. Customer registration accepts an optional email address; customers
without one do not receive automatic email notifications. Production
push-token resolution still requires device-token management and real provider
integrations.

The customer registration request accepts optional `emailAddress`, and
`PUT /api/accounts/customers/{customerId}/email-address` lets the authenticated
customer update or clear it.

## Authentication

`POST /api/auth/token` accepts a JSON body containing `userId` and `password`.
It returns a short-lived JWT access token when the credentials are valid.
All notification and reconciliation endpoints require a bearer token. Customers
may access only their own notifications and may create notifications only for
their own payments, using a registered channel recipient. A customer attempting
to read another customer's notification receives `404`; cross-customer list
and create attempts are forbidden. `Admin`, `Support`, and `SupportEmployee`
roles can manage notifications across customers and access reconciliation.
The token is issued with the account's stored role.

Configure `Authentication:Jwt:SigningKey` with a private random secret of at
least 32 bytes. Docker Compose reads this from `JWT_SIGNING_KEY` in `.env`.
The checked-in `.env.example` contains only a placeholder; replace it locally
and never deploy the placeholder. Invalid credentials return `401`, and
invalid JWT settings make token issuance unavailable.

| Method | Path | Purpose |
|---|---|---|
| `POST` | `/api/auth/token` | Exchange a user ID and password for a JWT access token |

## Notification API

In Development, the generated OpenAPI document is available at
`GET /openapi/v1.json`.

| Method | Path | Purpose |
|---|---|---|
| `POST` | `/api/notifications` | Queue SMS, email, or push notification delivery |
| `GET` | `/api/notifications/{id}` | Read notification status and retry information |
| `GET` | `/api/notifications/customer/{customerId}` | List notifications for a customer |

`POST /api/notifications` accepts a JSON `CreateNotificationRequest` with
`paymentId`, `customerId`, `channel` (`SMS`, `EMAIL`, or `PUSH`), `recipient`,
`templateKey`, and template `values`. It returns `201 Created` after the durable
notification row is saved. The worker sends it asynchronously.

Built-in templates include `PaymentCompleted`, `PaymentFailed`,
`PaymentFailedWithReason`, and `PaymentPending`. Missing template values are
rejected rather than left unresolved.

The initial delivery attempt is followed by up to three retries. Retry delays
are 1, 2, and 4 minutes. After the third retry also fails, the notification is
marked `UNDELIVERED`; successful delivery sets it to `DELIVERED`.

## Reconciliation API

All reconciliation endpoints require a bearer token with the `Admin`,
`Support`, or `SupportEmployee` role.

| Method | Path | Purpose |
|---|---|---|
| `POST` | `/api/reconciliation/settlement-files?billerId={id}&fileDate=YYYY-MM-DD` | Import a CSV body (`Content-Type: text/csv`) and generate a report |
| `GET` | `/api/reconciliation/reports/{reportId}` | Read a report and its differences |
| `GET` | `/api/reconciliation/differences/open` | List unresolved differences for support |
| `POST` | `/api/reconciliation/differences/{differenceId}/resolve` | Mark a difference resolved |

CSV files must have a header containing reference, amount, and status columns.
Accepted reference headers are `Reference`, `PaymentReference`, and
`SettlementReference`; accepted amount headers are `Amount` and `Total`; status
headers are `Status` and `PaymentStatus`. Amounts use invariant-culture decimal
format.

During settlement import, Reconciliation uses the latest persisted
`PaymentHistoryEvent` status for each payment when available, falling back to
the payment row for older records with no event history. Status values are
normalized before comparison: successful values such as
`Completed`, `Success`, and `Paid` map to `PAID`; `Failed`, `Rejected`, and
`Failure` map to `FAILED`. A `FAILED` settlement record and a `Failed` PayLink
payment match when their amounts also match. Missing/unknown payment references,
duplicate settlement references, status mismatches, amount mismatches, and
PayLink payments missing from the file are recorded as open differences.

## Running with Docker Compose

Copy `.env.example` to `.env`, replace the placeholder passwords/secrets with
local values, then run:

```powershell
docker compose up --build
```

Compose starts SQL Server, RabbitMQ, the API, and biller mocks. RabbitMQ's
management UI is exposed on `http://localhost:15672`. Do not use the example
placeholder secrets outside local development.

## Design-pattern note

`PaymentHistoryEvent` is the event subject. `PaymentNotificationObserver` acts
as an Observer: it reacts to committed terminal payment events and creates
channel-specific notification work without coupling payment processing to
delivery. This keeps provider failures and retry delays out of the payment
request and wallet transaction.
