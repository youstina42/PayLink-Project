# ADR 0001: Event processing for Notifications and Reconciliation

- **Status:** Accepted — team review confirmed
- **Date:** 2026-12-14
- **Decision owners:** PayLink project team

## Context

Payment completion and failure must be communicated without allowing an SMS,
email, or push-provider outage to change a payment result. Notifications also
need retry state that survives application restarts. Reconciliation must
compare biller settlement rows with PayLink payments and retain differences for
support review.

The existing application stores payment state transitions in SQL Server and is
run through Docker Compose. No provider credentials or team-approved broker
contract were present in the repository when this ADR was drafted.

## Decision

1. Treat committed `PaymentHistoryEvent` rows as the durable source of payment
   events. A background Observer reads terminal `Completed` and `Failed`
   transitions after payment transactions commit.
2. Persist notification requests in SQL Server before attempting broker
   publication. Use RabbitMQ as a durable notification wake-up queue, with SQL
   polling as the recovery path.
3. Keep payment processing independent of notification delivery. Notification
   provider failures update only notification retry state.
4. Import settlement CSV data through the Reconciliation module, compare
   normalized status and amount by payment reference using the latest persisted
   `PaymentHistoryEvent` where available, and persist the report and differences
   for later support review.
5. Run the API worker and RabbitMQ using the existing Compose deployment.
   Provider adapters remain replaceable; current adapters simulate delivery.
6. Require JWT bearer authentication with the `Admin`, `Support`, or
   `SupportEmployee` role for reconciliation operations. Keep settlement-file
   import manual through the API.

## Consequences

- Payment requests do not synchronously call notification providers or the
  broker.
- SQL Server and RabbitMQ outages do not silently discard already persisted
  notification work; the worker retries broker connections and polls SQL.
- Delivery is at least once, so real provider adapters should support
  idempotency keys where available.
- Automatic payment-event delivery uses mobile numbers for SMS, optional
  customer email addresses, and customer IDs for push routing. Device-token
  management is not part of the current customer model.
- The accepted project scope uses simulated provider adapters and manual
  settlement imports. Live provider integration and push-device token
  management remain required before production delivery.

## Alternatives considered

- **Send notifications from the payment request:** rejected because provider
  latency or failure could delay or interfere with payment completion.
- **Publish only to RabbitMQ:** rejected because broker downtime between the
  payment commit and publication could lose the event.
- **Run reconciliation only as a scheduled job:** deferred because settlement
  delivery and scheduling contracts are not defined; imports are currently
  initiated through the API.

## Review checklist

- [x] Team review of the architecture decision.
- [x] Confirm RabbitMQ, simulated delivery adapters, and manual settlement imports
      as the scope for this project.
- [ ] Select and configure production SMS, email, and push providers if live
      delivery is required.
- [x] Add optional customer email addresses for automatic email notifications.
- [ ] Add device-token registration if real push-provider delivery is required.
- [ ] Define scheduled imports only if the biller settlement contract requires
      them.
