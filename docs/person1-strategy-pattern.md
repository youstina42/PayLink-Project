# Person 1 — Strategy Pattern: Fees and Commissions

This document describes the Strategy Pattern as implemented in the FeesAndCommissions module. It is based on the checked-in source, the TDD commits, and the recorded Copilot prompts. It does not claim that a complete fee implementation existed before the Strategy Pattern work.

## 1. Problem

PayLink calculates fees using different algorithms: a fixed amount, a percentage with a minimum, amount tiers, or a zero-fee promotion. Putting every algorithm in payment orchestration or one growing calculation method would couple payment processing to fee types, mix configuration validation with calculation, and make changes to one rule more likely to affect the others.

The Strategy Pattern gives each algorithm a common contract. The application service obtains the persisted rule, decides whether a promotion applies, selects the matching strategy, and returns the calculation result. The strategy owns the calculation for its rule type.

## 2. Original code and TDD RED

The parent of the RED commit `3cb619079aa360228df1f1f644e5e12a2a739249` contains no `FeesAndCommissions` module. Therefore, there was no complete pre-Strategy production implementation or old conditional/switch-based algorithm to quote. The Strategy Pattern and module were introduced together during initial implementation.

The RED commit added the initial abstraction and compiling scaffolding. For example, the RED-stage [`FixedFeeStrategy.cs`](https://github.com/youstina42/PayLink-Project/blob/3cb619079aa360228df1f1f644e5e12a2a739249/src/PayLink.Api/Modules/FeesAndCommissions/Domain/FixedFeeStrategy.cs) identified its rule type but deliberately did not calculate:

```csharp
public FeeRuleType RuleType => FeeRuleType.Fixed;

public decimal Calculate(FeeCalculationContext context) =>
    throw new NotImplementedException("Fixed fee calculation is not implemented.");
```

The RED-stage [`FeeCalculationTypes.cs`](https://github.com/youstina42/PayLink-Project/blob/3cb619079aa360228df1f1f644e5e12a2a739249/src/PayLink.Api/Modules/FeesAndCommissions/Domain/FeeCalculationTypes.cs) defined `IFeeCalculationStrategy` with `RuleType` and `Calculate`; strategy-specific configuration validation had not yet been added. The RED-stage service methods also threw `NotImplementedException`. This was test scaffolding, not an earlier business implementation.

## 3. AI prompt

The following are short, verbatim excerpts from the recorded Copilot session. They are excerpts, not reconstructed full prompts:

- **RED / initial module request** — session record, 2026-12-09 18:17 UTC: “Use the Strategy Pattern with appropriate strategy contracts for fixed, percentage, tiered and promotional fee calculations.”
- **GREEN request** — session record, 2026-12-09 18:37 UTC: “The application service must select the appropriate strategy without embedding the individual calculation algorithms inside the service.” The same prompt required configurable values from persisted `FeeRule` records, decimal arithmetic, and documentation and tests for a rounding policy if the repository had no existing convention.
- **REFACTOR request** — session record, 2026-12-09 18:55 UTC: “Verify that all four strategies implement the common interface” and “Preserve the existing fee formulas and rounding behavior.”

The existing [`prompt-log.md`](./prompt-log.md) contains summaries and excerpts for the GREEN and REFACTOR work. It does not preserve the full original RED prompt; no missing wording is presented here as a verbatim quotation.

## 4. AI response and implementation history

The RED commit `3cb6190` created the strategy types, no-op/throwing strategy and service scaffolding, and failing tests. The GREEN commit [`f6fb7f7`](https://github.com/youstina42/PayLink-Project/commit/f6fb7f7fe468727f8cb7d2fe22b254d4144ccfef) completed the strategies and service against persisted fee rules. The REFACTOR commit [`67edfbe`](https://github.com/youstina42/PayLink-Project/commit/67edfbe11310f9e17d9ce950968bb80f0eafd1d1) extracted focused orchestration helpers and reduced repeated tier parsing without changing the formulas.

The resulting code is in [`FeesAndCommissions/Domain`](../src/PayLink.Api/Modules/FeesAndCommissions/Domain/) and [`FeesAndCommissionsService.cs`](../src/PayLink.Api/Modules/FeesAndCommissions/Application/Services/FeesAndCommissionsService.cs). The service builds a dictionary keyed by `FeeRuleType`; it does not contain the fixed, percentage, or tier calculation formulas.

## 5. Critique and corrections

The findings below distinguish observed development/review issues from design trade-offs.

### Monetary precision and rule behavior

- **Observed decision:** no shared rounding convention was found during GREEN. The implementation and tests chose `decimal` and two-decimal `MidpointRounding.AwayFromZero`; this is recorded in [`prompt-log.md`](./prompt-log.md). Money and payment amounts with more than two decimal places are rejected.
- **Observed behavior:** percentage values are percentage points (`1.5` means 1.5%), capped at 100. The fee is `max(paymentAmount * percentage / 100, minimumFee)`, then rounded to cents. The minimum applies before rounding.
- **Observed behavior:** tier upper bounds are inclusive. Boundaries must be strictly increasing and positive, and the final tier must be open-ended. A persisted tier rule cannot also set `Value` or `MinimumFee`.
- **Observed behavior:** a currently applicable promotion for the service’s biller takes precedence over the normal fee and returns zero. Eligibility uses server-side UTC time and inclusive start/end dates; multiple simultaneously applicable promotions are rejected as ambiguous. The stored normal fee rule is still loaded and validated before the promotional strategy is selected.
- **Observed limitation:** `PromotionalFeeStrategy` represents the eligible zero-fee outcome; a promotion is stored as a separate `Promotion` entity, not as a configurable promotional `FeeRule`. `FeeRuleType.Promotional` is not accepted as a provisioned/persisted rule type.

### Configuration, authorization, commission and persistence

- Fee values are loaded from persisted `FeeRule` data. There are no production hardcoded defaults or silent fallback rules. A biller/service owner must provision a valid rule; missing, inactive, invalid or duplicate configurations fail explicitly.
- Fee-rule updates require a matching authenticated actor context and persisted `User.Role == Admin`. Provisioning and commission processing require a trusted persisted Admin or System actor. These service checks do not constitute an HTTP authentication scheme: `Program.cs` has no authentication/authorization middleware, and no assigned-module HTTP route is registered.
- Commission eligibility comes from the persisted completed payment and its agent association. The calculation uses the payment’s stored fee, not a recalculation using today’s rule. `AgentCommission.PaymentId` is the idempotency key; the transaction, unique database constraint and conflict recovery prevent a repeated or concurrent request from crediting twice. A zero commission records the idempotency marker without a zero-value ledger movement.
- The RED/GREEN record notes that the AccountsAndWallet balance reducer initially did not recognize commission ledger entries. GREEN updated the shared ledger type/balance handling and added regression coverage. This was an actual integration correction, not a Strategy Pattern defect.
- **Migration corrections:** migration review found an ambiguous unqualified `[Id]` in a join; it was qualified as `[p].[Id]`. A later review found that null-`PaymentId` commission ledger rows were excluded from validation and that matching negative historical monetary values could pass consistency checks. Commit [`d9946ca`](https://github.com/youstina42/PayLink-Project/commit/d9946ca143509d74eba5602937f5d7fd063ec85a) added preflight rejection for orphan/invalid associations and negative payment fee, commission amount, or commission-ledger amount, while preserving zero-fee payments and valid backfill. These were genuine migration integrity defects and were corrected; they are not generic Strategy Pattern concerns.
- **Refactor finding and remaining limitation:** the refactor extracted tier validation/parsing into a focused helper. The service still invokes `ValidateConfiguration` and then `Calculate`, and `TieredFeeStrategy` parses in each call, so the JSON is parsed twice on that path. This is a small remaining performance/maintainability cost, not a financial correctness defect. The docs do not claim that the repeated parse was eliminated.

## 6. Final implementation

### Responsibilities

- **`IFeeCalculationStrategy`** defines `RuleType`, `ValidateConfiguration`, and `Calculate(FeeCalculationContext)`.
- **`FixedFeeStrategy`** validates a fixed-fee rule and returns its configured value rounded to cents.
- **`PercentageFeeStrategy`** validates percentage/minimum configuration and returns the greater of the percentage result and minimum fee, rounded to cents.
- **`TieredFeeStrategy`** validates the serialized tier list and selects the first inclusive upper bound that contains the payment; the final open-ended tier handles larger amounts.
- **`PromotionalFeeStrategy`** requires a valid positive payment amount and `PromotionApplies == true`, then returns zero. Promotion dates and biller association are resolved by the application service.
- **`FeesAndCommissionsService`** retrieves and validates the active biller/service and persisted rule, resolves the applicable promotion using `TimeProvider`, selects the normal or promotional strategy, and returns a typed result. It also owns rule provisioning/update authorization and audit, and the separate agent-commission transaction workflow.

`Program.cs` registers all four implementations as `IFeeCalculationStrategy`. The service converts them to a `FeeRuleType` dictionary, then selects the normal strategy by persisted type. A valid applicable promotion selects the promotional strategy instead. Fee-rule configuration is validated during provisioning/update and before calculation.

```mermaid
classDiagram
    class IFeeCalculationStrategy {
        <<interface>>
        +RuleType FeeRuleType
        +ValidateConfiguration(configuration)
        +Calculate(context) decimal
    }
    class FixedFeeStrategy
    class PercentageFeeStrategy
    class TieredFeeStrategy
    class PromotionalFeeStrategy
    class FeesAndCommissionsService {
        -strategies IReadOnlyDictionary~FeeRuleType, IFeeCalculationStrategy~
        +CalculateFeeAsync(request)
        +CalculateFeeQuoteAsync(request)
        +ProvisionFeeRuleIfMissingAsync(request)
        +UpdateFeeRuleAsync(request)
        +ProcessAgentCommissionAsync(paymentId)
    }
    class FeeCalculationContext {
        +PaymentAmount decimal
        +Rule FeeRuleConfiguration
        +PromotionApplies bool
    }
    IFeeCalculationStrategy <|.. FixedFeeStrategy
    IFeeCalculationStrategy <|.. PercentageFeeStrategy
    IFeeCalculationStrategy <|.. TieredFeeStrategy
    IFeeCalculationStrategy <|.. PromotionalFeeStrategy
    FeesAndCommissionsService --> IFeeCalculationStrategy : selects by RuleType
    FeesAndCommissionsService --> FeeCalculationContext : creates
```

### Calculation examples

Examples use the currently documented provisioned rules; production calculations still read the persisted rule:

| Rule/context | Calculation | Result |
|---|---|---:|
| Fixed fee `2.50`, payment `120.00` | Configured fixed value | 2.50 EGP |
| Percentage `1.5`, minimum `1.00`, payment `100.00` | `max(100 × 1.5 / 100, 1.00)` | 1.50 EGP |
| Percentage `1.5`, minimum `1.00`, payment `20.00` | `max(20 × 1.5 / 100, 1.00)` | 1.00 EGP |
| Percentage `0.5` with minimum fee `0.00`, payment `1.00` | `0.005`, rounded AwayFromZero to cents | 0.01 EGP |
| Tiers `[(200, 2), (open, 4)]`, payment `200.00` | Inclusive first tier | 2.00 EGP |
| Same tiers, payment `200.01` | Open-ended next tier | 4.00 EGP |
| Applicable promotion | Promotion strategy waives the normal fee | 0.00 EGP |
| Completed agent payment with stored fee `2.50` | `2.50 × 40%` | 1.00 EGP commission |

## 7. Benefits and trade-offs

The strategies isolate algorithms and their configuration validation, while keeping persisted-rule lookup, promotion eligibility, authorization, and transaction orchestration in the application service. This supports focused tests and allows one fee algorithm to change without rewriting other algorithms. The strategy classes depend on domain types and do not depend on EF Core.

The pattern adds types and an explicit DI registration for each strategy. Adding a rule type still requires a `FeeRuleType` value, strategy implementation, DI registration, persisted rule validation/provisioning, and tests; the system does not discover arbitrary plugins. Promotion is a special eligibility-driven zero-fee strategy rather than a normal persisted rule. The current service also contains commission orchestration, so the pattern does not by itself separate all responsibilities in the module.

## 8. Testing evidence

Focused strategy/calculation tests in [`FeesAndCommissionsServiceTests.cs`](../tests/PayLink.Tests/FeesAndCommissionsServiceTests.cs) include:

- `Electricity_and_water_use_configured_fixed_fees`
- `Mobile_top_up_uses_percentage_fee_and_minimum`
- `Percentage_fee_rounds_midpoints_away_from_zero`
- `Internet_fee_uses_configured_tier_boundary`
- `Active_applicable_promotion_waives_the_fee`
- `Expired_and_future_promotions_do_not_apply`
- `Promotion_for_another_biller_does_not_apply`
- `Promotion_start_and_end_dates_are_inclusive`
- `Invalid_fee_configuration_is_rejected`
- `Invalid_tier_boundaries_and_fees_are_rejected`
- `Multiple_active_promotions_are_rejected_as_ambiguous`
- `Updated_persisted_fee_rule_applies_to_new_calculations_without_changing_existing_payment`

The tests also cover authorized updates, persisted-rule provisioning, auditing, commission idempotency and stored-fee use. Historical local measurement: the Task 4 suite was reported as **116 passed, 0 failed, 0 skipped**, with Hard Case 4 reported as passing against real SQL Server. Reported line coverage was 80.58% for the Fees and Commissions Domain and 83.69% for that module. These are module-specific measurements and do not establish project-wide domain coverage; the report artifact is not present in the current workspace, so these historical figures could not be independently verified or reproduced. Shared CI is configured to supply `PAYLINK_TEST_SQLSERVER` to both test projects and reject missing, failed, or skipped required SQL integration results; see [ci.md](./ci.md).

## Related architecture documentation

The current production API routes are in the
[`api-endpoint-inventory.md`](./api-endpoint-inventory.md). The old
[`person1-openapi.proposed.yaml`](./person1-openapi.proposed.yaml) is retained
as a deprecated historical proposal, not the current generated contract. The
implemented-pattern inventory is in [`architecture-patterns.md`](./architecture-patterns.md).
