# Biller Integration

## Adapter boundary and outcomes

`IBillerAdapter` hides provider communication behind `InquireAsync` and `SubmitPaymentAsync`. `BillerAdapterFactory` selects adapters by exact, case-sensitive catalog key: `electroco`, `aquaco`, or `topupnet`.

- `Succeeded` means the provider confirmed payment success.
- `Failed` is reserved for an unambiguous, documented rejection.
- `Accepted` means TopUpNet accepted a request for later processing; it is not completion.
- `Unknown` means the payment result is ambiguous. Payment processing must retain its own safe pending behavior until reconciliation or callback resolution.
- Live biller requests have a 10-second timeout. An unknown result keeps the wallet hold active and is retried after 1 minute, then after 5 minutes and 15 minutes from the preceding retry. After the third retry, the payment stays Unknown and is marked for reconciliation.
- Retry attempts are persisted in `RETRY_ATTEMPTS` and dispatched by the payment retry worker. The original payment reference is reused for every request so provider-side idempotency can prevent duplicate biller operations.

## ElectroCo REST/JSON v1

- `POST /api/v1/inquiries` with `meterNumber`, GUID `serviceId`, and `currency`.
- `POST /api/v1/payments` with `clientReference`, optional `providerReference`, `meterNumber`, GUID `serviceId`, decimal-string `amount`, and `currency`.
- Inquiry success requires status `succeeded`, a reference, exact `EGP`, and a valid non-negative decimal string.
- Payment failures are confirmed only for `METER_NOT_FOUND`, `BILL_ALREADY_SETTLED`, `INVALID_AMOUNT`, and `SERVICE_UNAVAILABLE` on a successful HTTP response. HTTP 5xx and other ambiguous responses map to `Unknown`.
- Payment requests use a linked 10-second timeout; caller cancellation propagates.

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
- Callback route: `POST /api/biller-callbacks/topupnet`. The verifier signs Unix-seconds timestamp, a period, and the exact raw body with HMAC-SHA256. It requires a lowercase 64-character hex signature, a timestamp within 300 seconds, and a configured secret. The normalized event carries event ID, client/provider references, outcome, error details, and occurrence time.
- Callbacks are deduplicated by provider event ID and serialized per payment. A valid success callback completes and captures the active hold; a failure callback fails the payment, releases the hold, and records the refund transition. Duplicate or late callbacks are persisted as ignored and cannot repeat a wallet effect. Applying a callback also cancels outstanding automatic retries.

## Configuration

Configuration keys (environment variables use double underscores):

| Key | Local example | Docker example |
|---|---|---|
| `BillerIntegration:ElectroCo:BaseUrl` | `http://localhost:5101` | `http://electroco-mock:5101` |
| `BillerIntegration:AquaCo:BaseUrl` | `http://localhost:5102` | `http://aquaco-mock:5102` |
| `BillerIntegration:TopUpNet:BaseUrl` | `http://localhost:5103` | `http://topupnet-mock:5103` |
| `BillerIntegration:TopUpNet:CallbackUrl` | `http://host.docker.internal:8080/api/biller-callbacks/topupnet` when the mock runs in Docker | `http://paylink-api:8080/api/biller-callbacks/topupnet` |
| `BillerIntegration:TopUpNet:CallbackSecret` | Development-only `local-topupnet-mock-secret` from `docker-compose.development.env` | Required `TOPUPNET_CALLBACK_SECRET` environment variable |

The `docker-compose.development.env` file is a local-only configuration file and is used only when explicitly named with `--env-file`. The base Compose configuration requires `ASPNETCORE_ENVIRONMENT` and `TOPUPNET_CALLBACK_SECRET`; it has no Development or local-secret fallback. Production startup also rejects a missing, blank, or known development callback secret. Supply the production value through protected environment configuration; do not put a real secret in source control.

### Running the mock setup

- **API on Windows, mocks in Docker Compose:** run the API with the `Development` environment. Its provider URLs use `localhost` and the published mock ports. Set `TOPUPNET_MOCK_CALLBACK_URL=http://host.docker.internal:8080/api/biller-callbacks/topupnet` before starting Compose. TopUpNet's callback URL is `http://host.docker.internal:8080/api/biller-callbacks/topupnet`, which lets the mock container reach the host API. Set `BillerIntegration__TopUpNet__CallbackUrl` to the same value if using another API environment configuration.
- **API and mocks in Docker Compose for local development:** set `MSSQL_SA_PASSWORD` in the shell, then run `docker compose --env-file docker-compose.development.env -f docker-compose.yml up --build`. This explicitly selects Development, supplies the local mock secret, and uses `http://paylink-api:8080/api/biller-callbacks/topupnet` for callbacks.
- **Production Compose deployment:** provide `ASPNETCORE_ENVIRONMENT=Production`, a non-empty `TOPUPNET_CALLBACK_SECRET`, and `MSSQL_SA_PASSWORD` through the deployment's protected environment configuration, then run `docker compose -f docker-compose.yml up -d --build`. Do not pass `docker-compose.development.env`; Compose fails if the environment or callback secret is missing, and API startup rejects the known local secret.

## Mock services

Compose adds `electroco-mock` on port 5101, `aquaco-mock` on 5102, and `topupnet-mock` on 5103. Containers use service/container DNS addresses rather than `localhost`. The existing API and SQL Server service definitions, ports, and SQL volume are retained.

Set these environment variables before starting Compose to select deterministic scenarios:

- `ELECTROCO_MOCK_SCENARIO`: `success`, `reject`, `malformed`, `unexpected`, `timeout`, `connection-failure`, or `ambiguous`.
- `AQUACO_MOCK_SCENARIO`: `success`, `account-rejected`, `bill-rejected`, `amount-rejected`, `system-error`, `malformed`, `fault`, `unexpected`, `timeout`, or `connection-failure`.
- `TOPUPNET_MOCK_SCENARIO`: `success`, `reject`, `malformed`, `unexpected`, `timeout`, or `connection-failure`.
- `TOPUPNET_CALLBACK_STATUS`: `success` or `failed`; `TOPUPNET_CALLBACK_REPEAT_COUNT` controls duplicate delivery; `TOPUPNET_CALLBACK_DELAY_MS` controls callback delay.
- Each mock accepts its matching `*_MOCK_DELAY_MS` variable.

TopUpNet also exposes `POST /mock/callbacks/{clientReference}` to resend the saved event and `GET /mock/callbacks/{clientReference}/status` to inspect asynchronous delivery attempts. The status route reports the HTTP response codes received from the callback URL; an API `503` confirms the callback reached the API but does not mean payment processing succeeded. Its `reject` scenario currently returns a mock-only `MOCK_REJECTED` response; because that rejection schema is not approved for the adapter, the adapter conservatively reports `Unknown`.

## Remaining contract decisions

1. Approve TopUpNet's confirmed rejection HTTP status, JSON fields, and error-code mapping.
2. ElectroCo v2 remains unimplemented. Requirements mention piasters and signed requests but do not define v2 field names, endpoint/version selection, conversion/rounding rules, signing algorithm, canonical signed bytes, or key configuration.
