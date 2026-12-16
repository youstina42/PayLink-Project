# Payment State Diagram: PayLink

```mermaid
stateDiagram-v2
    direction LR

    [*] --> Initiated: new payment and idempotency key persisted

    Initiated --> FundsHeld: fraud and pre-hold validation pass;<br/>wallet holds amount plus fee
    Initiated --> Rejected: fraud or pre-hold validation fails;<br/>or wallet cannot hold funds

    FundsHeld --> SentToBiller: dispatch request is prepared<br/>and submitted to adapter

    SentToBiller --> Completed: biller confirms (direct response<br/>or callback); hold captured
    SentToBiller --> Failed: biller definitively refuses
    SentToBiller --> Unknown: timeout, cancellation, exception,<br/>missing or ambiguous result

    Unknown --> Unknown: retry remains inconclusive;<br/>hold remains active
    Unknown --> Completed: callback or retry confirms success;<br/>hold captured
    Unknown --> Failed: callback or retry confirms failure

    Failed --> Refunded: release(hold) returns the total<br/>to the available balance<br/>with a ledger entry

    Completed --> [*]
    Rejected --> [*]
    Refunded --> [*]

    note right of Initiated
      A repeated request with the same
      key and same request fingerprint
      replays the stored result. A reused
      key with different request data conflicts.
    end note

    note right of Unknown
      Uncertain payments are not refunded
      merely because a response was missed.
      Retries are scheduled after 1, 5, and
      15 minutes. The third unresolved retry
      flags awaiting reconciliation; the
      Reconciliation module resolves
      Unknown payments only when an
      amount-matching settlement row is
      confirmed by an independent,
      non-resubmitting biller status query
      returning PAID or FAILED. Otherwise,
      funds stay held and a difference is
      recorded for review.
    end note

    note right of Refunded
      Final states (Completed, Rejected,
      Refunded) cannot change. Duplicate or
      conflicting callbacks are logged and
      ignored; no money moves twice.
    end note

    note right of SentToBiller
      TopUpNet's accepted response remains
      in SentToBiller without a state transition
      until its signed callback.
      NetCo batch is not implemented; the
      Reconciliation module handles settlement
      files separately.
    end note
```

`Failed` is an intermediate state: once a definitive failure is known, the
wallet hold is released and the payment transitions to `Refunded`. `Rejected`
is final and represents a pre-hold rejection.

## State meanings

| State | Meaning | Wallet effect |
|---|---|---|
| `Initiated` | New payment and idempotency record persisted; fraud checks and pre-hold processing run. | None |
| `FundsHeld` | Validation passed and the payment total is reserved. | Total moved from available to held |
| `SentToBiller` | Request submitted or accepted for deferred processing. | Total stays held |
| `Unknown` | Result is uncertain; a retry is scheduled or reconciliation is awaited. | Total stays held |
| `Failed` | A definitive biller failure has been recorded, before release is finalized. | Hold is to be released |
| `Refunded` | Failed-payment hold was released; final state. | Hold released; ledger entry recorded |
| `Completed` | Final state after a confirmed payment. | Hold captured as a final charge |
| `Rejected` | Final pre-hold rejection (fraud, pre-hold validation, or insufficient funds). | No hold was created |

## Transition and implementation notes

- The transition guards are implemented in
  [PaymentStateBehaviors.cs](../../src/PayLink.Api/Modules/Payments/Domain/PaymentStateBehaviors.cs);
  invalid transitions raise `InvalidPaymentStateTransitionException`.
- The fraud chain runs **blocked account → velocity → daily limit** and halts
  on the first failure. See [payment-processing.md](../payment-processing.md)
  for its checks and exact rejection codes.
- `Unknown` is resolved by a later TopUpNet callback or biller retry, or by the
  Reconciliation module through its settlement-resolution boundary only when an
  amount-matching settlement row is confirmed by an independent, non-resubmitting
  biller status query returning `PAID` or `FAILED`. Otherwise, funds remain held
  and a difference is recorded for review.
- A refund of a **completed** payment is a separate Accounts and Wallet request
  and approval workflow. It does not change `PaymentState`; `Refunded` here is
  only the terminal result of releasing a failed payment's hold.
