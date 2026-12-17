# State Pattern: Payments

This document describes the State Pattern as implemented in the Payments module. It is based on the checked-in source, tests, and pattern inventory. It distinguishes the available commit/prompt-log evidence from historical source that is not included in the archive.

## 1. Problem

A payment moves through a defined lifecycle: Initiated, FundsHeld, SentToBiller, Completed, Rejected, Failed, Unknown, and Refunded. Not every transition is valid from every state. For example, a payment with an uncertain biller outcome must remain Unknown until a definitive outcome is established, while Completed, Rejected, and Refunded are terminal.

Scattering transition conditions across payment orchestration, callbacks, retries, and reconciliation would duplicate lifecycle rules and make it easier for one path to allow a transition that another path rejects.

The State Pattern centralizes transition behavior by mapping the current payment state to an object that defines which next states are allowed. The Payment entity delegates transition validation to that behavior. Financial side effects remain in the payment pipeline and related services.

## 2. Original code and TDD RED

The pattern inventory records commit `9abb093` with the title `refactor: implement payment state behavior pattern`. The checked-in archive does not include the parent commit's source tree or a RED-stage diff, so the exact previous implementation cannot be quoted or compared line by line.

The checked-in prompt log records the payment-processing requirement to use the existing State Pattern and valid transitions. It does not preserve a verbatim RED prompt or an AI response for the State implementation.

Therefore, this document does not claim that a particular old switch statement or conditional implementation was present unless it can be verified from the parent commit.

## 3. AI response and implementation history

The pattern inventory records commit `9abb093` as the State Pattern implementation/refactor commit. The payment-processing prompt required use of the existing State Pattern and valid transitions. The available records do not contain a verbatim AI response.

The final implementation is in:

- `Payments/Domain/PaymentState.cs`
- `Payments/Domain/PaymentStates.cs`
- `Payments/Domain/PaymentStateBehaviors.cs`
- `Data/Entities.cs` for the `Payment` entity delegation

`PaymentStateBehavior.From` maps each enum state to its corresponding behavior object. `Payment.CanTransitionTo` and `Payment.TransitionTo` delegate transition checks to that behavior.

## 4. Critique and corrections

### Transition rules and terminal states

- **Observed behavior:** Initiated can move to FundsHeld or Rejected.
- **Observed behavior:** FundsHeld can move to SentToBiller.
- **Observed behavior:** SentToBiller can move to Completed, Failed, or Unknown.
- **Observed behavior:** Unknown can remain Unknown as an idempotent no-op, or resolve to Completed or Failed.
- **Observed behavior:** Failed can move to Refunded.
- **Observed behavior:** Completed, Rejected, and Refunded are terminal states.
- **Human critique:** a valid state transition is not itself a financial operation. The State Pattern validates lifecycle changes; it does not capture funds, release holds, write ledger entries, or issue refunds. Those effects remain in the payment workflow and the owning financial services.

### Persistence and invalid values

- The persisted `Payment.State` remains a string for compatibility with existing consumers; `PaymentState` is the domain-level enum representation.
- `PaymentStateBehavior.TryFrom` requires an exact round-trip to a defined enum member name. This avoids accepting numeric strings or values with surrounding whitespace through permissive enum parsing.
- Undefined enum targets and invalid persisted state strings are rejected safely.
- State behavior implementations are internal classes and use singleton instances. They are not public extensibility points or a general state-machine framework.

## 5. Final implementation

### Responsibilities

- **`PaymentState`** defines the eight canonical payment lifecycle states.
- **`IPaymentStateBehavior`** defines the state identity and `CanTransitionTo` contract.
- **`PaymentStateBehavior`** maps a `PaymentState` to its behavior implementation and validates persisted string state names.
- **`InitiatedPaymentState`** permits FundsHeld and Rejected.
- **`FundsHeldPaymentState`** permits SentToBiller.
- **`SentToBillerPaymentState`** permits Completed, Failed, and Unknown.
- **`UnknownPaymentState`** permits Unknown, Completed, and Failed.
- **`FailedPaymentState`** permits Refunded.
- **`CompletedPaymentState`, `RejectedPaymentState`, and `RefundedPaymentState`** reject further transitions.
- **`Payment`** delegates transition checks to the behavior associated with its current state and applies a transition only when allowed.

```mermaid
stateDiagram-v2
    [*] --> Initiated
    Initiated --> FundsHeld
    Initiated --> Rejected
    FundsHeld --> SentToBiller
    SentToBiller --> Completed
    SentToBiller --> Failed
    SentToBiller --> Unknown
    Unknown --> Unknown: idempotent no-op
    Unknown --> Completed
    Unknown --> Failed
    Failed --> Refunded
    Completed --> [*]
    Rejected --> [*]
    Refunded --> [*]
```

The state behavior is intentionally separate from payment orchestration. A transition from Failed to Refunded must still be coordinated with the refund workflow and the relevant financial records.

## 6. Benefits and trade-offs

The State Pattern centralizes lifecycle rules and makes them independently testable. Retry, callback, and reconciliation paths can rely on the same transition validation instead of duplicating conditions. Terminal states and the special Unknown behavior are explicit.

The implementation adds several small internal classes and a mapping from enum values to behavior instances. Adding a state requires updating the enum, mapping, transition behavior, persistence compatibility, and tests. The pattern does not orchestrate financial side effects, guarantee that a caller has performed the correct wallet operation, or replace concurrency/idempotency controls.

## 7. Testing evidence

Focused tests in [`PaymentTests.cs`](../tests/PayLink.Tests/PaymentTests.cs) include:

- `Allowed_transition_moves_payment_to_the_next_state`
- `Unknown_to_unknown_is_an_allowed_idempotent_no_op`
- `Timeout_to_unknown_keeps_the_payment_unknown_and_never_refunds`
- `Unknown_retry_stays_unknown_without_refunding`
- `Disallowed_transition_is_rejected_and_state_is_unchanged`
- `Terminal_state_remains_unchanged_when_a_change_is_attempted`
- `MarkUnknown_is_rejected_from_states_without_an_unknown_transition`
- `Complete_moves_allowed_source_to_completed`
- `Fail_moves_allowed_source_to_failed_and_records_reason`
- `Refund_moves_failed_to_refunded`
- `Invalid_persisted_state_is_rejected_safely`
- `Undefined_enum_target_is_rejected`
- `CanTransitionTo_is_a_pure_check`
- `Refund_changes_only_the_state_and_does_not_touch_money_fields`

The test suite also checks that an invalid transition does not mutate unrelated payment data and that terminal states remain unchanged.

## Related architecture documentation

The implemented-pattern inventory is in [`architecture-patterns.md`](./architecture-patterns.md). The payment lifecycle and retry behavior are described in [`payment-processing.md`](./payment-processing.md).
