# Implemented Design Patterns

This inventory documents patterns that are present in the current source, not
patterns proposed for future work. Historical prompts and AI responses are
quoted only where the checked-in [`prompt-log.md`](./prompt-log.md) or an
existing contemporaneous record provides evidence. A task description or
commit message is not presented as a verbatim AI conversation.

## Pattern-to-module map

| Pattern | Module(s) | Main implementation | Folder |
|---|---|---|---|
| Adapter | Biller Integration; Payments | `IBillerProviderAdapter`, `IPaymentBillerAdapter`, `ElectroCoAdapter`, `AquaCoAdapter`, `TopUpNetAdapter`, `PaymentBillerAdapter` | `src/PayLink.Api/Modules/BillerIntegration/Infrastructure/Adapters/`; `src/PayLink.Api/Modules/Payments/Application/Interfaces/` |
| Factory | Biller Integration | `IBillerAdapterFactory`, `BillerAdapterFactory` | `src/PayLink.Api/Modules/BillerIntegration/Application/Interfaces/`; `Infrastructure/Adapters/` |
| Strategy | Fees and Commissions | `IFeeCalculationStrategy`, `FixedFeeStrategy`, `PercentageFeeStrategy`, `TieredFeeStrategy`, `PromotionalFeeStrategy` | `src/PayLink.Api/Modules/FeesAndCommissions/Domain/` |
| State | Payments | `Payment`, `PaymentStateBehavior`, `IPaymentStateBehavior`, state behavior implementations | `src/PayLink.Api/Modules/Payments/Domain/`; entity in `src/PayLink.Api/Data/Entities.cs` |
| Chain of Responsibility | Payments | `IFraudCheckChain`, `FraudCheckChain`, `BlockedAccountFraudCheck`, `VelocityFraudCheck`, `DailyLimitFraudCheck` | `src/PayLink.Api/Modules/Payments/Application/Services/FraudChecks/` |
| Observer | Notifications observing payment history | `PaymentNotificationObserver`, `PaymentHistoryEvent`, `NotificationWorker` | `src/PayLink.Api/Modules/Notifications/Application/Services/`; `PaymentHistoryEvent` is defined in `src/PayLink.Api/Data/Entities.cs` |

`CreatePaymentRequest`, `ResolveDifferenceRequest`, and similar request DTOs
are not claimed as the Command pattern: they carry data but do not implement
an independent command dispatcher/handler abstraction.

## Adapter

- **Original problem and rationale:** Billers use different protocols and
  payloads (ElectroCo REST/JSON, AquaCo SOAP/XML, TopUpNet asynchronous REST).
  Payment Processing needs a stable contract and must not contain provider
  serialization, status mapping, or transport details.
- **Historical evidence:** Commit `0f2c948` introduced the biller catalog and
  provider integration. Commit `32a67c7` later changed ElectroCo's protocol
  behind the existing adapter boundary. The original exact AI prompt and
  response for the initial adapter work are not preserved in the prompt log.
- **Human critique:** The boundary localizes provider-specific behavior, but
  adapter semantics must be conservative: ambiguous failures map to `Unknown`,
  not confirmed failure. The common interface's default status query returns
  `Unknown`, which is safe but means a provider without a definitive query
  cannot automatically resolve an uncertain payment.
- **Final implementation:** `ElectroCoAdapter`, `AquaCoAdapter`, and
  `TopUpNetAdapter` implement the provider `IBillerProviderAdapter`.
  `PaymentBillerAdapter` implements the Payments `IPaymentBillerAdapter`
  contract and translates the integration result into the Payments outcome
  contract. Internal callers receive `decimal` EGP amounts; only the
  ElectroCo adapter handles integer piasters and request signatures.
- **Advantages and trade-offs:** Protocol changes stay behind provider
  adapters and provider tests. Each adapter still requires explicit DI
  registration, configuration, mock behavior, and contract tests; the boundary
  does not guarantee that an external provider's undocumented behavior is
  correct.

## Factory

- **Original problem and rationale:** Choose the registered adapter from the
  persisted biller's `AdapterKey` without a provider-specific switch in
  Payment Processing.
- **Historical evidence:** `BillerAdapterFactory` arrived with the initial
  integration work (`0f2c948`). A specific original AI prompt/answer was not
  found in the checked-in prompt history.
- **Human critique:** Key normalization and duplicate-key rejection are
  important because silently selecting one duplicate registration would make
  provider routing nondeterministic. The factory only resolves registered
  adapters; it does not provision catalog rows.
- **Final implementation:** `BillerAdapterFactory` builds a
  case-insensitive dictionary using trimmed keys, rejects missing/duplicate
  keys, and exposes `GetAdapter` and `TryGetAdapter` through
  `IBillerAdapterFactory`.
- **Advantages and trade-offs:** Resolving a provider is centralized and
  straightforward to test. Registration remains explicit rather than
  plugin-discovered, so adding a provider requires a composition-root change.

## Strategy

- **Original problem and rationale:** Fixed, percentage, tiered, and
  promotional fee calculations vary independently. Each algorithm and its
  configuration validation belongs in a dedicated strategy rather than a
  growing conditional in payment orchestration.
- **Historical evidence:** The existing
  [`person1-strategy-pattern.md`](./person1-strategy-pattern.md) records the
  RED/GREEN/REFACTOR commits, a verbatim prompt excerpt, and the limits of the
  available historical transcript. It documents that no complete production
  fee implementation existed before the Strategy work.
- **Human critique:** The refactor still parses tier configuration on both
  validation and calculation paths. That is a small cost, not a financial
  correctness issue. Promotions are separate persisted eligibility records,
  not ordinary fee-rule strategies.
- **Final implementation:** `FeesAndCommissionsService` selects an
  `IFeeCalculationStrategy` using the persisted `FeeRuleType`; the four
  implementations own calculation and validation behavior. Existing payments
  retain persisted fee/total snapshots when rules change.
- **Advantages and trade-offs:** Algorithms are isolated and unit-testable.
  Adding a strategy requires a type, registration, persistence validation,
  and tests; it is not an open-ended runtime plugin system.

## State

- **Original problem and rationale:** Payment transitions must reject invalid
  lifecycle changes and keep terminal behavior consistent across retries,
  callbacks, and reconciliation.
- **Historical evidence:** Commit `9abb093` is titled
  `refactor: implement payment state behavior pattern`. The prompt log records
  the payment task's requirement to use the existing State Pattern and the
  implementation outcome; it does not preserve a verbatim AI response.
- **Human critique:** The state behavior is intentionally pure and validates
  transitions; financial side effects remain in the payment pipeline. This
  separation is essential: a valid state transition alone does not capture or
  release wallet funds.
- **Final implementation:** `Payment.CanTransitionTo` and `Payment.TransitionTo`
  in `Data/Entities.cs` delegate to `PaymentStateBehavior`, which maps each
  `PaymentState` to an `IPaymentStateBehavior`. Completed, Rejected, and
  Refunded are terminal; Unknown can remain Unknown or resolve to Completed or
  Failed.
- **Advantages and trade-offs:** Transition rules are centralized and tested
  independently of orchestration. The state implementations are small
  internal classes rather than public framework abstractions.

## Chain of Responsibility

- **Original problem and rationale:** Payment admission has independent fraud
  checks (account block, velocity, and daily limit). A rejection must stop
  processing before funds are held.
- **Historical evidence:** Commit `65227d3` is titled
  `feat: add fraud check chain and tests`. No verbatim original prompt or AI
  response for this pattern was found in the checked-in prompt log.
- **Human critique:** Ordering is financially meaningful and must not depend
  on DI enumeration. The current chain enforces a fixed list of required
  checks; it is not an arbitrary configurable rule engine.
- **Final implementation:** `FraudCheckChain` orders
  `BlockedAccountFraudCheck`, `VelocityFraudCheck`, then
  `DailyLimitFraudCheck`, checks cancellation between handlers, and propagates
  a rejection exception to stop the pipeline.
- **Advantages and trade-offs:** Checks can be tested and changed separately,
  with a deterministic order. Adding or reordering checks requires an explicit
  code change and corresponding tests.

## Observer

- **Original problem and rationale:** Payment outcome notifications must be
  delivered asynchronously and must not block or roll back payment settlement.
- **Historical evidence:** The Batch 3 entry in
  [`prompt-log.md`](./prompt-log.md) records the requirement to observe
  committed payment history, avoid stale Unknown notifications, and add
  concurrent deduplication. It records an implementation summary and tests,
  not a verbatim model response.
- **Human critique:** This is a durable-event observer, not an in-memory
  callback attached to the payment transaction. The database event is the
  recoverable source; RabbitMQ is a wake-up transport. Because publishing is
  at-least-once, sender-side idempotency is best-effort when an external
  provider lacks native idempotency support.
- **Final implementation:** `PaymentNotificationObserver` reads ordered
  `PaymentHistoryEvent` rows, creates channel-specific `Notification` records,
  and publishes notification IDs. A unique event/channel index and SQL
  recovery polling prevent lost work and deduplicate concurrent observation.
  `NotificationWorker` processes the durable rows.
- **Advantages and trade-offs:** Notifications are isolated from financial
  processing and recoverable after broker or worker failures. The event is
  eventually observed, not synchronously delivered, and external senders may
  duplicate a send in the narrow provider-accepted/SQL-not-recorded crash
  window.

## Evidence and limits

The pattern implementations and associated tests are in the linked source
folders and the `tests/PayLink.Tests` project. This document distinguishes
checked-in Git history and prompt-log records from unavailable chat transcripts;
it does not invent original code, prompts, or AI answers.
