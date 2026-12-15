# Payment-related API reference

This inventory separates routes actually mapped by the application host from
module endpoint mappings that are implemented in code but are not registered by
the host. Route behavior and DTO names below come from the endpoint handlers and
their service contracts, not from the student brief.
JSON request/response field names use ASP.NET Core's web JSON defaults
(camelCase); DTO names below use their C# type names.

## OpenAPI availability and scope

[`Program.cs`](../src/PayLink.Api/Program.cs) registers ASP.NET Core OpenAPI and exposes
`GET /openapi/v1.json` only in the Development environment. No Swagger UI is
configured. The generated document describes all routes currently mapped by
`Program.cs`: Authentication, Accounts and Wallet, Fees and Commissions,
Biller Catalog, TopUpNet callback, Notifications, Reconciliation, and `/health`.
Global `ProblemDetails` exception handling is configured for unexpected server
errors without exposing internal exception details, and CORS is allowlisted
through `Cors:AllowedOrigins` (including `http://localhost:5173` and
`https://localhost:5173` in Development).

The Accounts and Wallet and Fees and Commissions mappings are mapped by
`Program.cs` (`MapAccountsAndWalletEndpoints()` and
`MapFeesAndCommissionsEndpoints()`), and their detailed DTO contracts are
documented in [person1-api.md](./person1-api.md) and
[person1-openapi.proposed.yaml](./person1-openapi.proposed.yaml). No payment
creation or payment inquiry/status HTTP endpoint exists yet in the source.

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

- `POST /api/auth/token` issues JWT bearer tokens for active non-`System` user
  accounts (`Customer`, `Agent`, `Admin`, `Support`, `SupportEmployee`) with
  valid PBKDF2 password hashes.
- `/api/reconciliation/*` routes require `Admin`, `Support`, or
  `SupportEmployee` JWT authorization (see
  [notifications-and-reconciliation.md](./notifications-and-reconciliation.md)).
- `/api/accounts/*`, `/api/fees/*`, and `/api/admin/fees/*` (20 operations,
  with the simulated-card top-up route mapped only in Development/Testing) are
  registered by `Program.cs` and documented in
  [person1-api.md](./person1-api.md) and
  [person1-openapi.proposed.yaml](./person1-openapi.proposed.yaml).

### Health check

`GET /health` has no authentication metadata. It returns 200 with
`{ "status": "Healthy", "database": "Connected" }` when the database is
reachable, otherwise 503 with an empty body.

## Payment Processing HTTP/API gaps

There are no HTTP endpoints for payment creation, bill inquiry, payment status,
payment search, or payment retry. The following are internal application types,
not REST DTOs:

- `CreatePaymentRequest` and `PaymentResult` in
  [PaymentProcessingDtos.cs](../src/PayLink.Api/Modules/Payments/Application/DTOs/PaymentProcessingDtos.cs).
- `IPaymentProcessingService.CreatePaymentAsync` in
  [IPaymentProcessingService.cs](../src/PayLink.Api/Modules/Payments/Application/Interfaces/IPaymentProcessingService.cs).

Consequently, no HTTP method, route, HTTP auth policy, status code, or HTTP
mapping for `PaymentIdempotencyConflictException` is currently implemented.
`docs/payment-idempotency.md`'s 409 note is a future API mapping only. The
Accounts and Wallet refund-request endpoints concern refunds of completed
payments and are distinct from the failed-payment hold release state transition.
