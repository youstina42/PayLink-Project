# Payment Idempotency (US-20)

## Scope

`PaymentProcessingService` owns idempotent payment creation for the Payments
module. It validates the request, normalises the idempotency key, resolves the
effective biller inputs, computes a deterministic request fingerprint, and
persists the `Payment` and `IdempotencyKey`. For a new request it runs the fraud
chain before invoking `IPaymentExecutionPipeline` exactly once. Fee calculation,
funds holds, biller dispatch, and subsequent state transitions belong to the
execution pipeline. No database schema change is required for this slice.

## Behaviour

| Situation | Result |
|---|---|
| New key | Create one payment and one key, execute the pipeline once, return `IsReplay = false`. |
| Same key, same customer, same fingerprint | Return the original persisted payment (`IsReplay = true`); never execute again. |
| Same key, different customer | `PaymentIdempotencyConflictException`; the other customer's payment is never read. |
| Same key, same customer, different fingerprint | `PaymentIdempotencyConflictException`. |
| Blank or oversized key | `ArgumentException` before anything is created. |

Replays always return the persisted `PaymentId`, `Reference`, `Amount`, `Fee` and
`Total`; they are never recomputed.

### Key normalisation

`IDEMPOTENCY_KEYS.key` is the primary key (`nvarchar(450)`). SQL Server's default
collation is case-insensitive and ignores trailing spaces, while the EF Core
InMemory provider compares ordinally. Keys are therefore trimmed, lower-cased
with the invariant culture and length-checked before storage or lookup.

### Request fingerprint

`IDEMPOTENCY_KEYS.request_hash` stores a SHA-256 hex fingerprint of a versioned
canonical payload containing the customer, service, amount, agent and the
effective biller inputs. Inputs are trimmed and sorted ordinally; GUIDs use the
lower-case `D` format; decimals use invariant `0.00` formatting; every segment is
length-prefixed. The raw `InquiryId` is excluded because the inquiry's content is
already represented.

Inquiry-based payments read their inputs from `BILL_INQUIRIES.field_values`.
Direct payments (for example mobile top-ups) carry `CreatePaymentRequest.BillerInputs`.
When both are supplied they must agree; inputs are never silently discarded.
`PaymentProcessingService` persists the merged effective inputs in
`Payment.BillerInputsJson`, and `PaymentExecutionPipeline` merges
`BillerInputsJson` with the persisted inquiry fields when preparing validation
and dispatch. Input names currently use `RequiredField.Label` as a temporary key
until a stable `Code` column is approved.

## Concurrency

Database uniqueness is the only authority. A duplicate `IDEMPOTENCY_KEYS.key`
insert raises `DbUpdateException` on SQL Server (the InMemory provider raises
`ArgumentException`). The service catches the duplicate, clears the EF change
tracker, re-reads the winning key, verifies customer and fingerprint, and returns
it as a replay. There is no per-key in-process lock.

On SQL Server both inserts are committed in one implicit transaction, so a losing
request leaves no payment behind. The InMemory provider ignores transactions and
may leave a partially inserted payment; the service removes only the exact
payment id it generated and never the winning payment.

The InMemory tests prove application-level race handling only. Real uniqueness and
concurrency are proven by `PaymentIdempotencySqlServerIntegrationTests`.

## Known crash windows and targeted repair

The approved sequence persists the `Payment` and `IdempotencyKey`, then executes
the pipeline. An idempotency replay never re-dispatches an `Initiated` or
`FundsHeld` payment.

- **Stops before `ExecuteAsync` runs:** the payment stays `Initiated` with no hold
  and no biller call. A retry replays it without executing the pipeline; recovery
  still requires operational reconciliation.
- **Crash after the hold commits but before `Initiated -> FundsHeld` commits:**
  the payment is `Initiated` with an `ACTIVE` hold. When the pipeline is executed
  explicitly, it detects the existing hold, reuses the persisted fee/total, repairs
  the state to `FundsHeld`, and resumes dispatch without holding a second time. It
  is deliberately **not** triggered automatically from replay: without a claim a
  replay could race the original request and dispatch twice.
- **Crash after `Completed`/`Failed` commits but before capture/release commits:**
  a replay repairs the terminal payment because capture/release is idempotent by
  `(HoldId, Type)`. `Failed` is also moved to `Refunded` with its history entry.
  `Completed` and `Failed` are the only states re-executed from a replay.
- **`FundsHeld` but the biller is unavailable:** the approved state diagram has no
  `FundsHeld -> Failed/Refunded` transition. The hold is retained and a blocker is
  surfaced for retry or reconciliation; funds are never released while the payment
  stays `FundsHeld`.

## Accepted scope limitations

The following limit remains explicitly out of the current implementation scope:

- **Pipeline failure recovery:** a payment that crashes before any hold exists
  still remains `Initiated`, and a retry replays it without re-executing the
  pipeline. Automatic initiation recovery remains out of scope. Terminal
  wallet-outcome repair is implemented, but a `FundsHeld` payment whose biller is
  unavailable remains blocked: the hold remains in place, no automatic
  `FundsHeld` → `Failed`/`Refunded` transition is implemented, and Reconciliation
  does not resolve `FundsHeld` payments.

These limitations do not affect the idempotency guarantees covered by the approved
unit and SQL Server tests: one payment per key, one pipeline execution per new
payment, and no cross-customer exposure.

## HTTP API status

`POST /api/payments` maps the payment-creation flow to HTTP with idempotency
headers. A same-key, same-request retry returns `200 OK` with
`Idempotent-Replay: true`; a new payment returns `201 Created` with
`Idempotent-Replay: false`; and `PaymentIdempotencyConflictException` maps to
**409 Conflict**. Authentication, authorization, request fields, and other error
mappings are documented in [payment-api-reference.md](./payment-api-reference.md)
and the [production endpoint inventory](./api-endpoint-inventory.md).

## SQL Server integration tests

The SQL tests create and drop isolated databases, so the account needs
`CREATE DATABASE` permission. Never commit credentials or passwords.

```powershell
# 1. Start the database (Compose maps host port 1433)
docker compose up -d db

# 2. Point this PowerShell session at it (PAYLINK_TEST_SQLSERVER)
$env:PAYLINK_TEST_SQLSERVER = "Server=localhost,1433;Database=master;User Id=sa;Password=$env:MSSQL_SA_PASSWORD;TrustServerCertificate=True"

# 3. Run the payment idempotency SQL tests
dotnet test tests\PayLink.Tests\PayLink.Tests.csproj `
  --filter "FullyQualifiedName~PaymentIdempotencySqlServerIntegrationTests"
```

Without `PAYLINK_TEST_SQLSERVER` those tests are reported as skipped; they are
never silently weakened or removed.

## Dependency injection

`PaymentProcessingService` and `IPaymentExecutionPipeline` are registered as scoped
services in `Program.cs` (Person 3, Task 1). Payment endpoints are mapped by
`Program.cs` through `MapPaymentEndpoints()`; the routes are documented in
[payment-api-reference.md](./payment-api-reference.md) and the
[production endpoint inventory](./api-endpoint-inventory.md).
