# Payment Processing, States, and Fraud Checks

This document describes the payment implementation currently in the repository.
The project brief is a requirement, not evidence that a feature is implemented.
The payment application service is not currently exposed as an HTTP endpoint;
see [Payment-related API reference](./payment-api-reference.md).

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
terminal and must not be refunded merely because a response was missed. The
implementation has no reconciliation or settlement-file module, so resolution
from a settlement file is not available today.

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
| 1 | Blocked account | Rejects an active administrative or temporary block. | `account_blocked` |
| 2 | Velocity | Counts earlier non-rejected payments for the customer in the 60-second window. If five are already present, rejects the current (sixth or later) attempt and creates a 10-minute temporary account block. | `velocity_limit_exceeded` |
| 3 | Daily limit | Adds this payment's `Amount` to the customer's non-rejected payment amounts in the UTC calendar day and rejects only if the configured verification-level daily cap would be exceeded. A total exactly equal to the cap is allowed. | `daily_limit_exceeded` |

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

The current internal entry point is `IPaymentProcessingService.CreatePaymentAsync`
with `CreatePaymentRequest`; these are application DTOs, not an HTTP request
contract.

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
5. **Validate the biller and calculate the fee.** The pipeline resolves the
   persisted service, biller, adapter key, active state and amount bounds. It
   calculates and persists the fee and total. A failed pre-hold validation
   rejects the payment without a hold.
6. **Hold funds.** The Accounts and Wallet service reserves the persisted total
   (amount plus fee). A successful hold is followed by `FundsHeld`. If available
   funds are insufficient, the attempt is rejected and no biller request is
   made. The wallet outcome service owns balance/ledger mutations.
7. **Dispatch.** After preparing the biller inputs, the payment transitions to
   `SentToBiller` and the adapter receives the PayLink reference, service,
   amount, total, currency, and inputs. The same reference is reused for retries.
8. **Apply a definitive outcome.** Success transitions to `Completed`, captures
   the hold, and processes an agent commission when applicable. A confirmed
   refusal transitions through `Failed`, releases the hold, then transitions to
   `Refunded`. These money movements are idempotent and recorded through the
   wallet/ledger service.
9. **Handle deferred acceptance and callbacks.** An adapter's `Pending` result
   leaves the payment in `SentToBiller` with the hold active. TopUpNet callbacks
   are authenticated by the signed raw request body and can resolve a payment
   in `SentToBiller` or `Unknown`. Success captures the hold; failure releases
   it. Provider event IDs are deduplicated, late callbacks are recorded as
   ignored, and applying a callback cancels outstanding retries.
10. **Handle uncertainty and retry.** A timeout (default 10 seconds), caller
    cancellation after dispatch, adapter exception, missing result, or
    ambiguous provider response becomes `Unknown`, retaining the hold. A
    persisted retry worker polls every five seconds and processes due attempts.
    If still unknown, it retries after 1, 5, and 15 minutes (each delay follows
    the preceding unresolved attempt). After the third unresolved retry, it
    marks the payment as awaiting reconciliation and stops automatic retries.
    Reconciliation is not implemented, so the hold remains pending; no
    in-repository process resolves it after the retries are exhausted.
11. **Return a result.** The internal outcome contains payment ID, reference,
    state, amount, fee, and total. A replay returns the stored result rather than
    recalculating it.

The pipeline intentionally does not re-dispatch `SentToBiller` or `Unknown`
payments on an idempotency replay. It can repair incomplete wallet outcomes for
`Completed` or `Failed` records without repeating a capture or release.

## Notifications currently triggered by payment processing

The synchronous/retry confirmed-failure path queues an SMS using
`PaymentFailedWithReason`; notification delivery is asynchronous and retries
failed sends three times before marking the message `UNDELIVERED`.

The payment pipeline does **not** currently queue a success notification or a
push notification on completion. The TopUpNet callback failure path also does
not queue the payment-failure SMS. Generic notification endpoints and senders
exist, but they do not make those payment-triggered notifications available.

## Known implementation gaps and boundaries

- There are no HTTP routes for payment creation, bill inquiry, payment status,
  payment history, or manual payment retry. `CreatePaymentRequest` is not an
  exposed REST contract.
- Direct-payment `BillerInputs` contribute to the idempotency fingerprint but
  are not persisted or passed to the execution pipeline. Inquiry-based inputs
  are loaded from the persisted inquiry. This current limitation is described
  in [payment-idempotency.md](./payment-idempotency.md).
- No NetCo batch adapter, settlement-file ingestion, or reconciliation report
  implementation is present. `Unknown` records can be flagged as awaiting
  reconciliation, but no implemented process resolves them from a settlement
  file.
- Completed-payment refund requests and privileged approval are a separate
  Accounts and Wallet flow. `Refunded` in this payment state machine means that
  a failed payment's hold was released; it is not the result of the separate
  completed-payment refund request.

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
