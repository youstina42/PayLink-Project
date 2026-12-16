# ElectroCo API v2 Change Report

## Scope and evidence

This report reviews commit `32a67c7` (`Implement ElectroCo v2 integration`)
against its parent using the repository's Git history, the current adapter and
mock implementation, and the associated tests. The change migrated the
ElectroCo integration boundary; it did not redesign payment processing.

## Original integration and v2 contract

The parent revision sent inquiries and payments to `/api/v1/inquiries` and
`/api/v1/payments`. Its JSON contract used `meterNumber`, `serviceId`,
`currency`, and decimal `amount`. The v2 adapter now sends to
`/api/v2/inquiries` and `/api/v2/payments`, and adds the non-resubmitting status
query at `/api/v2/payments/status`.

| Contract element | Original v1 | Implemented v2 |
|---|---|---|
| Inquiry meter field | `meterNumber` | `meterId` |
| Service field | `serviceId` | `serviceIdentifier` |
| Currency field | `currency` | `currencyCode` |
| Amount | Decimal EGP | Integer `amountInPiasters` |
| Inquiry result | v1 status/amount/currency fields | `inquiryStatus`, `amountDueInPiasters`, `currencyCode`, `errorMessage` |
| Payment result | v1 payment response fields | `paymentStatus`, `providerTransactionId` |
| Status lookup | Not present in the parent adapter contract | `POST /api/v2/payments/status` |

The adapter performs exact decimal EGP-to-piaster conversion and rejects
negative or unrepresentable amounts rather than rounding. It converts returned
piasters back to decimal EGP. Request signing uses HMAC-SHA256 over the exact
UTF-8 serialized JSON body and sends lowercase hexadecimal in `X-Signature`.
The mock validates that signature using a fixed-time comparison. The adapter's
v2 status query is separate from payment submission and does not resubmit a
payment. The internal customer-input key remains `meterNumber`; the adapter
maps it to the provider's v2 `meterId` field, so the wire-contract change does
not require changing the application-side input snapshot.

## Exact files changed

Git records **10 modified files**, with **no added files and no deleted files**:

1. `.env.example`
2. `docker-compose.yml`
3. `docs/biller-integration.md`
4. `mocks/ElectroCo.Mock/Program.cs`
5. `src/PayLink.Api/Modules/BillerIntegration/DependencyInjection/BillerIntegrationServiceCollectionExtensions.cs`
6. `src/PayLink.Api/Modules/BillerIntegration/Infrastructure/Adapters/ElectroCoAdapter.cs`
7. `tests/PayLink.Tests/BillerIntegration/Integration/DockerProviderIntegrationTests.cs`
8. `tests/PayLink.Tests/BillerIntegration/Unit/BillerExtensibilityTests.cs`
9. `tests/PayLink.Tests/BillerIntegration/Unit/BillerIntegrationRegistrationTests.cs`
10. `tests/PayLink.Tests/BillerIntegration/Unit/ElectroCoAdapterTests.cs`

The unrelated production module paths `Payments`, `AccountsAndWallet`,
`FeesAndCommissions`, `Notifications`, and `Reconciliation`, as well as
`Program.cs`, have no changed paths in this commit. This is evidence that the
provider protocol change stayed at the adapter, dependency-registration,
mock/configuration, documentation, and integration-test boundaries.

## Pattern and payment behavior

The change preserves the existing `IBillerAdapter` abstraction and
`BillerAdapterFactory` selection rather than adding ElectroCo-specific logic to
payment handlers. `ElectroCoAdapter` maps the internal inquiry/payment
contracts to v2 wire DTOs and translates provider results back to the existing
contracts. The test changes exercise this adapter through the existing
extensibility and registration paths.

The adapter remains called by the existing payment execution pipeline. Its
transport timeout and provider outcomes remain subject to that pipeline's
existing payment state, idempotency, and financial handling. The v2 change does
not add direct wallet, hold, capture, or ledger operations to the integration.

## Tests

The committed tests cover signed v2 inquiry/payment requests, integer-piaster
mapping, exact EGP conversion (including invalid amounts), signature behavior,
registration/extensibility, and a Docker mock HTTP flow. The Docker provider
tests are opt-in and require `PAYLINK_PROVIDER_INTEGRATION_TESTS=1` plus the
mock/API services to be running.

Current-turn focused run: **39 passed, 5 skipped, 0 failed** (44 total).
Skipped were the four Docker provider tests, including the ElectroCo real-HTTP
mock test, because `PAYLINK_PROVIDER_INTEGRATION_TESTS=1` and running mock/API
services were not enabled, plus the live RabbitMQ broker test because its
opt-in was not enabled. The passed tests included adapter mapping,
conversion, signature, notification, and reconciliation regression cases.
These results are from this review, not inferred from the historical commit.

## Historical prompt evidence

The checked-in `docs/prompt-log.md` contains no ElectroCo/API-v2 entry. The Git
commit and source history establish the implementation and changed-file set,
but do not preserve the exact original user prompt or AI answer. This report
therefore does not reconstruct or attribute a historical prompt or answer.

## Limitations

- The repository includes a mock, not a live ElectroCo endpoint or credentials;
  this review does not establish production interoperability.
- The v2 contract and mock authenticate requests. No response-signature
  verification is implemented or asserted by the available contract evidence.
- The report verifies the commit's changed paths and implementation evidence;
  it does not claim that ElectroCo's external service has accepted the change.
