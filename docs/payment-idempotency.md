# Payment Idempotency (US-20)

## Scope

`PaymentProcessingService` owns idempotent payment creation for the Payments
module. It validates the request, normalises the idempotency key, computes a
deterministic request fingerprint, persists the `Payment` and `IdempotencyKey`,
and invokes `IPaymentExecutionPipeline` exactly once for a new payment.

It does **not** calculate fees, hold funds, call billers, run fraud checks or
manage payment state transitions; those belong to the execution pipeline and the
later US tasks. No database schema change is required for this slice.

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
Input names currently use `RequiredField.Label` as a temporary key until a stable
`Code` column is approved.

> **Accepted limitation — direct-payment biller inputs are not persisted.**
> Direct-payment `CreatePaymentRequest.BillerInputs` (for example a phone number)
> are included in the request fingerprint, but they are **not persisted** and are
> **not passed** to `IPaymentExecutionPipeline`: the pipeline receives only the
> payment id, and `PAYMENTS` has no biller-input column. For inquiry-based
> payments the inputs remain discoverable through
> `Payment.InquiryId → BILL_INQUIRIES.field_values`. Persisting and executing
> direct-payment inputs is deferred to **Task 1** and would require an approved
> migration. This is an accepted scope limitation of the GREEN slice, not a
> completed feature.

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

## Known crash window and pipeline failures

The approved sequence persists the `Payment` and `IdempotencyKey`, then executes
the pipeline. Two cases leave the payment in `Initiated`; in both, no funds are
held and no biller was called:

- the process stops after the save but before `IPaymentExecutionPipeline.ExecuteAsync` runs;
- `IPaymentExecutionPipeline.ExecuteAsync` throws after the save has been committed.

In both cases retries replay the stored `Initiated` payment and deliberately do
**not** rerun the pipeline, because a duplicate request must never execute twice.
The payment therefore stays `Initiated` until it is recovered.

Safe recovery needs a claim/lease marker (for example
`PAYMENTS.ExecutionClaimedAt` plus an atomic claim on `State = 'Initiated'`) so a
resume worker can distinguish "crashed" from "still processing". That is Task 4
work and requires an approved migration. Until then the limitation is documented
and no unsafe automatic retry is attempted.

## Accepted scope limitations

The following limits are explicitly approved for this GREEN slice. They are
**accepted limitations, not completed features**:

1. **Direct-payment inputs:** `BillerInputs` participate in the request fingerprint
   only. They are not persisted and are not passed to the execution pipeline.
   Persisting and executing them is deferred to **Task 1** (approved migration
   required).
2. **Pipeline failure recovery:** if the pipeline never completes (process crash or
   a thrown exception) after the Payment and IdempotencyKey are persisted, the
   payment remains `Initiated` and a retry replays it without re-executing the
   pipeline. Recovery and retry semantics are deferred to **Task 4**.

These limitations do not affect the idempotency guarantees covered by the approved
unit and SQL Server tests: one payment per key, one pipeline execution per new
payment, and no cross-customer exposure.

## Future API mapping

`PaymentIdempotencyConflictException` maps to HTTP **409 Conflict** when the
payment endpoint is added (Task 8). No endpoint or mapping is introduced in this
slice.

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

`PaymentProcessingService` is not registered in `Program.cs` yet. The real
`IPaymentExecutionPipeline` does not exist until Task 1, and the API must keep
starting without a fake pipeline in production.
