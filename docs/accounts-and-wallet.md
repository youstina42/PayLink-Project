# Accounts and Wallet

## Responsibilities and scope

The AccountsAndWallet module provides customer registration and account management, wallet balance and history queries, ledger-backed credits and holds, top-ups, payment outcome handling, refunds, payment-limit checks, and audit records. It uses the existing `PayLinkDbContext` and entities; it does not own payment-state transitions or implement Fees and Commissions.

The current requirements specify EGP for wallet examples and limits and do not define additional supported currencies. The module therefore accepts EGP and rejects other currency codes. Card top-ups are simulated; no card processor is integrated.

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
└── Infrastructure/
    ├── Persistence/
    │   └── EfAccountsAndWalletRepository.cs
    └── Security/
        └── HttpAccountsAndWalletActorContext.cs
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
| US-08, US-09 / FR-27 | Records refund requests for completed payments; credits only on authorized approval. Current refund amount is the full payment. |
| US-10, US-11 / FR-25; NFR-05 | Persists actor, time, action, reason, entity and relevant old/new details for financial and administrative operations, atomically with the operation. |
| US-45 / FR-18 | Reads configured single-payment and daily limits. The existing requirements specify a 5–10,000 EGP single-payment range, a 5,000 EGP Basic daily limit, and a 30,000 EGP Verified daily limit. |
| US-47 / FR-21 | Supports reasoned account block/unblock and prevents wallet spending while an applicable block is active. |
| NFR-01 / NFR-10 | Uses database concurrency controls, duplicate-operation checks, non-negative-balance validation, and decimal arithmetic. |

US-46 / FR-19 automated payment-velocity blocking belongs to the separate Fraud Checks boundary and is not implemented here. Payment Processing must integrate the limit/account checks at its payment boundary; authentication integration is also required before exposing these operations over HTTP.

## Existing schema and migration

The module reuses `User`, `Customer`, `Account`, `AccountBlock`, `Wallet`, `LedgerEntry`, `FundsHold`, `TopUp`, `Payment`, `RefundRequest`, `LimitRule`, and `AuditLogEntry` from [`Entities.cs`](../src/PayLink.Api/Data/Entities.cs) and [`PayLinkDbContext`](../src/PayLink.Api/Data/PayLinkDbContext.cs). No additional database context or schema change was made for the final currency correction.

The existing [migration](../src/PayLink.Api/Migrations/20261208213040_AccountsAndWalletRegistrationAndLimits.cs) adds nullable `Customers.RegistrationOperationId` with a filtered unique index and inserts Basic/Verified limit rules. The [model snapshot](../src/PayLink.Api/Migrations/PayLinkDbContextModelSnapshot.cs) contains the corresponding registration-operation index and limit-rule metadata. The current model relies on the existing wallet row-version column; no separate migration was added for this documentation/final-verification task.

## HTTP authorization boundary

The service validates an authenticated actor context, but the application currently has no configured authentication scheme or authorization middleware for this module. [`Program.cs`](../src/PayLink.Api/Program.cs) does not map AccountsAndWallet financial or administrative routes; only the existing health endpoint is mapped. Do not expose module operations as HTTP endpoints until the project’s authentication and authorization integration is established. The actor context alone is not proof of authorization when no trusted authentication provider is configured.

## Testing and coverage

Run the suite and collect Cobertura coverage with:

```powershell
dotnet test PayLink.sln --collect:"XPlat Code Coverage"
```

Service tests in [`AccountsAndWalletServiceTests.cs`](../tests/PayLink.Tests/AccountsAndWalletServiceTests.cs) use isolated in-memory test data and test actor contexts. Three SQL Server integration tests in [`AccountsAndWalletSqlServerIntegrationTests.cs`](../tests/PayLink.Tests/AccountsAndWalletSqlServerIntegrationTests.cs) cover registration/wallet creation, ledger-derived balances, and concurrent holds through independent `PayLinkDbContext` instances. To run them, set `PAYLINK_TEST_SQLSERVER` in the test process to a SQL Server connection string for an account permitted to create and drop uniquely named test databases. Do not use the development database. If this variable is absent, those integration tests are skipped; no credential value is required in source control or documentation.

The prior AccountsAndWallet coverage run recorded **41 total, 38 passed, 0 failed, and 3 skipped**. The three SQL Server tests were skipped because `PAYLINK_TEST_SQLSERVER` was unavailable. That run's Cobertura report recorded:

- Overall instrumented production source (`PayLink.Api`): **24.63%** (1,215/4,933 lines).
- AccountsAndWallet module: **79.10%** (848/1,072 unique source lines).
- AccountsAndWallet `Domain` folder: **71.43%** (10/14 lines).

The project’s NFR-06 target is at least 70% line coverage for domain logic measured in CI. Most executable AccountsAndWallet business rules are in `AccountsAndWalletService` in the Application layer. The figures above are historical: coverage was not recollected after adding commission ledger balance handling, so they do not establish current branch coverage or current NFR-06 compliance. CI currently does not collect coverage or enforce the threshold.

The latest full solution validation after commission ledger integration recorded **89 total, 84 passed, 0 failed, and 5 skipped**. Three skipped tests belong to AccountsAndWallet SQL Server integration; the remaining two belong to FeesAndCommissions. All were skipped because `PAYLINK_TEST_SQLSERVER` was unset, so the latest run does not verify SQL Server locking or migration behavior.

## Known limitations and integration blockers

- Financial and administrative HTTP endpoints remain disabled until authentication/authorization is integrated.
- Registration idempotency does not guarantee unique customer identity; the existing schema has no unique email/phone identity.
- Refunds are full-payment only; partial refunds are unsupported.
- US-46 automated velocity checks and temporary blocking require the separate Fraud Checks integration.
- SQL Server locking and migration behavior were not exercised in the latest run because external test connection configuration was unavailable.
- Daily limits use the calendar-day interval derived from `AtUtc` (defaulting to UTC now); the requirements do not specify a different timezone.
