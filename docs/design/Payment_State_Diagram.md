# Payment State Diagram: PayLink

```mermaid
stateDiagram-v2
    direction LR

    [*] --> Initiated: confirm payment (new idempotency key)

    Initiated --> FundsHeld: fraud and limits pass,<br/>available balance covers total,<br/>hold(total) succeeds
    Initiated --> Rejected: fraud / limit check fails,<br/>biller unavailable or insufficient balance

    FundsHeld --> SentToBiller: dispatch to biller adapter<br/>(live or asynchronous) or add to NetCo batch

    SentToBiller --> Completed: biller confirms immediately,<br/>success callback, batch result CSV success,<br/>or retry / settlement confirms success
    SentToBiller --> Failed: biller refuses, failed callback,<br/>batch result CSV failure,<br/>or retry / reconciliation reports failure
    SentToBiller --> Unknown: no response within 10s timeout<br/>(funds remain held)

    Unknown --> Unknown: retry finds no answer<br/>(1, 5 and 15 minutes)
    Unknown --> Completed: retry or settlement file<br/>confirms the biller received payment
    Unknown --> Failed: retry or settlement file<br/>confirms the biller refused payment

    Failed --> Refunded: release(hold) returns the total<br/>to the available balance<br/>with a ledger entry

    Completed --> [*]
    Rejected --> [*]
    Refunded --> [*]

    note right of Initiated
      A repeated request with the same
      idempotency key does not create
      a new payment or a second hold.
    end note

    note right of Unknown
      Uncertain payments are never refunded
      automatically: the hold stays until
      success or failure is confirmed.
    end note

    note right of Refunded
      Final states (Completed, Rejected,
      Refunded) cannot change. Duplicate or
      conflicting callbacks are logged and
      ignored; no money moves twice.
    end note
```

## Basis

The states and guards come from the payment life cycle in `docs/requirements.md` (US-07, US-19–US-21, US-23–US-34), the `PaymentState` enum and `Payment` operations in `docs/design/ClassDiagram.md`, and the `PAYMENTS.state` values in `docs/design/ER_Diagram.md`.

| State | Meaning | Wallet effect |
|---|---|---|
| `Initiated` | Payment created with a unique reference; checks in progress. | None |
| `FundsHeld` | Checks passed; the total is reserved before the biller is called. | Total moved from available to held |
| `SentToBiller` | Sent to the adapter or included in the NetCo batch; awaiting a result. | Total stays held |
| `Unknown` | No answer within the 10-second timeout; re-queried on a schedule. | Total stays held |
| `Failed` | Biller refused or settlement proved no payment was received. | Hold is released back to available |
| `Refunded` | Final state after the failed payment's hold has been released. | Hold released; ledger entry recorded |
| `Completed` | Final state after a confirmed payment. | Hold captured as a final charge |
| `Rejected` | Final state for invalid, blocked, unaffordable or unavailable requests. | No hold was created |

> A refund of a **completed** payment is a separate flow (US-08/US-09, FR-27): a `RefundRequest` is pending until support approves it, and the wallet is credited then. It does not change `PaymentState`; the `Refunded` state above applies only to payments that failed.
