# Payment-related API reference

This inventory documents the routes mapped by the production application host.
Route behavior and DTO names below come from the endpoint handlers and their
service contracts, not from the student brief. The complete method/path/purpose/
authorization/implementation list is in [api-endpoint-inventory.md](./api-endpoint-inventory.md).
JSON request/response field names use ASP.NET Core's web JSON defaults
(camelCase); DTO names below use their C# type names.

## OpenAPI availability and scope

[`Program.cs`](../src/PayLink.Api/Program.cs) registers ASP.NET Core OpenAPI and exposes
`GET /openapi/v1.json` only in the Development environment. No Swagger UI is
configured. The generated document describes all routes currently mapped by
`Program.cs`: Authentication, Accounts and Wallet, Fees and Commissions,
Biller Catalog, Payments, Notifications, TopUpNet callback, Reconciliation,
Reports, and `/health`.
Global `ProblemDetails` exception handling is configured for unexpected server
errors without exposing internal exception details, and CORS is allowlisted
through `Cors:AllowedOrigins` (including `http://localhost:5173` and
`https://localhost:5173` in Development).

The Accounts and Wallet, Fees and Commissions, Payments, and daily report
mappings are registered by
`Program.cs` (`MapAccountsAndWalletEndpoints()` and
`MapFeesAndCommissionsEndpoints()`, `MapPaymentEndpoints()`, and
`MapDailyTotalsReportEndpoints()`). Protected operations use the generated
HTTP Bearer JWT security scheme. Their contracts are documented in
[api-endpoint-inventory.md](./api-endpoint-inventory.md); the older
[person1-openapi.proposed.yaml](./person1-openapi.proposed.yaml) remains a
historical proposal and is not the production contract.

The runtime OpenAPI output is not a complete replacement for this inventory:
the Biller Catalog endpoints return `IResult` through a shared helper and do not
declare `.Produces(...)` metadata, and the callback handler accepts raw
`HttpRequest` bytes. Their error/DTO contracts are therefore more completely
specified below than by the generated response metadata. Do not infer that a
route is available from its module mapping alone.

## Routes mapped by `Program.cs`

### Biller Catalog — 16 routes

Read routes (`GET /api/billers`, `GET /api/billers/{id}`,
`GET /api/billers/{billerId}/services`,
`GET /api/billers/{billerId}/services/{serviceId}`,
`GET /api/billers/{billerId}/services/{serviceId}/required-fields`, and
`POST /api/billers/{billerId}/services/{serviceId}/validate-input`) are
customer-facing and expose **active billers and active services only**.
All administrative mutations and `GET /api/admin/billers` require a valid JWT
with the `Admin` role, verify the persisted `USERS` record and role in the
service layer, and write `AuditLogEntry` records atomically with each mutation.
Path IDs are GUIDs.

| Method and route | Request DTO / parameters | Success response DTO | Success | Errors |
|---|---|---|---:|---|
| `GET /api/admin/billers` | Admin JWT; optional `status` query | `IReadOnlyList<BillerDto>` (Active and Inactive) | 200 | 401, 403 |
| `GET /api/billers` | None | `IReadOnlyList<BillerDto>` (Active only) | 200 | — |
| `GET /api/billers/{id}` | `id` path GUID | `BillerDto` (Active only) | 200 | 400, 404 |
| `POST /api/billers` | Admin JWT; `CreateBillerRequest` | `BillerDto` | 201 | 400, 401, 403, 409 |
| `PUT /api/billers/{id}` | Admin JWT; `id` path GUID; `UpdateBillerRequest` | `BillerDto` | 200 | 400, 401, 403, 404, 409 |
| `PATCH /api/billers/{id}` | Admin JWT; `id` path GUID; `UpdateBillerRequest` | `BillerDto` | 200 | 400, 401, 403, 404, 409 |
| `POST /api/billers/{billerId}/services` | Admin JWT; `billerId` path GUID; `CreateBillerServiceRequest` | `BillerServiceDto` | 201 | 400, 401, 403, 404, 409 |
| `GET /api/billers/{billerId}/services` | `billerId` path GUID | `IReadOnlyList<BillerServiceDto>` (Active only) | 200 | 400, 404 |
| `GET /api/billers/{billerId}/services/{serviceId}` | `billerId`, `serviceId` path GUIDs | `BillerServiceDto` (Active only) | 200 | 400, 404 |
| `PUT /api/billers/{billerId}/services/{serviceId}` | Admin JWT; Path GUIDs; `UpdateBillerServiceRequest` | `BillerServiceDto` | 200 | 400, 401, 403, 404, 409 |
| `PATCH /api/billers/{billerId}/services/{serviceId}` | Admin JWT; Path GUIDs; `UpdateBillerServiceStatusRequest` | `BillerServiceDto` | 200 | 400, 401, 403, 404, 409 |
| `POST /api/billers/{billerId}/services/{serviceId}/required-fields` | Admin JWT; Path GUIDs; `CreateRequiredFieldRequest` | `RequiredFieldDto` | 201 | 400, 401, 403, 404, 409 |
| `GET /api/billers/{billerId}/services/{serviceId}/required-fields` | Path GUIDs | `IReadOnlyList<RequiredFieldDto>` (Active only) | 200 | 400, 404 |
| `PUT /api/billers/{billerId}/services/{serviceId}/required-fields/{fieldId}` | Admin JWT; Path GUIDs; `UpdateRequiredFieldRequest` | `RequiredFieldDto` | 200 | 400, 401, 403, 404, 409 |
| `DELETE /api/billers/{billerId}/services/{serviceId}/required-fields/{fieldId}` | Admin JWT; Path GUIDs | `{ message: string }` | 200 | 400, 401, 403, 404 |
| `POST /api/billers/{billerId}/services/{serviceId}/validate-input` | Path GUIDs; `ValidateCustomerInputRequest` | `{ valid: true, message }` or `{ valid: false, errors }` | 200 / 400 | 400, 404 |

The request/response field definitions are the C# DTOs in the
[Biller Catalog DTO folder](../src/PayLink.Api/Modules/BillerCatalog/Application/DTOs/):

- `CreateBillerRequest`: `Code`, `Name`, `ServiceType`, `Protocol`, `Status`,
  `AdapterKey`, `Services` (`List<CreateBillerServiceRequest>`).
- `UpdateBillerRequest`: nullable `Code`, `Name`, `ServiceType`, `Protocol`,
  `Status`, `AdapterKey`.
- `CreateBillerServiceRequest` and `UpdateBillerServiceRequest`: `Name`,
  `MinAmount`, `MaxAmount`; `UpdateBillerServiceStatusRequest`: `Status`.
- `CreateRequiredFieldRequest` and `UpdateRequiredFieldRequest`: `Label`,
  `Type`, `ValidationRule`; `ValidateCustomerInputRequest`: `CustomerInputs`
  (`Dictionary<string,string>`).
- `BillerDto`: `Id`, `Code`, `Name`, `ServiceType`, `Protocol`, `Status`,
  `AdapterKey`; `BillerServiceDto`: `Id`, `BillerId`, `Name`, `MinAmount`,
  `MaxAmount`, `Status`; `RequiredFieldDto`: `Id`, `ServiceId`, `Label`, `Type`,
  `ValidationRule`.

For catalog handlers, `BillerCatalogException` maps `Validation` to 400,
`NotFound` to 404, and `Conflict` to 409. These errors have a JSON
`{ "message": "..." }` body. The input-validation failure has
`{ "valid": false, "errors": [...] }`. Other exceptions are not translated by
the catalog helper and may result in an unhandled server error.
Malformed JSON and route-binding failures can also produce framework-level 400
responses; they do not use the catalog exception envelope.

### Biller Integration — TopUpNet callback

| Method and route | Request | Authentication | Responses |
|---|---|---|---|
| `POST /api/biller-callbacks/topupnet` | Raw JSON body described below; headers `X-TopUpNet-Timestamp` and `X-TopUpNet-Signature` | HMAC-SHA256 signature, not bearer authentication | 200 (processed, empty body); 400 (invalid signature, timestamp or payload); 503 (callback secret missing or handoff unavailable) |

The signed body contains `eventId`, `clientReference`, `providerReference`,
`status` (`success` or `failed`), `occurredAt` (timestamp with an explicit
timezone), and optional `errorCode` and `message`. Failed outcomes require a
non-empty `errorCode`. The signature is lowercase 64-character hexadecimal
HMAC-SHA256 over the ASCII timestamp, a period, and the exact raw body bytes.
The timestamp must be within 300 seconds of server time. No response body is
returned for any of the three statuses.

### Notifications — 3 routes

These routes require JWT bearer authentication. Customers can access only their
own notifications; Admin, Support, and SupportEmployee roles can access customer
records.

| Method and route | Request DTO / parameters | Success response DTO | Success | Errors |
|---|---|---|---:|---|
| `POST /api/notifications` | `CreateNotificationRequest` | `NotificationResponse` with `Location: /api/notifications/{id}` | 201 | 400 `{ error: string }`, 401, 403 |
| `GET /api/notifications/{id}` | `id` path GUID | `NotificationResponse` | 200 | 401, 403, 404 |
| `GET /api/notifications/customer/{customerId}` | `customerId` path GUID | `IReadOnlyList<NotificationResponse>` | 200 | 401, 403 |

`CreateNotificationRequest` has `PaymentId`, `CustomerId`, `Channel`,
`Recipient`, `TemplateKey`, and `Values` (`Dictionary<string,string>`).
`NotificationResponse` has `Id`, `PaymentId`, `CustomerId`, `Channel`,
`Recipient`, rendered `Message`, `RetryCount`, `Status`, `CreatedAt`,
`DeliveredAt`, and `LastError`.

### Authentication, Reconciliation, Accounts/Wallet, and Fees/Commissions

- `POST /api/auth/token` issues JWT bearer tokens for non-`System` user
  accounts (`Customer`, `Agent`, `Admin`, `Support`, `SupportEmployee`) with
  valid password hashes. It supports persisted `UserId` compatibility and
  normalized email/mobile identifiers. `GET /api/auth/me` validates the
  authenticated identity against persisted user data.
- `/api/reconciliation/*` routes require `Admin`, `Support`, or
  `SupportEmployee` JWT authorization (see
  [notifications-and-reconciliation.md](./notifications-and-reconciliation.md)).
- `/api/accounts/*`, `/api/admin/customers`, `/api/admin/audit-logs`,
  `/api/fees/*`, and `/api/admin/fees/*` are registered by `Program.cs`.
  Their exact methods, authorization, and implementation locations are in the
  [endpoint inventory](./api-endpoint-inventory.md).

### Health check

`GET /health` has no authentication metadata. It returns 200 with
`{ "status": "Healthy", "database": "Connected" }` when the database is
reachable, otherwise 503 with an empty body.

## Bill inquiries and Payment Processing

| Method and route | Request | Authorization | Success | Important errors |
|---|---|---|---:|---|
| `POST /api/payments/inquiries` | `CreateBillInquiryRequest` (`CustomerId`, `ServiceId`, `Inputs`) | Customer or Agent; persisted actor/profile and ownership checked | 201 | 400, 401, 403, 404, 501, 502, 504 |
| `POST /api/payments` | `CreatePaymentApiRequest` (`ServiceId`, `Amount`, `IdempotencyKey`, optional `InquiryId`, `Inputs`, Agent target `CustomerId`) | Customer or Agent; body actor/role values are ignored and actor is derived from claims | 201 new / 200 replay | 400, 401, 403, 409 |
| `GET /api/payments/{paymentId}` | Payment GUID | Owner customer, processing agent, Admin, Support, SupportEmployee | 200 | 401, 403, 404 |
| `GET /api/payments/by-reference/{reference}` | PayLink reference | Same as payment details | 200 | 401, 403, 404 |
| `GET /api/payments` | Optional `page`, `pageSize`, `state`, `fromUtc`, `toUtc`, `customerId` | Customer/Agent history is scoped; staff may query all history | 200 | 400, 401, 403 |

The inquiry JSON shape is:

```json
{
  "customerId": "customer-guid",
  "serviceId": "service-guid",
  "inputs": { "Account Number": "123456789" }
}
```

`customerId` must identify the authenticated customer or, for an Agent, the
existing customer being served. The response is `BillInquiryResult`:
`inquiryId`, `customerId`, `serviceId`, `amountDue`, `fee`, `total`, `currency`,
`providerReference`, `createdAtUtc`, and `expiresAtUtc`. Monetary values are
decimal EGP values. Inquiry validation uses the persisted active service and
actual configured adapter. Required fields are normalized and validated before
the adapter call. The provider timeout is configured in
`Payments:BillerTimeoutSeconds` (default 10 seconds); unsupported adapters
return 501, provider failures are sanitized, and inquiry records expire after
ten minutes. Inquiries do not hold, debit, or otherwise move wallet funds.

Payment creation JSON shape (`customerId` is required for an Agent and
optional for the owning Customer):

```json
{
  "customerId": "customer-guid",
  "serviceId": "service-guid",
  "amount": 125.00,
  "idempotencyKey": "unique-client-generated-key",
  "inquiryId": "inquiry-guid",
  "inputs": { "Account Number": "123456789" }
}
```

When `inquiryId` is supplied, the persisted inquiry determines the amount, fee,
total, normalized inputs, and provider reference; clients must not treat
`amount` or a client-computed fee as authoritative. Without an inquiry, `amount`
and `inputs` are used by the existing payment pipeline and its server-side fee
calculation. The create response is `PaymentResult`: `paymentId`, `reference`,
`state`, `amount`, `fee`, and `total`.

The initial payment response is 201; an identical idempotent replay is 200 with
`Idempotent-Replay: true`. A new request receives `Idempotent-Replay: false`.
Conflicting details under the same idempotency key return 409. Inquiry-linked
payments must use the persisted amount and fee/total snapshots, inputs, and
provider reference. Payment processing delegates wallet movement and biller
execution to `PaymentProcessingService` and the existing execution pipeline.

Payment details include ordered state history with sanitized provider response
text and associated payment ledger rows. The detail and history-item shape is
`PaymentApiResponse`: `paymentId`, `reference`, `customerId`, nullable
`agentId`, `serviceId`, nullable `inquiryId`, `amount`, `fee`, `total`, `state`,
nullable `providerReference`, UTC `createdAtUtc` and `updatedAtUtc`, ordered
`history`, and ordered `ledger`. History entries contain `fromState`,
`toState`, `atUtc`, sanitized `billerResponse`, and sanitized `errorCode`.
Ledger entries contain `type`, decimal `amount`, `currency`, `reason`, and
`atUtc`. Customer payment history cannot expose another customer's records. An
identical idempotent retry returns the original payment with
`Idempotent-Replay: true`; conflicting details with the same key return 409. No
HTTP endpoint exposes arbitrary credit, hold, capture, or release operations.
There is no manual retry endpoint.

Payment history defaults to page 1 and 50 results; `pageSize` is limited to
1–200. Dates are compared inclusively against payment creation time after
conversion to UTC; `fromUtc` must not be later than `toUtc`. Customers only see
their own payments, Agents only payments they processed, and Support/Admin see
the complete ordered history unless filtered by `customerId`.

## Daily totals reporting and accounting decisions

`GET /api/admin/reports/daily-totals?date=YYYY-MM-DD` is Admin-only. Date
boundaries are UTC and half-open: `[date 00:00:00Z, next date 00:00:00Z)`.
Payment counts are based on payment creation time. `Completed` is successful,
including payments with a later full customer refund (refund does not erase
that the bill was successfully paid). `Failed`, `Rejected`, and the existing
`Refunded` state (failed payment funds released) count as failures; pending and
`Unknown` states are included in total payments but not either final outcome
count.

Earned service fees use each completed payment's historical `Fee` snapshot.
When an actual persisted `REFUND` ledger entry is linked to a completed payment,
the full-payment refund returns the full total, so that payment contributes no
net earned service fee. No current fee rule is used to recompute historical
fees. Commission totals use actual `COMMISSION` ledger entries tied through
`AgentCommission` to a payment and agent, grouped by the ledger entry's own
UTC posting time (not by the payment's creation date). Each qualifying
commission ledger entry is counted once; the schema enforces a one-to-one
commission-to-ledger association and a single commission record per payment.
This repository does not persist a separate platform revenue ledger: payment
fee snapshots and customer refund ledger entries provide the auditable fee
basis needed by this report. Commission credits remain counted as paid unless
a corresponding financial reversal is recorded; no speculative clawback is
inferred.

Payment counts and earned fee snapshots use payment creation time; commission
credits use their ledger posting time. All day boundaries are UTC and
half-open. The report uses database-side counts, sums, and biller grouping,
returns exact decimal values, and returns zero totals and an empty failure
list for an empty date.
