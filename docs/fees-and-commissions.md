# Fees and Commissions

## Responsibilities and scope

The `FeesAndCommissions` module calculates biller fees from persisted `FeeRule` records, applies biller promotions, supports trusted fee-rule provisioning and administrator list/create/update operations, and records commissions for completed agent payments. It reuses the shared `PayLinkDbContext` and existing biller, service, payment, wallet, ledger, user, and audit entities. It does not own biller provisioning or payment state transitions. Nine module endpoints are registered by the production host: fee quote; fee-rule list, detail, create, and update; and promotion list, detail, create, and update.

Fee-rule creation is Admin-only, requires an active existing service and a
reason, validates with the same strategy validators as updates, prevents a
second rule for the service, and writes the audit record in the same
transaction. The service-level precheck is backed by the existing unique
`FeeRule.ServiceId` index; a concurrent duplicate is translated to HTTP 409.
Existing payment rows retain their historical `Fee`, `Total`, and input
snapshots; a rule update affects future calculations only.

All amounts use `decimal` and EGP. Monetary results are rounded to two decimal places using `MidpointRounding.AwayFromZero`. Percentage values are stored as percentage points: `1.5` means 1.5%, calculated as `amount * (1.5 / 100)`.

## Folder structure

```text
src/PayLink.Api/Modules/FeesAndCommissions/
├── Application/
│   ├── Configuration/
│   │   ├── FeesAndCommissionsOptions.cs
│   │   └── InitialFeeRuleProvisioningOptions.cs
│   ├── DTOs/
│   │   └── FeesAndCommissionsDtos.cs
│   ├── Interfaces/
│   │   ├── IFeesAndCommissionsRepository.cs
│   │   └── IFeesAndCommissionsService.cs
│   └── Services/
│       ├── InitialFeeRuleProvisioner.cs
│       └── FeesAndCommissionsService.cs
├── Domain/
│   ├── FeeCalculationTypes.cs
│   ├── FixedFeeStrategy.cs
│   ├── PercentageFeeStrategy.cs
│   ├── PromotionalFeeStrategy.cs
│   └── TieredFeeStrategy.cs
├── Infrastructure/
│   └── Persistence/
│       └── EfFeesAndCommissionsRepository.cs
└── Presentation/
    ├── FeesAndCommissionsApiDtos.cs
    └── FeesAndCommissionsEndpoints.cs
```

## Architecture and implemented patterns

- **Strategy problem and justification:** electricity/water, mobile, internet, and promotions have different calculation and validation rules. Centralizing those rules in payment orchestration would accumulate type-based conditionals and make new fee types risky to add. The strategy contract keeps each algorithm focused, while persisted `FeeRule` data supplies configurable values.
- **Application service — [`FeesAndCommissionsService`](../src/PayLink.Api/Modules/FeesAndCommissions/Application/Services/FeesAndCommissionsService.cs):** orchestrates rule lookup and validation, strategy selection, promotion eligibility, trusted actor authorization, audit records, and commission processing.
- **Strategy contract — [`IFeeCalculationStrategy`](../src/PayLink.Api/Modules/FeesAndCommissions/Domain/FeeCalculationTypes.cs):** defines validation and calculation operations. `FixedFeeStrategy`, `PercentageFeeStrategy`, `TieredFeeStrategy`, and `PromotionalFeeStrategy` contain their respective fee algorithms. The service selects a strategy by the persisted rule type; calculation algorithms are not embedded in the service.
- **Persistence port — [`IFeesAndCommissionsRepository`](../src/PayLink.Api/Modules/FeesAndCommissions/Application/Interfaces/IFeesAndCommissionsRepository.cs):** exposes entity queries and adds. The shared AccountsAndWallet transaction boundary commits the scoped `PayLinkDbContext` changes atomically.
- **EF implementation — [`EfFeesAndCommissionsRepository`](../src/PayLink.Api/Modules/FeesAndCommissions/Infrastructure/Persistence/EfFeesAndCommissionsRepository.cs):** uses the existing [`PayLinkDbContext`](../src/PayLink.Api/Data/PayLinkDbContext.cs). Financial operations use the existing AccountsAndWallet transaction and wallet-locking boundary.
- **DTOs and service contract — [`FeesAndCommissionsDtos.cs`](../src/PayLink.Api/Modules/FeesAndCommissions/Application/DTOs/FeesAndCommissionsDtos.cs) and [`IFeesAndCommissionsService`](../src/PayLink.Api/Modules/FeesAndCommissions/Application/Interfaces/IFeesAndCommissionsService.cs):** define typed inputs and outputs for callers in other modules.
- **Dependency injection:** `Program.cs` registers the service, repository, four strategy implementations, and `TimeProvider.System`; it binds and validates the commission options and registers the initial provisioner. `MapFeesAndCommissionsEndpoints` is part of the production route graph. The provisioner is intentionally not invoked automatically at startup because valid active catalog service IDs and a trusted persisted actor are required.

The implemented patterns are Strategy, repository abstraction, constructor dependency injection, and database-backed idempotency. A new strategy is selected through the strategy map; adding a rule type also requires its enum value, strategy implementation, DI registration, configuration tests, and persisted rule provisioning. No new production DbContext or external dependency was introduced.

The detailed Strategy Pattern problem, RED-stage history, recorded prompt excerpts, review findings, examples, and test evidence are documented in [`person1-strategy-pattern.md`](./person1-strategy-pattern.md). Current versus proposed HTTP routes and their security prerequisites are documented in [`person1-api.md`](./person1-api.md) and [`person1-openapi.proposed.yaml`](./person1-openapi.proposed.yaml).

## Refactor notes

Before refactoring, `FeesAndCommissionsService` mixed transaction orchestration, commission eligibility, commission persistence, duplicate-conflict recovery, and promotion selection in larger method bodies. Fee-rule audit snapshots repeated the same serialization shape, `TieredFeeStrategy.Calculate` parsed tiers once during validation and again during calculation, and the repository exposed an unused `SaveChangesAsync` method even though writes are committed through the shared transaction.

The refactor keeps the same service and public contracts while extracting the commission transaction workflow, commission-recording step, unique-conflict recovery, and applicable-promotion lookup into focused private methods. It centralizes fee-rule snapshot serialization and tier validation, and removes the unused repository save method. No fee formula, rounding policy, authorization rule, transaction boundary, persistence schema, or public behavior was intentionally changed. A small repeated-parse cost remains: the service calls `ValidateConfiguration` before `Calculate`, and `TieredFeeStrategy` parses the tier JSON in each call. This is a performance/maintainability observation, not a financial correctness defect.

## Fee rules and calculation

Fee values are read from the persisted `FEE_RULES` record associated with the requested active biller service. The service rejects missing, duplicate, inactive, invalid, or ambiguous configurations; it does not fall back to hardcoded production defaults or cache rules.

| Service | Persisted rule configuration | Expected fee |
|---|---|---|
| Electricity | `Fixed`, `Value = 2.50`, `MinimumFee = 0`, `Tiers = []` | 2.50 EGP |
| Water | `Fixed`, `Value = 2.50`, `MinimumFee = 0`, `Tiers = []` | 2.50 EGP |
| Mobile top-up | `Percentage`, `Value = 1.5`, `MinimumFee = 1`, `Tiers = []` | 1.5% of amount, minimum 1 EGP |
| Internet | `Tiered`, `Value = 0`, `MinimumFee = 0`, `Tiers = [{"upTo":200,"fee":2},{"upTo":null,"fee":4}]` | 2 EGP through 200 EGP; 4 EGP above |

These are the required values for biller/service provisioning, not values seeded or overwritten by this module. The biller/service owner must call `ProvisionFeeRuleIfMissingAsync` with the appropriate service and rule values. Provisioning is create-if-missing, validates the configuration, requires a trusted persisted Admin or System actor, and leaves an existing administrator-edited rule unchanged. Calculations fail explicitly until a rule has been provisioned.

`InitialFeeRuleProvisioner` builds the four initial rules from `InitialFeeRuleProvisioningOptions`. Defaults match the table above: electricity/water fixed 2.50 EGP; mobile 1.5% with 1 EGP minimum; internet 2 EGP through 200 EGP and 4 EGP above. The options section is `FeesAndCommissions:InitialFeeRules`. Its `ElectricityServiceId`, `WaterServiceId`, `MobileTopUpServiceId`, and `InternetServiceId` values must be actual, active `BillerService` IDs supplied by Biller Catalog; this module does not invent or seed catalog identities. Rule values can be overridden in configuration. All four IDs and rule configurations are validated before the first write. Each service operation commits independently; after a partial failure, rerun with the same IDs to retain completed rules and retry missing ones.

The initial provisioner is registered but not invoked by production `Program.cs`. It uses the service's persisted Admin/System actor checks; do not invoke it in an unauthenticated startup scope or create a synthetic privileged user.

`CalculateFeeAsync` is the payment-time calculation contract. Promotion eligibility uses the server-side `TimeProvider`, the service's associated biller, and inclusive `StartDate`/`EndDate` calendar-day bounds in UTC. An applicable promotion produces zero fee; multiple simultaneous promotions for the same biller are rejected as ambiguous. `CalculateFeeQuoteAsync` returns a distinct quote result with its server-generated quote timestamp; external callers cannot supply the evaluation date.

`UpdateFeeRuleAsync` requires a matching authenticated actor ID, an Admin role in the trusted actor context, and a persisted `User.Role` of Admin. It validates the rule, persists the change, and writes an audit entry containing actor, timestamp, reason, and before/after values in the same transaction. Updates apply to subsequent calculations and do not rewrite stored payment fees or totals.

### Promotion administration

The persisted `Promotion` entity is used for zero-fee periods; no additional schema was added. The service and API support administrator-only list, detail, create, and date-update operations. A promotion must reference an existing biller, have non-default dates with `EndDate >= StartDate`, and not inclusively overlap another period for that biller. Create/update and their audit records share the existing serializable transaction. Applicable dates are inclusive, and dates outside the period use the persisted normal fee rule. Concurrent SQL Server writes are covered by a dedicated test, but were not executed in this current environment because the SQL test connection is unavailable.

## Agent commission configuration

`FeesAndCommissionsOptions.AgentCommissionRatePercent` is a decimal percentage from 0 to 100. Its default is **40%**, preserving prior behavior. The value is validated when the service is constructed; calculations use decimal arithmetic and the existing AwayFromZero cent rounding. The value is applied only to new commission records. Existing `AgentCommission` records and ledger credits remain the idempotency source when operations are retried after a configuration change.

The configuration key is `FeesAndCommissions:AgentCommissionRatePercent`. For example, an environment-specific .NET configuration entry may set `FeesAndCommissions__AgentCommissionRatePercent=40`. Production `Program.cs` binds and validates this option at startup. Payment limits are not configuration keys: they are persisted `LimitRule` rows updated through the Accounts and Wallet administrator mappings.

The initial-rule options use these keys; replace each placeholder only with the corresponding ID already persisted by Biller Catalog:

```text
FeesAndCommissions__AgentCommissionRatePercent=40
FeesAndCommissions__InitialFeeRules__ElectricityServiceId=<catalog-electricity-service-guid>
FeesAndCommissions__InitialFeeRules__WaterServiceId=<catalog-water-service-guid>
FeesAndCommissions__InitialFeeRules__MobileTopUpServiceId=<catalog-mobile-service-guid>
FeesAndCommissions__InitialFeeRules__InternetServiceId=<catalog-internet-service-guid>
```

The initial fee-value keys under `FeesAndCommissions:InitialFeeRules` are `ElectricityFixedFee`, `WaterFixedFee`, `MobileTopUpPercentage`, `MobileTopUpMinimumFee`, `InternetTierBoundary`, `InternetFeeThroughBoundary`, and `InternetFeeAboveBoundary`. Their defaults are those in the fee-rule table above. No service IDs or secrets are committed in this example.

## Agent commission

`ProcessAgentCommissionAsync(paymentId)` reads the persisted payment and proceeds only when it is `Completed` and has a persisted agent association. The commission is calculated from the configured percentage (40% by default) of the payment's stored fee, rounded to cents; it is not recalculated from the current fee rule. The operation requires a trusted authenticated Admin or System actor and an existing agent wallet in EGP.

For a positive commission, the service adds a `COMMISSION` ledger credit to the agent wallet, linked to the payment, updates `Payment.CommissionAmount`, and records an audit event atomically. A zero-fee payment records the idempotency marker and audit event without adding a monetary ledger entry. Non-agent or non-completed payments return no commission result. A repeated operation returns the persisted result without crediting again.

The `AGENT_COMMISSIONS` row is keyed by `PaymentId`, providing a database-enforced idempotency constraint independent of `CommissionAmount`. Its nullable `LedgerEntryId` has a filtered unique index. This deliberately does not impose uniqueness on all payment-linked ledger entries, which also represent holds, releases, captures, and refunds.

The shared AccountsAndWallet ledger type and balance aggregation recognize `COMMISSION` as a positive available-balance movement; commission entries also appear in wallet transaction history.

The service uses the shared AccountsAndWallet repository transaction, SQL Server serializable transaction, and wallet row lock (`UPDLOCK, ROWLOCK`). Database uniqueness and transaction retry handling protect against simultaneous processing across independent DbContexts/application instances. Prior SQL Server evidence is historical and does not cover the newly added Person 1 SQL integration tests. The checked-in CI workflow now configures the isolated SQL Server test connection for both test projects and fails if required integration TRX results are missing, skipped, or failing; that workflow change has not yet been executed by GitHub Actions.

## Requirements mapping

The mapping refers to [the project requirements](./requirements.md).

| Requirement | Module behavior |
|---|---|
| US-38 / FR-17 | Credits the configured percentage of the actual fee (40% default) to an agent wallet through a ledger entry after a persisted agent payment is completed. |
| US-40 / FR-16 | Calculates fixed, percentage, tiered, and applicable promotional fees from persisted rules. |
| US-41 / FR-24 | Allows authorized fee-rule changes without redeployment; subsequent calculations use the new persisted values. |
| US-11 / FR-25 | Audits fee-rule changes with actor, timestamp, reason, and before/after details. Commission movements are audited with the associated financial operation. |
| NFR-01 / NFR-10 | Uses decimal arithmetic, cent rounding, SQL Server transaction/locking, database uniqueness, and duplicate-processing protection. |

## Tests and database changes

Focused service tests use isolated EF InMemory data and a deterministic `TimeProvider`; they cover fee rules, promotion dates, configuration, authorization, auditing, and commission outcomes. SQL Server integration tests use the shared isolated-database fixture and require `PAYLINK_TEST_SQLSERVER`, a connection string permitted to create and drop uniquely named test databases. They do not target the development database. The migration regression tests create isolated databases at the immediately preceding migration, seed historical rows there, and then apply the FeesAndCommissions migration. This verifies failure cases without editing earlier migrations or touching a development database.

The additive migration [`20261209182933_AddFeesAndCommissionsConstraints`](../src/PayLink.Api/Migrations/20261209182933_AddFeesAndCommissionsConstraints.cs) creates `AGENT_COMMISSIONS`, makes `FEE_RULES.ServiceId` unique, and adds a filtered unique index for non-null commission ledger IDs. Before applying the schema changes, it checks for duplicate fee rules or commission ledger entries and validates historical commission amounts, completed payment state, associated agent wallet, and the legacy 40% baseline calculation for existing records. This migration-time check does not override the runtime configurable percentage for new commissions. Consistent existing commission ledger records are backfilled into the marker table. It does not add default fee rules or overwrite administrator configuration.

The migration previously selected unqualified `[Id]` from a join of `PAYMENTS` and `LEDGER_ENTRIES`, both of which have that column. It now selects `[p].[Id]`; the other joined migration queries qualify their columns. This correction preserves validation and backfill behavior.

The migration preflight now also rejects every `COMMISSION` ledger row without a non-null, valid associated payment; the association check uses a left join and no longer filters null `PaymentId` values out. It separately rejects negative persisted `Payment.Fee` or `Payment.CommissionAmount` values and negative `COMMISSION` ledger amounts, with SQL errors 51004 and 51005. The association failure uses error 51003. These guards run before schema changes and do not silently delete or normalize historical financial records. The checks use `< 0`, so legitimate zero-fee payments and zero commission values remain valid. Existing consistency checks and the valid commission backfill are retained. Because this migration is unreleased and has not been applied to the development database, correcting it in place is appropriate; no earlier migration was changed.

Regression tests cover an unassociated commission ledger row, each of the three negative amount sources, successful backfill of valid historical agent commission data, and successful migration of a zero-fee agent payment. Failure cases assert that the migration remains unapplied and the seeded financial values remain unchanged. Successful cases assert that the migration applies and the marker backfill is correct (or absent for a zero-fee payment with no commission ledger movement).

The earlier independent Task 4 verification reported by the project owner was **116 total, 116 passed, 0 failed, and 0 skipped**, including SQL Server tests. The solution build succeeded. The run also included [`HardCase4SqlServerIntegrationTests.cs`](../tests/PayLink.Tests/HardCase4SqlServerIntegrationTests.cs), whose test-only pipeline invokes the real wallet service/repository to validate concurrent reservations; it does not establish full production payment orchestration or persisted rejected-payment state. The API image rebuild, healthy SQL Server container, and successful API container startup were verified during the earlier 95-test verification. These are historical results, not results from the current final verification.

## Coverage

Coverage was collected with `dotnet test PayLink.sln --collect:"XPlat Code Coverage"` and read from the generated Cobertura report. The final Task 4 coverage values supplied after independent SQL Server verification are:

| Scope | Line coverage | Branch coverage |
|---|---:|---:|
| FeesAndCommissions Domain | 80.58% (112/139) | 70.83% (34/48) |
| Entire FeesAndCommissions module | 83.69% (513/613) | Not supplied for this final run |
| Overall instrumented application | 89.75% | 55.53% |

The FeesAndCommissions Domain line coverage was **80.58%**, exceeding the 70% module-domain target. Accounts and Wallet Domain coverage was also above that target at 71.43% (10/14 lines). These module-specific results do not establish project-wide domain coverage compliance. Overall instrumented application coverage is reported separately and is not represented by module coverage. For historical context, the earlier 95-test coverage snapshot reported:

| Historical scope (95-test run) | Line coverage | Branch coverage |
|---|---:|---:|
| FeesAndCommissions Domain | 80.58% | 70.83% |
| FeesAndCommissions Application | 84.40% | 63.24% |
| Entire FeesAndCommissions module | 83.69% | 65.22% |
| Overall instrumented `PayLink.Api` | 92.76% | 59.22% |

These earlier scope measurements are not presented as final Task 4 coverage because corresponding final-run values were not supplied.

## Limitations and integration blockers

- The biller/service provisioning owner must create active services and call the fee-rule provisioning contract with the required initial values. No biller/service defaults or duplicate billers are created by this module.
- Public user authentication and Admin route policies are configured in the
  production host. Fee administration services also check the authenticated
  actor against persisted user records before reading or mutating rules.
- The commission operation is an internal service boundary for Payment Processing after it has persisted a completed payment and agent association; Payment Processing remains responsible for payment state transitions.
- Payment Processing should use `CalculateFeeQuoteAsync` for a non-authoritative quote, call `CalculateFeeAsync` for the payment-time fee, persist the fee and total with the payment, and call `ProcessAgentCommissionAsync` only after a persisted agent payment is completed. The current `Payment` entity has no `FeeRuleId` or `PromotionId` fields; preserving those provenance identifiers requires an agreed existing storage location or a separate schema change, which this module does not introduce.
- Only EGP is supported by the current requirements and implementation.
- SQL Server integration tests, including migration regression cases, require `PAYLINK_TEST_SQLSERVER`. Earlier assistant-run tests skipped these cases; the project owner subsequently reported successful SQL-enabled runs. Current CI configuration supplies an isolated SQL Server and explicitly rejects skipped required suites, but its execution is pending.

## Assistant-run verification without SQL Server (11-12-2026)

- `dotnet build PayLink.sln`: succeeded with 0 warnings and 0 errors.
- `dotnet test PayLink.sln --collect:"XPlat Code Coverage"`: 102 passed, 12 skipped, 0 failed.
- `dotnet test tests/PayLink.Person1.Api.Tests/PayLink.Person1.Api.Tests.csproj`: 42 passed, 7 skipped, 0 failed.
- Across the two separate test commands: 144 passed, 19 skipped, 0 failed. All 7 SQL Server integration cases in the dedicated Person 1 project were skipped because `PAYLINK_TEST_SQLSERVER` was unavailable. Do not interpret these as SQL persistence or concurrency passes.
- The solution Cobertura report measured FeesAndCommissions Domain coverage at **80.58% (112/139 lines)**. This is not a combined solution-plus-dedicated-project result; the dedicated test project is not in the solution. EF InMemory tests do not establish SQL Server concurrency correctness.

## Latest owner-verified SQL Server run (11-12-2026)

The project owner independently ran both test suites with SQL Server configured and reported successful builds:

| Suite | Passed | Failed | Skipped |
|---|---:|---:|---:|
| `PayLink.sln` | 116 | 0 | 0 |
| `PayLink.Person1.Api.Tests` | 49 | 0 | 0 |
| Combined | 165 | 0 | 0 |

Historical local measurement: seven newly added Person 1 SQL Server integration tests were reported as passing in that run, and a local solution Cobertura report (`coverage.cobertura.xml`, generated under the untracked `tests/PayLink.Tests/TestResults/` output) was reported to show FeesAndCommissions Domain line coverage of **80.58% (112/139 lines)**. That report artifact is not present in the current workspace, so these results could not be independently verified or reproduced. This is solution-report coverage, not a combined solution-plus-dedicated-project measurement. It does not establish project-wide coverage.
