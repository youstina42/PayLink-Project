# Payment Processing, States, and Fraud Checks

This document describes the payment implementation currently in the repository.
The project brief is a requirement, not evidence that a feature is implemented.
The payment application service is exposed through the Payments HTTP endpoints;
see [Payment-related API reference](./payment-api-reference.md) and the
[production endpoint inventory](./api-endpoint-inventory.md).

## Payment state machine

`Payment.State` is persisted as a string and validated through the State pattern:
the current state behavior decides whether a requested transition is allowed.
The complete transition graph is in
[Payment_State_Diagram.md](./design/Payment_State_Diagram.md).

| From | Event / guard | To | Financial effect |
|---|---|---|---|
| `Initiated` | Fraud, biller/service, adapter and fee checks pass; wallet hold succeeds | `FundsHeld` | Payment total is held |
| `Initiated` | Fraud rejection, invalid/unavailable biller or adapter, fee rejection, or insufficient funds | `Rejected` | No hold is created |
| `FundsHeld` | Dispatch request is prepared and submitted to the adapter | `SentToBiller` | Hold remains active |
| `SentToBiller` | Biller confirms success, synchronously or by callback | `Completed` | Hold is captured |
| `SentToBiller` | Biller definitively refuses, synchronously or by callback | `Failed` then `Refunded` | Hold is released after confirmed failure |
| `SentToBiller` | Timeout, cancellation, exception, missing or ambiguous result | `Unknown` | Hold remains active; retry is scheduled |
| `SentToBiller` | Adapter reports deferred acceptance (`Pending`) | `SentToBiller` | Hold remains active while awaiting callback |
| `Unknown` | Retry remains inconclusive | `Unknown` | Hold remains active |
| `Unknown` | Later callback or retry confirms success | `Completed` | Hold is captured |
| `Unknown` | Later callback or retry confirms failure | `Failed` then `Refunded` | Hold is released |
| `Failed` | Confirmed failure hold release completes | `Refunded` | Held funds return to the wallet |

`Completed`, `Rejected`, and `Refunded` are terminal. `Failed` is an intermediate
state in the wallet-outcome workflow, not a terminal state. `Unknown` is not
terminal and must not be refunded merely because a response was missed.
Settlement-file reconciliation can resolve `Unknown` payments only when a
settlement row matches the payment amount and an independent, non-resubmitting
biller status query confirms `PAID` or `FAILED`. Otherwise, funds remain held
and the row is recorded as an unresolved or conflicting difference for review.

The brief lists fraud rejection and insufficient funds as `Initiated` rejection
reasons. The implementation also rejects before a hold when the catalog entry,
adapter, or fee calculation is unavailable or invalid. These use the same
allowed `Initiated -> Rejected` transition.

## Fraud Chain of Responsibility

`FraudCheckChain` owns a fixed execution order. It does not rely on dependency
injection registration order and stops at the first rejection by throwing
`FraudCheckRejectedException`. The payment service persists the rejection and
its history event; the fee/funds/biller pipeline is not run for that request.

| Order | Check | Behavior | Rejection code |
|---:|---|---|---|
| 1 | Blocked account | Rejects an active administrative or temporary block. Expired temporary blocks clear stale blocked status only when the latest block on the account is expired (never weakening a newer manual block). | `account_blocked` |
| 2 | Velocity | Counts earlier non-rejected payments for the customer in the configurable window (default 60 seconds). If the threshold (default 5) is already met, rejects the current attempt, creates a temporary block (default 10 minutes), and writes an atomic `AccountVelocityBlocked` audit entry. | `velocity_limit_exceeded` |
| 3 | Daily limit | Adds this payment's `Amount` to today's in-flight (`Initiated`, `FundsHeld`, `SentToBiller`), `Unknown`, and `Completed` payment amounts in the UTC calendar day (excluding `Rejected`, `Failed`, and `Refunded`) and rejects only if the configured verification-level daily cap would be exceeded. Consistent with `AccountsAndWalletService`. | `daily_limit_exceeded` |

The fraud context uses the payment's customer ID, payment ID, base amount, and
creation timestamp. `Rejected` payments and the current payment are excluded
from the historical sums/counts. Basic and Verified limit values are read from
persisted `LimitRule` rows. The daily fraud check uses the payment amount before
the fee, whereas the wallet hold reserves the amount plus fee.

The checks are serialized per customer in the payment service; SQL Server also
locks the account row while the new payment and idempotency key are evaluated.
This prevents concurrent requests from bypassing the configured velocity or
daily-limit check.

## End-to-end processing

The Payments application entry point is `IPaymentProcessingService.CreatePaymentAsync`
with `CreatePaymentRequest`; `POST /api/payments` exposes this flow through the
HTTP request contract described in the
[payment API reference](./payment-api-reference.md).

1. **Validate and identify the request.** The service validates the request,
   normalizes the idempotency key (trimmed, invariant lowercase, length checked),
   resolves effective biller inputs, and calculates a deterministic fingerprint
   over the customer, service, amount, agent, and effective inputs.
2. **Resolve a replay before creating another payment.** A matching key,
   customer, and fingerprint returns the stored `PaymentResult` with
   `IsReplay = true`. Reuse for another customer or a different fingerprint
   throws `PaymentIdempotencyConflictException`. The key's database uniqueness
   constraint handles cross-process races; only one new payment can own it.
3. **Persist the new attempt.** A new request persists an `Initiated` payment and
   its idempotency key. A persisted `Initiated -> Rejected` fraud decision is
   also replayable and does not repeat the fraud side effect.
4. **Run fraud checks.** The ordered checks above run before fee calculation,
   wallet movement, or biller dispatch. A rejection is returned as the new
   payment's result; it has no wallet hold.
5. **Validate biller, required inputs, and fee.** The pipeline resolves the
   persisted service, biller, adapter key, active state and amount bounds, and
   validates persisted required fields (`REQUIRED_FIELDS`) against merged inquiry
   and direct `BillerInputsJson` values before touching the wallet. It then
   calculates and persists the fee and total. Any pre-hold failure rejects the
   payment (`Initiated -> Rejected`) without creating a hold.
6. **Hold funds.** The Accounts and Wallet service reserves the persisted total
   (amount plus fee) using canonical `WALLETS -> PAYMENTS` lock ordering and
   database-side ledger aggregation. A successful hold is followed by `FundsHeld`.
   If available funds are insufficient, the attempt is rejected and no biller
   request is made.
7. **Dispatch.** After preparing the biller inputs and any provider reference,
   the payment transitions to `SentToBiller` and the adapter receives the PayLink
   reference, service, amount, total, currency, inputs, and provider reference.
8. **Apply a definitive outcome.** Success transitions to `Completed`, persists
   any returned `ProviderReference`, captures the hold, and then processes agent
   commission outside the customer capture transaction so commission failures
   never roll back a confirmed payment and remain durably recoverable via
   `RepairCompletedOutcomeAsync` / `RepairPendingAgentCommissionsAsync`. A
   confirmed refusal transitions through `Failed`, releases the hold, then
   transitions to `Refunded`. Every `PaymentHistoryEvent` receives a monotonic
   `SequenceNumber` for deterministic transition ordering even under identical
   timestamps.
9. **Handle deferred acceptance and callbacks.** An adapter's `Pending` result
   persists any `ProviderReference` and leaves the payment in `SentToBiller`
   with the hold active. TopUpNet callbacks enforce a 64 KiB body limit, verify
   HMAC-SHA256 signatures and replay window with sanitized failure logging,
   deduplicate `ProviderEventId` across concurrent contexts, persist and audit
   unknown payment references (`UNKNOWN_REFERENCE`), and distinguish harmless
   duplicate terminal callbacks (`IGNORED_DUPLICATE_TERMINAL`) from conflicting
   terminal outcomes (`CONFLICT_TERMINAL` + `CallbackOutcomeConflict` audit)
   without altering terminal state or moving money.
10. **Handle uncertainty and status-query retries.** A timeout (default 10
    seconds), caller cancellation after dispatch, adapter exception, missing
    result, or ambiguous provider response becomes `Unknown`, retaining the hold.
    A persisted retry worker polls every five seconds using `TimeProvider`,
    executes due retries via `IPaymentBillerAdapter.QueryStatusAsync` (status queries
    rather than payment resubmission), and recovers any missing agent commissions.
    Retry delays and max attempts are configurable via `PaymentsOptions`
    (defaults: 3 attempts at 1, 5, and 15 minutes). In-flight `Unknown` payments
    continue retrying even if their biller or service is later disabled, and
    `Pending` status responses keep the payment `Unknown` until confirmed or
    retries are exhausted (at which point `AwaitingReconciliation = true` is set
    without automatic refund).
11. **Return a result.** The internal outcome contains payment ID, reference,
    state, amount, fee, and total. A replay returns the stored result rather than
    recalculating it.

The pipeline intentionally does not re-dispatch `SentToBiller` or `Unknown`
payments on an idempotency replay. It can repair incomplete wallet outcomes for
`Completed` or `Failed` records without repeating a capture or release.

## Notifications triggered by payment processing

`PaymentNotificationObserver` observes persisted `PaymentHistoryEvents` (ordered
by `At, SequenceNumber`) for `Completed`, `Failed`, and initial `Unknown`
transitions and persists deduplicated SMS, email (when configured), and push
notification records. It then attempts asynchronous RabbitMQ publication for
`NotificationWorker`'s queue consumer; database polling recovers failed
publishes, but delivery is not guaranteed. Post-migration history rows receive a
monotonic `SequenceNumber` from SQL Server sequence `PaymentHistorySequence`,
while pre-migration historical rows retain `SequenceNumber = NULL` (avoiding
fabricated GUID-clustered identity ordering) and can be ordered via
`PaymentHistoryOrdering.Order(...)` using persisted `FromState -> ToState`
links when timestamps match. Failed sends are retried three times and may
ultimately be marked `UNDELIVERED`.

## Known implementation gaps and boundaries

- HTTP routes exist for payment creation, bill inquiry, payment status, payment
  history, refunds, and reconciliation import/review. There is no HTTP manual
  payment-retry endpoint; retries are handled by the background worker.
- Reconciliation resolves `Unknown` payments only when an amount-matching
  settlement row is confirmed by an independent, non-resubmitting biller status
  query returning `PAID` or `FAILED`; otherwise funds remain held and the
  difference remains available for review. Production SFTP/HTTPS settlement
  connectors are not implemented; the configured automated source is
  filesystem-based.
- Completed-payment refund requests and privileged approval are a separate
  Accounts and Wallet flow (with filtered unique DB protection against duplicate
  active `PENDING`/`APPROVED` requests per payment). `Refunded` in this payment
  state machine means that a failed payment's hold was released.
- In-process payment concurrency locks use reference-counted
  `KeyedConcurrencyGate<TKey>` cleanup to prevent unbounded lock dictionary growth.

## Implementation references

- Payment service and idempotency:
  [PaymentProcessingService.cs](../src/PayLink.Api/Modules/Payments/Application/Services/PaymentProcessingService.cs)
- Execution, holds, retry outcomes and failure-notification enqueue:
  [PaymentExecutionPipeline.cs](../src/PayLink.Api/Modules/Payments/Application/Services/PaymentExecutionPipeline.cs)
- State transition guards:
  [PaymentStateBehaviors.cs](../src/PayLink.Api/Modules/Payments/Domain/PaymentStateBehaviors.cs)
- Fraud order:
  [FraudCheckChain.cs](../src/PayLink.Api/Modules/Payments/Application/Services/FraudChecks/FraudCheckChain.cs)
- Callback resolution:
  [TopUpNetCallbackHandoff.cs](../src/PayLink.Api/Modules/BillerIntegration/Infrastructure/Callbacks/TopUpNetCallbackHandoff.cs)
