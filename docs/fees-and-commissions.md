# Fees and Commissions

## Responsibilities and scope

The `FeesAndCommissions` module calculates biller fees from persisted `FeeRule` records, applies biller promotions, supports trusted fee-rule provisioning and administrator updates, and records commissions for completed agent payments. It reuses the shared `PayLinkDbContext` and existing biller, service, payment, wallet, ledger, user, and audit entities. It does not own biller provisioning, payment state transitions, or HTTP endpoints.

All amounts use `decimal` and EGP. Monetary results are rounded to two decimal places using `MidpointRounding.AwayFromZero`. Percentage values are stored as percentage points: `1.5` means 1.5%, calculated as `amount * (1.5 / 100)`.

## Folder structure

```text
src/PayLink.Api/Modules/FeesAndCommissions/
├── Application/
│   ├── DTOs/
│   │   └── FeesAndCommissionsDtos.cs
│   ├── Interfaces/
│   │   ├── IFeesAndCommissionsRepository.cs
│   │   └── IFeesAndCommissionsService.cs
│   └── Services/
│       └── FeesAndCommissionsService.cs
├── Domain/
│   ├── FeeCalculationTypes.cs
│   ├── FixedFeeStrategy.cs
│   ├── PercentageFeeStrategy.cs
│   ├── PromotionalFeeStrategy.cs
│   └── TieredFeeStrategy.cs
└── Infrastructure/
    └── Persistence/
        └── EfFeesAndCommissionsRepository.cs
```

## Architecture and implemented patterns

- **Application service — [`FeesAndCommissionsService`](../src/PayLink.Api/Modules/FeesAndCommissions/Application/Services/FeesAndCommissionsService.cs):** orchestrates rule lookup and validation, strategy selection, promotion eligibility, trusted actor authorization, audit records, and commission processing.
- **Strategy contract — [`IFeeCalculationStrategy`](../src/PayLink.Api/Modules/FeesAndCommissions/Domain/FeeCalculationTypes.cs):** defines validation and calculation operations. `FixedFeeStrategy`, `PercentageFeeStrategy`, `TieredFeeStrategy`, and `PromotionalFeeStrategy` contain their respective fee algorithms. The service selects a strategy by the persisted rule type; calculation algorithms are not embedded in the service.
- **Persistence port — [`IFeesAndCommissionsRepository`](../src/PayLink.Api/Modules/FeesAndCommissions/Application/Interfaces/IFeesAndCommissionsRepository.cs):** exposes entity queries, adds, and saves.
- **EF implementation — [`EfFeesAndCommissionsRepository`](../src/PayLink.Api/Modules/FeesAndCommissions/Infrastructure/Persistence/EfFeesAndCommissionsRepository.cs):** uses the existing [`PayLinkDbContext`](../src/PayLink.Api/Data/PayLinkDbContext.cs). Financial operations use the existing AccountsAndWallet transaction and wallet-locking boundary.
- **DTOs and service contract — [`FeesAndCommissionsDtos.cs`](../src/PayLink.Api/Modules/FeesAndCommissions/Application/DTOs/FeesAndCommissionsDtos.cs) and [`IFeesAndCommissionsService`](../src/PayLink.Api/Modules/FeesAndCommissions/Application/Interfaces/IFeesAndCommissionsService.cs):** define typed inputs and outputs for callers in other modules.
- **Dependency injection:** `Program.cs` registers the service, repository, four strategy implementations, and `TimeProvider.System`. No FeesAndCommissions HTTP routes are mapped.

The implemented patterns are Strategy, repository abstraction, constructor dependency injection, and database-backed idempotency. No additional production DbContext or new external dependency was introduced.

## Fee rules and calculation

Fee values are read from the persisted `FEE_RULES` record associated with the requested active biller service. The service rejects missing, duplicate, inactive, invalid, or ambiguous configurations; it does not fall back to hardcoded production defaults or cache rules.

| Service | Persisted rule configuration | Expected fee |
|---|---|---|
| Electricity | `Fixed`, `Value = 2.50`, `MinimumFee = 0`, `Tiers = []` | 2.50 EGP |
| Water | `Fixed`, `Value = 2.50`, `MinimumFee = 0`, `Tiers = []` | 2.50 EGP |
| Mobile top-up | `Percentage`, `Value = 1.5`, `MinimumFee = 1`, `Tiers = []` | 1.5% of amount, minimum 1 EGP |
| Internet | `Tiered`, `Value = 0`, `MinimumFee = 0`, `Tiers = [{"upTo":200,"fee":2},{"upTo":null,"fee":4}]` | 2 EGP through 200 EGP; 4 EGP above |

These are the required values for biller/service provisioning, not values seeded or overwritten by this module. The biller/service owner must call `ProvisionFeeRuleIfMissingAsync` with the appropriate service and rule values. Provisioning is create-if-missing, validates the configuration, requires a trusted persisted Admin or System actor, and leaves an existing administrator-edited rule unchanged. Calculations fail explicitly until a rule has been provisioned.

`CalculateFeeAsync` is the payment-time calculation contract. Promotion eligibility uses the server-side `TimeProvider`, the service's associated biller, and inclusive `StartDate`/`EndDate` calendar-day bounds in UTC. An applicable promotion produces zero fee; multiple simultaneous promotions for the same biller are rejected as ambiguous. `CalculateFeeQuoteAsync` returns a distinct quote result with its server-generated quote timestamp; external callers cannot supply the evaluation date.

`UpdateFeeRuleAsync` requires a matching authenticated actor ID, an Admin role in the trusted actor context, and a persisted `User.Role` of Admin. It validates the rule, persists the change, and writes an audit entry containing actor, timestamp, reason, and before/after values in the same transaction. Updates apply to subsequent calculations and do not rewrite stored payment fees or totals.

## Agent commission

`ProcessAgentCommissionAsync(paymentId)` reads the persisted payment and proceeds only when it is `Completed` and has a persisted agent association. The commission is 40% of the payment's stored fee, rounded to cents; it is not recalculated from the current fee rule. The operation requires a trusted authenticated Admin or System actor and an existing agent wallet in EGP.

For a positive commission, the service adds a `COMMISSION` ledger credit to the agent wallet, linked to the payment, updates `Payment.CommissionAmount`, and records an audit event atomically. A zero-fee payment records the idempotency marker and audit event without adding a monetary ledger entry. Non-agent or non-completed payments return no commission result. A repeated operation returns the persisted result without crediting again.

The `AGENT_COMMISSIONS` row is keyed by `PaymentId`, providing a database-enforced idempotency constraint independent of `CommissionAmount`. Its nullable `LedgerEntryId` has a filtered unique index. This deliberately does not impose uniqueness on all payment-linked ledger entries, which also represent holds, releases, captures, and refunds.

The shared AccountsAndWallet ledger type and balance aggregation recognize `COMMISSION` as a positive available-balance movement; commission entries also appear in wallet transaction history.

The service uses the shared AccountsAndWallet repository transaction, SQL Server serializable transaction, and wallet row lock (`UPDLOCK, ROWLOCK`). Database uniqueness and transaction retry handling protect against simultaneous processing across independent DbContexts/application instances. Those SQL Server guarantees were not exercised in the latest local test run because the required external test configuration was unavailable.

## Requirements mapping

The mapping refers to [the project requirements](./requirements.md).

| Requirement | Module behavior |
|---|---|
| US-38 / FR-17 | Credits 40% of the actual fee to an agent wallet through a ledger entry after a persisted agent payment is completed. |
| US-40 / FR-16 | Calculates fixed, percentage, tiered, and applicable promotional fees from persisted rules. |
| US-41 / FR-24 | Allows authorized fee-rule changes without redeployment; subsequent calculations use the new persisted values. |
| US-11 / FR-25 | Audits fee-rule changes with actor, timestamp, reason, and before/after details. Commission movements are audited with the associated financial operation. |
| NFR-01 / NFR-10 | Uses decimal arithmetic, cent rounding, SQL Server transaction/locking, database uniqueness, and duplicate-processing protection. |

## Tests and database changes

Focused service tests use isolated EF InMemory data and a deterministic `TimeProvider`; they cover fee rules, promotion dates, configuration, authorization, auditing, and commission outcomes. SQL Server integration tests use the shared isolated-database fixture and require `PAYLINK_TEST_SQLSERVER`, a connection string permitted to create and drop uniquely named test databases. They do not target the development database. The latest full solution run had **89 total, 84 passed, 0 failed, and 5 skipped**; all five skipped tests were SQL Server integration tests because `PAYLINK_TEST_SQLSERVER` was unset.

The additive migration [`20261209182933_AddFeesAndCommissionsConstraints`](../src/PayLink.Api/Migrations/20261209182933_AddFeesAndCommissionsConstraints.cs) creates `AGENT_COMMISSIONS`, makes `FEE_RULES.ServiceId` unique, and adds a filtered unique index for non-null commission ledger IDs. Before applying the schema changes, it checks for duplicate fee rules or commission ledger entries and validates existing commission amounts, completed payment state, associated agent wallet, and the 40% fee calculation. Consistent existing commission ledger records are backfilled into the marker table. It does not add default fee rules or overwrite administrator configuration.

The migration has not been applied to a database as part of this implementation. Applying it against existing production-like data requires reviewing the preflight conditions and resolving any reported inconsistencies first.

## Limitations and integration blockers

- The biller/service provisioning owner must create active services and call the fee-rule provisioning contract with the required initial values. No biller/service defaults or duplicate billers are created by this module.
- `Program.cs` does not configure an authentication scheme and no financial or administrative FeesAndCommissions endpoints are exposed. Authentication/authorization integration is required before exposing these operations over HTTP.
- The commission operation is an internal service boundary for Payment Processing after it has persisted a completed payment and agent association; Payment Processing remains responsible for payment state transitions.
- Only EGP is supported by the current requirements and implementation.
- SQL Server persistence, migration execution, and concurrent commission behavior remain unverified locally until the isolated SQL Server integration tests can run.
