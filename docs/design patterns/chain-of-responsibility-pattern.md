# Chain of Responsibility Pattern: Payment Fraud Checks

This document describes the Chain of Responsibility Pattern as implemented in the Payments module. It is based on the checked-in source, tests, and pattern inventory. It does not invent a verbatim original AI prompt or response where none is preserved.

## 1. Problem

Before a payment proceeds to funds holding and biller dispatch, PayLink must evaluate independent fraud/admission checks. The current checks cover blocked accounts, rapid payment velocity, and daily payment limits. A rejection must stop the payment pipeline before funds are held.

Putting all checks into one large conditional method would mix separate rules, make individual checks harder to test, and make the order less visible. Relying on dependency-injection enumeration order would also make a financially meaningful execution order implicit.

The Chain of Responsibility Pattern gives each check a common contract and runs the checks in a defined sequence. The first check that rejects the payment stops further processing.

## 2. Original code and TDD RED

The pattern inventory records commit `65227d3` with the title `feat: add fraud check chain and tests`. The checked-in archive does not include the parent commit's source tree or a RED-stage diff, so it cannot establish the exact code that existed before the chain was introduced.

The pattern inventory explicitly states that no verbatim original prompt or AI response for this pattern was found in the checked-in prompt log. No previous monolithic conditional or RED-stage implementation is quoted here.


## 3. AI response and implementation history

The pattern inventory records commit `65227d3` as `feat: add fraud check chain and tests`.

The final implementation is in:

- `Payments/Application/Interfaces/IFraudCheck.cs`
- `Payments/Application/Interfaces/IFraudCheckChain.cs`
- `Payments/Application/Services/FraudChecks/FraudCheckChain.cs`
- `Payments/Application/Services/FraudChecks/BlockedAccountFraudCheck.cs`
- `Payments/Application/Services/FraudChecks/VelocityFraudCheck.cs`
- `Payments/Application/Services/FraudChecks/DailyLimitFraudCheck.cs`
- `Payments/Domain/Fraud/PaymentFraudContext.cs`
- `Payments/Domain/Fraud/FraudCheckRejectedException.cs`

The `FraudCheckChain` receives registered checks, validates that all required check names exist, and builds its own ordered list. It does not rely on the enumeration order supplied by dependency injection.

## 4. Critique and corrections

### Order and short-circuit behavior

- **Observed decision:** the order is explicit: Blocked Account, Velocity, then Daily Limit.
- **Observed behavior:** the chain checks cancellation before each handler and awaits each check sequentially.
- **Observed behavior:** a rejected check throws `FraudCheckRejectedException`; the exception stops the chain and prevents the payment from proceeding.
- **Human critique:** ordering is financially meaningful. An active account block must be checked first, and the chain must not silently change order because the DI registration sequence changed.
- **Observed limitation:** the chain keeps only the known required checks in its fixed order. It is not an arbitrary configurable rule engine, and extra registered checks are not automatically appended.

### Individual checks

- **`BlockedAccountFraudCheck`** rejects an account with an active block. It also catches active temporary velocity blocks.
- **`VelocityFraudCheck`** detects repeated payment attempts within the configured time window and applies a temporary 10-minute block when the threshold is exceeded.
- **`DailyLimitFraudCheck`** enforces the daily amount limit associated with the customer's verification level.
- The tests cover UTC-day boundaries, excluded rejected payments, exact daily-limit boundaries, the current payment not being counted twice, and temporary block expiry.
- The chain only evaluates admission rules. It does not hold funds, dispatch a biller payment, or change the payment's financial state.

## 5. Final implementation

### Responsibilities

- **`IFraudCheck`** defines the common check contract, including its stable `Name` and asynchronous evaluation.
- **`IFraudCheckChain`** exposes `EvaluateAsync(PaymentFraudContext)`.
- **`FraudCheckChain`** verifies required check registrations and executes them in a fixed order.
- **`BlockedAccountFraudCheck`** enforces active account blocks.
- **`VelocityFraudCheck`** evaluates rapid attempts and temporary velocity blocking.
- **`DailyLimitFraudCheck`** enforces verification-level daily limits.
- **`PaymentFraudContext`** supplies the payment/customer context required by the checks.
- **`FraudCheckRejectedException`** represents a fraud/admission rejection that stops the chain.

```mermaid
classDiagram
    class IFraudCheck {
        <<interface>>
        +Name string
        +EvaluateAsync(context, cancellationToken)
    }
    class BlockedAccountFraudCheck
    class VelocityFraudCheck
    class DailyLimitFraudCheck
    class IFraudCheckChain {
        <<interface>>
        +EvaluateAsync(context, cancellationToken)
    }
    class FraudCheckChain {
        -checks IReadOnlyList~IFraudCheck~
        +EvaluateAsync(context, cancellationToken)
    }
    IFraudCheck <|.. BlockedAccountFraudCheck
    IFraudCheck <|.. VelocityFraudCheck
    IFraudCheck <|.. DailyLimitFraudCheck
    IFraudCheckChain <|.. FraudCheckChain
    FraudCheckChain o--> IFraudCheck : executes in explicit order
```

The execution sequence is:

```mermaid
flowchart TD
    A[Payment admission] --> B[Blocked account check]
    B -->|Pass| C[Velocity check]
    B -->|Reject| X[Stop payment pipeline]
    C -->|Pass| D[Daily limit check]
    C -->|Reject| X
    D -->|Pass| E[Continue payment processing]
    D -->|Reject| X
```

## 6. Benefits and trade-offs

The pattern separates each fraud rule and makes the checks independently testable. The explicit order makes the execution deterministic and ensures the first rejection stops the payment before funds are held. New checks can be added without putting every rule into one large method.

The current chain is deliberately fixed rather than dynamically configurable. Adding or reordering a required check needs a code change, a stable check name, registration, and tests. The chain also does not replace idempotency, concurrency control, or the financial transaction workflow.

## 7. Testing evidence

Focused tests in [`FraudCheckTests.cs`](../tests/PayLink.Tests/FraudCheckTests.cs) include:

- `Blocked_account_is_rejected_before_pipeline`
- `Unblocked_account_passes_blocked_account_check`
- `Basic_account_below_daily_limit_is_allowed`
- `Basic_account_exactly_at_daily_limit_is_allowed`
- `Basic_account_exceeding_daily_limit_is_rejected`
- `Verified_account_below_daily_limit_is_allowed`
- `Verified_account_exactly_at_daily_limit_is_allowed`
- `Verified_account_exceeding_daily_limit_is_rejected`
- `Payments_outside_relevant_utc_day_are_not_counted`
- `Rejected_payments_are_not_counted_toward_daily_limit`
- `Current_payment_is_not_counted_twice`
- `Five_payments_within_60_seconds_are_allowed_and_sixth_is_rejected_and_blocks_account`
- `Attempts_during_10_minute_block_are_rejected`
- `Attempt_after_velocity_block_expires_is_allowed_when_no_other_rule_blocks`
- `Fraud_chain_stops_on_first_failure`
- `Chain_is_registered_in_explicit_order`
- `Fraud_check_chain_is_resolved_from_di_in_explicit_order`

The same test file also covers idempotent replay, concurrent same-key requests, cancellation, and non-fraud exceptions during fraud evaluation.

## Related architecture documentation

The implemented-pattern inventory is in [`architecture-patterns.md`](./architecture-patterns.md). The payment lifecycle is described in [`payment-processing.md`](./payment-processing.md).
