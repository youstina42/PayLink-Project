# Accounts and Wallet

## Responsibilities and scope

The AccountsAndWallet module provides customer registration and account management, wallet balance and history queries, ledger-backed credits and holds, top-ups, payment outcome handling, refunds, payment-limit checks, and audit records. It uses the existing `PayLinkDbContext` and entities; it does not own payment-state transitions or implement Fees and Commissions.

The current requirements specify EGP for wallet examples and limits and do not define additional supported currencies. The module therefore accepts EGP and rejects other currency codes. Card top-ups are simulated; no card processor is integrated.

## Production implementation status

The AccountsAndWallet minimal-API mappings are registered by production
[`Program.cs`](../src/PayLink.Api/Program.cs), together with JWT
authentication/authorization middleware, safe ProblemDetails handling, and
the other module route groups. The simulated-card route is mapped only in
Development and Testing; it accepts no card details and does not contact a
processor.

Administrators can retrieve both persisted verification-level limit rules and update one level independently. Updates validate nonnegative EGP values to two decimal places, `MinPayment <= MaxPayment`, and `DailyLimit >= MinPayment`; the service checks the trusted actor against the persisted Admin role and writes an audit entry in the same transaction. The existing defaults remain 5 EGP minimum, 10,000 EGP maximum, 5,000 EGP Basic daily, and 30,000 EGP Verified daily. Subsequent `ValidatePaymentAsync` calls read the changed database values.

The simulated-card route is mapped only in Development and Testing. It accepts no card credentials and must not be used as evidence of real card processing. Agent cash top-ups require an authenticated Agent identity and a persisted Agent profile.

## Folder structure

```text
src/PayLink.Api/Modules/AccountsAndWallet/
├── Application/
│   ├── DTOs/
│   │   └── AccountsAndWalletDtos.cs
│   ├── Interfaces/
│   │   ├── IAccountsAndWalletActorContext.cs
│   │   ├── IAccountsAndWalletRepository.cs
│   │   └── IAccountsAndWalletService.cs
│   └── Services/
│       └── AccountsAndWalletService.cs
├── Domain/
│   └── AccountsAndWalletTypes.cs
├── Infrastructure/
│   ├── Persistence/
│   │   └── EfAccountsAndWalletRepository.cs
│   └── Security/
│       └── HttpAccountsAndWalletActorContext.cs
└── Presentation/
    ├── AccountsAndWalletApiDtos.cs
    └── AccountsAndWalletEndpoints.cs
```

## Architecture and responsibilities

- **Application service — [`AccountsAndWalletService`](../src/PayLink.Api/Modules/AccountsAndWallet/Application/Services/AccountsAndWalletService.cs):** coordinates registration, account status, payment limits, wallet operations, payment outcomes, refunds, and audit records. It validates business rules before requesting persistence operations.
- **Service contract — [`IAccountsAndWalletService`](../src/PayLink.Api/Modules/AccountsAndWallet/Application/Interfaces/IAccountsAndWalletService.cs):** the integration surface for other application modules. Requests and results are strongly typed DTOs.
- **Persistence port — [`IAccountsAndWalletRepository`](../src/PayLink.Api/Modules/AccountsAndWallet/Application/Interfaces/IAccountsAndWalletRepository.cs):** exposes entity queries, adds, wallet locking, tracking cleanup, and transactional execution.
- **EF implementation — [`EfAccountsAndWalletRepository`](../src/PayLink.Api/Modules/AccountsAndWallet/Infrastructure/Persistence/EfAccountsAndWalletRepository.cs):** uses the shared [`PayLinkDbContext`](../src/PayLink.Api/Data/PayLinkDbContext.cs); applies SQL Server transactions and wallet locking.
- **Actor context — [`IAccountsAndWalletActorContext`](../src/PayLink.Api/Modules/AccountsAndWallet/Application/Interfaces/IAccountsAndWalletActorContext.cs) / [`HttpAccountsAndWalletActorContext`](../src/PayLink.Api/Modules/AccountsAndWallet/Infrastructure/Security/HttpAccountsAndWalletActorContext.cs):** supplies the authenticated user and role from claims. Caller-provided actor IDs are checked against this context and the persisted user role.
- **DTOs and domain types — [`AccountsAndWalletDtos.cs`](../src/PayLink.Api/Modules/AccountsAndWallet/Application/DTOs/AccountsAndWalletDtos.cs) / [`AccountsAndWalletTypes.cs`](../src/PayLink.Api/Modules/AccountsAndWallet/Domain/AccountsAndWalletTypes.cs):** DTO records define service inputs and outputs; domain types define verification levels, ledger types, payment outcomes, refund states, and domain exceptions.

The implemented patterns are layered separation, dependency-injected service/repository ports, DTOs at the application boundary, and operation-ID-based idempotency. No additional production DbContext or AccountsAndWallet HTTP controller is introduced.

## Public service contracts

`IAccountsAndWalletService` exposes:

- Registration and customer retrieval: `RegisterCustomerAsync`, `GetCustomerAsync`.
- Account administration: `UpgradeVerificationAsync`, `BlockAccountAsync`, `UnblockAccountAsync`.
- Wallet queries: `GetWalletBalanceAsync`, `GetTransactionHistoryAsync`, `GetAuditTrailAsync`.
- Payment limits: `ValidatePaymentAsync`.
- Financial operations: `CreditWalletAsync`, `HoldFundsAsync`, `ReleaseFundsAsync`, `CaptureFundsAsync`.
- Top-ups: `TopUpByCardAsync`, `TopUpByAgentCashAsync`.
- Payment/refund integration: `ProcessPaymentOutcomeAsync`, `RequestRefundAsync`, `ApproveRefundAsync`.

Payment Processing should call the service contracts rather than write wallet or ledger entities directly. It remains responsible for payment state transitions; this module reads the persisted payment state and moves held funds only for a matching confirmed outcome. A payment in `Unknown` is not automatically released or captured.

## Ledger and balance rules

Persisted `LedgerEntry` rows are the balance source of truth; the wallet entity does not hold a mutable balance.

- **Available** = credits + commissions + refunds + releases − holds − debits.
- **Held** = holds − releases − captures.

Agent commission entries use the `COMMISSION` ledger type. The balance calculation treats them as available credits, and transaction history exposes them as `LedgerEntryType.Commission`, so commission credits are reflected by the same ledger-derived wallet rules as other positive money movements.

All amounts use `decimal`. Invalid or unsupported currency/amount requests are rejected. Credits, holds, releases, captures, top-ups, approved refunds, and their audit records are saved within the same transaction. Operation identifiers make retries idempotent; reusing an identifier with conflicting request details is rejected. Payment and hold identifiers are retained on the corresponding ledger operations where applicable.

Registration is idempotent by `RegistrationOperationId`, but that key is not a human identity. The existing schema has no unique email or phone identity field, so it cannot guarantee that two distinct registration operation IDs represent different real-world customers.

Refund requests are limited to completed payments, require approval before crediting the wallet, and currently support full-payment refunds only.

## SQL Server concurrency and atomicity

For SQL Server, repository operations use a `Serializable` database transaction and acquire a wallet row lock with `UPDLOCK, ROWLOCK` before balance validation and ledger insertion. The shared `Wallet.RowVersion` is also configured as a SQL Server row-version property. Deadlock victim errors and EF concurrency conflicts are retried up to three attempts; exhausted retries surface as a wallet concurrency exception. The EF InMemory provider path is used only for service tests and is not evidence of database concurrency.

The SQL Server integration suite creates a uniquely named test database from the externally supplied `PAYLINK_TEST_SQLSERVER` connection string, applies the existing migrations, and cleans up only that generated test database. It does not use or delete `PayLinkDB`.

## Requirements mapping

The mapping refers to [the project requirements](./requirements.md).

| Requirement | Module behavior |
|---|---|
| US-01 / FR-1 | Registers a Basic customer, account, and wallet atomically; validates required details and registration idempotency. |
| US-02 / FR-2 | Upgrades Basic to Verified and uses the configured verification-level limit. |
| US-03, US-04 / FR-3 | Returns ledger-derived available/held balances and wallet transaction history. |
| US-05 / FR-4 | Supports simulated card and agent-cash top-ups with ledger and audit records. |
| US-06 / FR-5 | Records balance movements in the ledger and calculates balances from those entries. |
| US-07 / FR-12 | Holds funds, releases after confirmed failure, captures after confirmed success, and leaves Unknown outcomes unchanged. |
| US-08, US-09 / FR-27 | Customer/staff can list requests and retrieve details; staff approval refunds the full completed payment, while rejection records an atomic decision without money movement. |
| US-10, US-11 / FR-25; NFR-05 | Persists actor, time, action, reason, entity and relevant old/new details for financial and administrative operations, atomically with the operation. |
| US-45 / FR-18 | Reads configured single-payment and daily limits. The existing requirements specify a 5–10,000 EGP single-payment range, a 5,000 EGP Basic daily limit, and a 30,000 EGP Verified daily limit. |
| US-47 / FR-21 | Supports reasoned account block/unblock and prevents wallet spending while an applicable block is active. |
| NFR-01 / NFR-10 | Uses database concurrency controls, duplicate-operation checks, non-negative-balance validation, and decimal arithmetic. |

US-46 / FR-19 automated payment-velocity blocking belongs to the separate Fraud Checks boundary and is not implemented here. Payment Processing integrates the limit/account checks at its payment boundary.

## Existing schema and migration

The module reuses `User`, `Customer`, `Account`, `AccountBlock`, `Wallet`, `LedgerEntry`, `FundsHold`, `TopUp`, `Payment`, `RefundRequest`, `LimitRule`, and `AuditLogEntry` from [`Entities.cs`](../src/PayLink.Api/Data/Entities.cs) and [`PayLinkDbContext`](../src/PayLink.Api/Data/PayLinkDbContext.cs). No additional database context or schema change was made for the final currency correction.

The [migration](../src/PayLink.Api/Migrations/20261208213040_AccountsAndWalletRegistrationAndLimits.cs) adds nullable `Customers.RegistrationOperationId` with a filtered unique index and inserts Basic/Verified limit rules. The current change adds migrations for inquiry provider reference/expiry, refund decision actor, and unique filtered customer mobile/email identifiers. The identity-index migration checks for duplicate existing values and deliberately stops before index creation if cleanup is required. Review migration order and resolve any duplicate identity rows before deployment. The model snapshot includes these new properties and indexes. The existing wallet row-version column remains unchanged.

## HTTP authorization boundary

The production host configures JWT bearer authentication, authorization middleware, and `MapAccountsAndWalletEndpoints`. Route policies restrict customer, agent, and staff operations, and services verify actor identity and persisted permissions. Customer profile contact fields are returned only to the customer and authorized staff. Customer/audit/refund listing and detail routes are paginated where appropriate; audit before/after snapshots are not returned, and sensitive values in reasons are redacted.

The complete current service-to-HTTP mappings and permissions are documented in the [production endpoint inventory](./api-endpoint-inventory.md). The generated Development OpenAPI document is served by the actual production application host at `/openapi/v1.json`; the older [`person1-openapi.proposed.yaml`](./person1-openapi.proposed.yaml) is a historical proposal, not the current contract. The Strategy Pattern explanation and source-history review are in [`person1-strategy-pattern.md`](./person1-strategy-pattern.md).

## Testing and coverage

Run the suite and collect Cobertura coverage with:

```powershell
dotnet test PayLink.sln --collect:"XPlat Code Coverage"
dotnet test tests/PayLink.Person1.Api.Tests/PayLink.Person1.Api.Tests.csproj
```

Service tests in [`AccountsAndWalletServiceTests.cs`](../tests/PayLink.Tests/AccountsAndWalletServiceTests.cs) use isolated in-memory data. Existing shared SQL Server tests use their shared isolated database fixture. The separate Person 1 project adds seven SQL tests for initial fee provisioning, payment limits, promotions, and commission idempotency; its fixture applies the actual migrations to a uniquely named database and cleans up only that database. Both suites use `PAYLINK_TEST_SQLSERVER` without printing its value and skip SQL cases if it is absent. Neither fixture targets or deletes `PayLinkDB`. EF InMemory tests do not establish SQL Server transaction/concurrency correctness.

### Task 4 requirement-to-test coverage

| Task 4 requirement | Existing or strengthened coverage |
|---|---|
| 1. Customer registration | `Registration_creates_a_basic_customer_and_wallet`, invalid details/currency and reused registration-operation tests in [`AccountsAndWalletServiceTests.cs`](../tests/PayLink.Tests/AccountsAndWalletServiceTests.cs); SQL persistence and automatic wallet creation in `Registration_persists_customer_account_and_automatic_wallet` in [`AccountsAndWalletSqlServerIntegrationTests.cs`](../tests/PayLink.Tests/AccountsAndWalletSqlServerIntegrationTests.cs). |
| 2. Verification levels and limits | Basic-to-Verified, invalid stored verification level, unauthorized self-upgrade, exact 5/10,000 EGP single-payment boundaries, over-limit rejection and Basic/Verified daily limits are covered in [`AccountsAndWalletServiceTests.cs`](../tests/PayLink.Tests/AccountsAndWalletServiceTests.cs). |
| 3. Wallet balance calculations | Ledger-derived available/held balances and commission credits are covered in [`AccountsAndWalletServiceTests.cs`](../tests/PayLink.Tests/AccountsAndWalletServiceTests.cs) and persisted-ledger balance calculation in [`AccountsAndWalletSqlServerIntegrationTests.cs`](../tests/PayLink.Tests/AccountsAndWalletSqlServerIntegrationTests.cs). Release, capture and refund balance results are also asserted. |
| 4. Ledger entries | Credit payment/operation associations, audit/history, release/capture payment-wallet-hold-amount associations, duplicate release/capture prevention, top-up associations, and refund associations are asserted in [`AccountsAndWalletServiceTests.cs`](../tests/PayLink.Tests/AccountsAndWalletServiceTests.cs). |
| 5. Top-ups | Card and agent-cash top-ups assert persisted `TopUp`/ledger association and resulting balance. Card top-up invalid amounts and repeated-operation protection are covered; unsupported agent-cash currency is also tested in [`AccountsAndWalletServiceTests.cs`](../tests/PayLink.Tests/AccountsAndWalletServiceTests.cs). |
| 6. Holding and releasing money | Hold balance movement, insufficient funds, duplicate holds, confirmed-failure release, Unknown outcome handling, duplicate release, and capture are covered in [`AccountsAndWalletServiceTests.cs`](../tests/PayLink.Tests/AccountsAndWalletServiceTests.cs); SQL concurrent holds use independent contexts in [`AccountsAndWalletSqlServerIntegrationTests.cs`](../tests/PayLink.Tests/AccountsAndWalletSqlServerIntegrationTests.cs). |
| 7. Preventing negative balances | Insufficient-funds rejection and concurrent wallet holds verify the balance remains nonnegative in [`AccountsAndWalletServiceTests.cs`](../tests/PayLink.Tests/AccountsAndWalletServiceTests.cs) and [`AccountsAndWalletSqlServerIntegrationTests.cs`](../tests/PayLink.Tests/AccountsAndWalletSqlServerIntegrationTests.cs). Hard Case 4 adds the payment-request composition case below. |
| 8. Fee calculations | Fixed, percentage/minimum, rounding, tier boundaries, invalid amounts/configurations and persisted rule updates are covered in [`FeesAndCommissionsServiceTests.cs`](../tests/PayLink.Tests/FeesAndCommissionsServiceTests.cs). |
| 9. Promotions | Applicable, expired/future, other-biller, inclusive-boundary and ambiguous-promotion cases are covered in [`FeesAndCommissionsServiceTests.cs`](../tests/PayLink.Tests/FeesAndCommissionsServiceTests.cs). |
| 10. Agent commissions | Eligibility, configurable percentage (40% default), persisted amount, correct wallet/ledger/audit, zero fees, duplicate processing and original-fee use are covered in [`FeesAndCommissionsServiceTests.cs`](../tests/PayLink.Tests/FeesAndCommissionsServiceTests.cs); SQL independent-context concurrency is covered in [`FeesAndCommissionsSqlServerIntegrationTests.cs`](../tests/PayLink.Tests/FeesAndCommissionsSqlServerIntegrationTests.cs). |
| 11. Hard Case 4 | `Two_distinct_concurrent_payments_cannot_reserve_more_than_the_wallet_balance` in [`HardCase4SqlServerIntegrationTests.cs`](../tests/PayLink.Tests/HardCase4SqlServerIntegrationTests.cs) verifies competing distinct payment requests against the real SQL Server wallet implementation. See the limitations below. |

### Hard Case 4 — concurrent payment reservations

The verified SQL Server scenario begins with 100 EGP and concurrently sends two 80 EGP payment requests with different idempotency keys and payment IDs, each using an independent `PayLinkDbContext`. A bounded synchronization gate aligns the attempts. The test uses the real Accounts and Wallet service and EF repository; it verifies exactly one successful reservation, one `InsufficientFundsException`, 20 EGP available, 80 EGP held, and exactly one active hold. It checks the winning hold’s payment/wallet association and its matching ledger entry, and verifies there is no duplicate movement or hold/ledger entry for the losing payment.

The test uses a **test-only payment execution pipeline** to connect `PaymentProcessingService` to the real wallet operation. It verifies wallet reservation concurrency, not complete production payment orchestration, and does not fabricate or assert a persisted rejected-payment state. Production pipeline integration and insufficient-funds rejection/state handling remain Person 3’s responsibility.

### Previously reported Task 4 verification and coverage

The earlier Task 4 independent execution reported by the project owner used real SQL Server and XPlat Code Coverage: **116 total, 116 passed, 0 failed, 0 skipped**. The solution build succeeded. The individual Hard Case 4 execution reported **1 passed, 0 failed, 0 skipped**. This is historical project-owner evidence; the current final-verification run and its separate SQL test status are recorded below after the run.

| Scope | Line coverage |
|---|---:|
| Accounts and Wallet Domain | 71.43% (10/14 lines) |
| Accounts and Wallet module | 83.21% (892/1,072 lines) |
| Fees and Commissions Domain | 80.58% (112/139 lines) |
| Fees and Commissions module | 83.69% (513/613 lines) |
| Overall instrumented application | 89.75% |

Overall instrumented application branch coverage was **55.53%**. Both assigned module domains exceed the 70% line-coverage target. These module-specific measurements do **not** establish project-wide domain coverage compliance.

The checked-in CI workflow now supplies an isolated SQL Server connection to
both test projects and verifies that the required SQL TRX results contain
executed tests with no skips or failures. CI merges both domain coverage
reports and enforces the 70% line threshold. This workflow edit has not yet
been run by GitHub Actions.

Historical results retained for context: the earlier AccountsAndWallet run recorded 41 total, 38 passed, 0 failed and 3 skipped. Its Cobertura snapshot reported 24.63% overall instrumented `PayLink.Api` line coverage (1,215/4,933), 79.10% AccountsAndWallet module line coverage (848/1,072), and 71.43% Domain line coverage (10/14). A later pre-Task-4 full solution run recorded 89 total, 84 passed, 0 failed and 5 skipped (three AccountsAndWallet and two Fees and Commissions SQL Server tests). These historical results are superseded by the final Task 4 results above.

## Known limitations and integration blockers

- Accounts, customer administration, audit, and refund management HTTP routes are registered in the production host and protected by JWT role/ownership policies.
- Customer email and mobile identifiers are normalized and backed by unique filtered database indexes. The identifier migration stops with explicit SQL errors if existing rows contain duplicates; resolve those records before applying it.
- Refunds are full-payment only; partial refunds are unsupported.
- US-46 automated velocity checks and temporary blocking require the separate Fraud Checks integration.
- Earlier assistant-run skips and project-owner-reported SQL-enabled passes
  below remain historical evidence, not current CI results.
- Daily limits use the calendar-day interval derived from `AtUtc` (defaulting to UTC now); the requirements do not specify a different timezone.

## Assistant-run verification without SQL Server (11-12-2026)

- `dotnet build PayLink.sln`: succeeded with 0 warnings and 0 errors.
- `dotnet test PayLink.sln --collect:"XPlat Code Coverage"`: 102 passed, 12 skipped, 0 failed.
- `dotnet test tests/PayLink.Person1.Api.Tests/PayLink.Person1.Api.Tests.csproj`: 42 passed, 7 skipped, 0 failed.
- Across the two separate test commands: 144 passed, 19 skipped, 0 failed. The 7 new SQL Server integration cases in the dedicated project were skipped because `PAYLINK_TEST_SQLSERVER` was unavailable. The 12 solution skips also include SQL-dependent tests. These results do not reproduce the separately reported 116/116 SQL Server run.
- The solution Cobertura report measured AccountsAndWallet Domain coverage at **71.43% (10/14 lines)**. This is the solution report only; the dedicated project is not in the solution and is not included in that coverage result. InMemory tests do not establish SQL Server behavior.

## Latest owner-verified SQL Server run (11-12-2026)

The project owner independently ran both test suites with SQL Server configured and reported successful builds:

| Suite | Passed | Failed | Skipped |
|---|---:|---:|---:|
| `PayLink.sln` | 116 | 0 | 0 |
| `PayLink.Person1.Api.Tests` | 49 | 0 | 0 |
| Combined | 165 | 0 | 0 |

Historical local measurement: seven newly added Person 1 SQL Server integration tests were reported as passing in that run, and a local solution Cobertura report (`coverage.cobertura.xml`, generated under the untracked `tests/PayLink.Tests/TestResults/` output) was reported to show AccountsAndWallet Domain line coverage of **71.43% (10/14 lines)**. That report artifact is not present in the current workspace, so these results could not be independently verified or reproduced. These are module-specific measurements, not a project-wide coverage claim.
