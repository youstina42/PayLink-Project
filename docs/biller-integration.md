# Biller Integration

## Adapter boundary and outcomes

`IBillerProviderAdapter` hides provider communication behind `InquireAsync`, `SubmitPaymentAsync`, and `QueryPaymentStatusAsync`. `BillerAdapterFactory` selects adapters case-insensitively by trimmed catalog key: `electroco`, `aquaco`, or `topupnet` (and Biller Catalog normalizes stored `AdapterKey` values to trimmed lowercase). In `Program.cs`, the real `PaymentBillerAdapter` is registered by default across environments; `SimulatedBillerAdapter` is enabled only when running in `Development` or `Testing` with `Payments:UseSimulatedBillerAdapter=true`.

- `Succeeded` means the provider confirmed payment success.
- `Failed` is reserved for an unambiguous, documented rejection.
- `Accepted` means TopUpNet accepted a request for later processing (or a status query reported the payment is still pending); it is not completion.
- `Unknown` means the payment result is ambiguous. Payment processing must retain its own safe pending behavior until status-query retry, callback, or reconciliation resolution.
- Live biller requests have a 10-second timeout. An unknown result keeps the wallet hold active and is re-queried via `QueryPaymentStatusAsync` (never resubmitted) on the configurable `Payments:RetryDelayMinutes` schedule (default 1, 5, and 15 minutes; `Payments:MaxRetryAttempts` default 3). After exhausting retries, the payment stays Unknown and is marked for reconciliation.
- Retry attempts are persisted in `RETRY_ATTEMPTS` and dispatched by the payment retry worker. ElectroCo status queries use signed `POST /api/v2/payments/status`, AquaCo uses SOAP `urn:AquaCo/PaymentStatus`, and TopUpNet uses `GET /api/v1/topups/{clientReference}`.

## ElectroCo REST/JSON v2

- `POST /api/v2/inquiries` sends `meterId`, the existing PayLink service GUID as `serviceIdentifier`, and `currencyCode` (`EGP`).
- Inquiry success uses `inquiryStatus=SUCCESS`, `providerReference`, integer `amountDueInPiasters`, and `currencyCode`. Amounts are converted to internal EGP by dividing integer piasters by 100.
- `POST /api/v2/payments` sends `clientReference`, optional `providerReference`, `meterId`, `serviceIdentifier`, integer `amountInPiasters`, and `currencyCode`.
- Internal EGP amounts are multiplied by 100. Values not exactly representable as whole piasters are rejected without rounding.
- Payment success uses `paymentStatus=SUCCEEDED` and may return `providerTransactionId`. Recognized `FAILED` errors map to confirmed failure only for `METER_NOT_FOUND`, `BILL_ALREADY_SETTLED`, `INVALID_AMOUNT`, or `SERVICE_UNAVAILABLE`. `UNKNOWN`, `PROCESSING_UNCERTAIN`, unrecognized codes, malformed responses, and non-success HTTP payment responses remain `Unknown`.
- Every request includes lowercase hexadecimal HMAC-SHA256 `X-Signature` over the exact UTF-8 JSON body bytes transmitted. The body is serialized once. The mock independently checks the signature in constant time before processing either route.
- Payment requests use a linked 10-second timeout; caller cancellation propagates.

### ElectroCo configuration

| Key | Purpose | Development example |
|---|---|---|
| `BillerIntegration:ElectroCo:BaseUrl` | API base URL | `http://electroco-mock:5101` in Compose |
| `BillerIntegration:ElectroCo:SigningSecret` | HMAC secret; supply securely outside source control in production | `local-electroco-v2-development-secret` from `.env.example` |

The ElectroCo signing secret must contain at least 32 UTF-8 bytes (256 bits of key material); use a cryptographically random value, since length alone does not guarantee entropy. API registration rejects missing, blank, and shorter values without echoing the secret. Production also rejects the documented development secret. The development secret is only for the local mock. Compose passes the same `ELECTROCO_SIGNING_SECRET` value to API and mock. Configure a unique protected secret in deployed environments.

ElectroCo v2 replaced v1; the adapter key remains `electroco`. The mock exposes only v2 routes.

## AquaCo SOAP 1.1 mock contract

This is the project mock contract, not a claim about an external AquaCo API.

- Endpoint `POST /soap/billing`, namespace `http://paylink.local/aquaco`.
- Actions are `urn:AquaCo/Inquiry` and `urn:AquaCo/Payment`.
- Inquiry sends `InquiryRequest/AccountNumber` from customer input `accountNumber` and `ServiceCode` as the invariant GUID string. Success fields are `ResultCode=00`, `ResultText`, `Reference`, `OutstandingAmount`, and `Currency=EGP`.
- Payment sends `PaymentRequest/AccountNumber`, `Reference` (provider reference, or client reference if absent), invariant decimal `Amount`, and `Currency=EGP`.
- Result codes: `00` success; `ACCT-404`, `BILL-410`, and `AMT-409` confirmed rejection; `SYS-500` is ambiguous for payment. SOAP Faults and transport/parse errors are not treated as confirmed payment rejection.
- The mock reports an outstanding amount of EGP 75.00 and returns `AMT-409` for payments above that amount or with a missing, malformed, zero, or negative amount. This is mock behavior, not an external AquaCo contract.
- Payment timeout is 10 seconds. No provider service-code mapping exists, so the GUID string is sent unchanged.

## TopUpNet REST/JSON and callbacks

- `POST /api/v1/topups` sends `clientReference`, `phoneNumber` from customer input `phoneNumber`, JSON string `amount` formatted with invariant culture to exactly two decimal places (for example, `"amount": "50.00"`), `currency`, and configured `callbackUrl`.
- HTTP 202 is accepted only when the body has `status=accepted`, the matching client reference, and a non-empty provider reference. It maps to `Accepted`, never `Succeeded`.
- The exact initial rejection body/code contract was not supplied. Consequently non-202 responses, including rejection-shaped bodies, map to `Unknown` until that mapping is approved.
- Callback route: `POST /api/biller-callbacks/topupnet` (64 KiB body limit; oversized payloads return `413 Payload Too Large`). The verifier signs Unix-seconds timestamp, a period, and the exact raw body with HMAC-SHA256, requires a lowercase 64-character hex signature and a timestamp within 300 seconds, and logs sanitized validation failures without secrets or signatures.
- Callbacks are deduplicated by provider event ID (including concurrent SQL unique-index handling) and serialized per payment. A valid success callback completes and captures the active hold (with agent commission isolated outside the capture transaction and durably recoverable); a failure callback fails the payment, releases the hold, and records the refund transition. Authenticated callbacks with unknown references are persisted and audited (`UNKNOWN_REFERENCE`); late terminal callbacks distinguish harmless duplicates (`IGNORED_DUPLICATE_TERMINAL`) from conflicting outcomes (`CONFLICT_TERMINAL` + `CallbackOutcomeConflict` audit) without altering financial state. Applying a callback cancels outstanding automatic retries.

## Configuration

Configuration keys (environment variables use double underscores):

| Key | Local example | Docker example |
|---|---|---|
| `BillerIntegration:ElectroCo:BaseUrl` | `http://localhost:5101` | `http://electroco-mock:5101` |
| `BillerIntegration:ElectroCo:SigningSecret` | Development-only `local-electroco-v2-development-secret` | Required `ELECTROCO_SIGNING_SECRET` environment variable |
| `BillerIntegration:AquaCo:BaseUrl` | `http://localhost:5102` | `http://aquaco-mock:5102` |
| `BillerIntegration:TopUpNet:BaseUrl` | `http://localhost:5103` | `http://topupnet-mock:5103` |
| `BillerIntegration:TopUpNet:CallbackUrl` | `http://host.docker.internal:8080/api/biller-callbacks/topupnet` when the mock runs in Docker | `http://paylink-api:8080/api/biller-callbacks/topupnet` |
| `BillerIntegration:TopUpNet:CallbackSecret` | Development-only `local-topupnet-mock-secret` from `docker-compose.development.env` | Required `TOPUPNET_CALLBACK_SECRET` environment variable |

The `docker-compose.development.env` file is a local-only configuration file and is used only when explicitly named with `--env-file`. The base Compose configuration requires `ASPNETCORE_ENVIRONMENT` and `TOPUPNET_CALLBACK_SECRET`; it has no Development or local-secret fallback. Production startup rejects a missing, blank, known development, or shorter-than-32-UTF-8-byte callback secret. Supply a unique cryptographically random value through protected environment configuration; length validation alone cannot establish entropy. Do not put a real secret in source control.

### Running the mock setup

- **API on Windows, mocks in Docker Compose:** run the API with the `Development` environment. Its provider URLs use `localhost` and the published mock ports. Set `TOPUPNET_MOCK_CALLBACK_URL=http://host.docker.internal:8080/api/biller-callbacks/topupnet` before starting Compose. TopUpNet's callback URL is `http://host.docker.internal:8080/api/biller-callbacks/topupnet`, which lets the mock container reach the host API. Set `BillerIntegration__TopUpNet__CallbackUrl` to the same value if using another API environment configuration.
- **API and mocks in Docker Compose for local development:** set `MSSQL_SA_PASSWORD` and `ELECTROCO_SIGNING_SECRET=local-electroco-v2-development-secret` in the shell, then run `docker compose --env-file docker-compose.development.env -f docker-compose.yml up --build`. The ElectroCo value is development-only and must match the documented local mock secret. This explicitly selects Development, supplies the TopUpNet mock secret, and uses `http://paylink-api:8080/api/biller-callbacks/topupnet` for callbacks. `.env.example` also shows the required ElectroCo variable.
- **Production Compose deployment:** provide `ASPNETCORE_ENVIRONMENT=Production`, a non-empty `ELECTROCO_SIGNING_SECRET` (at least 32 UTF-8 bytes), a cryptographically random `TOPUPNET_CALLBACK_SECRET` (at least 32 UTF-8 bytes), a non-empty `JWT_SIGNING_KEY` (at least 32 UTF-8 bytes), and `MSSQL_SA_PASSWORD` through the deployment's protected environment configuration, then run `docker compose -f docker-compose.yml up -d --build`. Do not pass `docker-compose.development.env`; Compose fails if required variables are missing, and API startup rejects known local development secrets.

## Mock services

Compose adds `electroco-mock` on port 5101, `aquaco-mock` on 5102, and `topupnet-mock` on 5103. Containers use service/container DNS addresses rather than `localhost`. The existing API and SQL Server service definitions, ports, and SQL volume are retained.

Set these environment variables before starting Compose to select deterministic scenarios:

- `ELECTROCO_MOCK_SCENARIO`: `success`, `reject`, `unknown`, `ambiguous`, `malformed`, `unexpected`, `timeout`, or `connection-failure`.
- `AQUACO_MOCK_SCENARIO`: `success`, `account-rejected`, `bill-rejected`, `amount-rejected`, `system-error`, `malformed`, `fault`, `unexpected`, `timeout`, or `connection-failure`.
- `TOPUPNET_MOCK_SCENARIO`: `success`, `reject`, `malformed`, `unexpected`, `timeout`, or `connection-failure`.
- `TOPUPNET_CALLBACK_STATUS`: `success` or `failed`; `TOPUPNET_CALLBACK_REPEAT_COUNT` controls duplicate delivery; `TOPUPNET_CALLBACK_DELAY_MS` controls callback delay.
- Each mock accepts its matching `*_MOCK_DELAY_MS` variable.

TopUpNet also exposes `POST /mock/callbacks/{clientReference}` to resend the saved event and `GET /mock/callbacks/{clientReference}/status` to inspect asynchronous delivery attempts. Default callback event IDs are scoped per payment (`topup-event-{clientReference}`), so distinct payments receive distinct IDs while duplicate deliveries of the same payment retain the same ID for idempotency testing. The status route reports the HTTP response codes received from the callback URL; an API `503` confirms the callback reached the API but does not mean payment processing succeeded. Its `reject` scenario currently returns a mock-only `MOCK_REJECTED` response; because that rejection schema is not approved for the adapter, the adapter conservatively reports `Unknown`.

## Remaining contract decisions

1. Approve TopUpNet's confirmed rejection HTTP status, JSON fields, and error-code mapping.
## Change log

- ElectroCo migrated from v1 EGP decimal strings and unsigned requests to v2 integer piasters and HMAC-SHA256 signed request bodies. The internal biller DTOs and adapter key remain unchanged.
