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
configured. The generated document describes the routes currently mapped by
`Program.cs`: Biller Catalog, TopUpNet callback, Notifications, and `/health`.

The Accounts and Wallet and Fees and Commissions mappings are **not** mapped by
the production `Program.cs`; they are described and OpenAPI-tested using an
isolated test host in [person1-api.md](./person1-api.md) and
[person1-openapi.proposed.yaml](./person1-openapi.proposed.yaml). The 20
operations in that file are not production routes. No payment creation or
payment inquiry/status endpoint exists in the source.

The runtime OpenAPI output is not a complete replacement for this inventory:
the Biller Catalog endpoints return `IResult` through a shared helper and do not
declare `.Produces(...)` metadata, and the callback handler accepts raw
`HttpRequest` bytes. Their error/DTO contracts are therefore more completely
specified below than by the generated response metadata. Do not infer that a
route is available from its module mapping alone.

## Routes mapped by `Program.cs`

### Biller Catalog — 15 routes

All Biller Catalog routes currently have **no authentication or authorization
metadata**. This includes the write routes; the API does not enforce an
administrator role. Path IDs are GUIDs. `GET /api/billers` lists only active
billers.

| Method and route | Request DTO / parameters | Success response DTO | Success | Errors |
|---|---|---|---:|---|
| `GET /api/billers` | None | `IReadOnlyList<BillerDto>` | 200 | — |
| `GET /api/billers/{id}` | `id` path GUID | `BillerDto` | 200 | 400, 404, 409 as applicable |
| `POST /api/billers` | `CreateBillerRequest` | `BillerDto` | 201 | 400, 404, 409 as applicable |
| `PUT /api/billers/{id}` | `id` path GUID; `UpdateBillerRequest` | `BillerDto` | 200 | 400, 404, 409 as applicable |
| `PATCH /api/billers/{id}` | `id` path GUID; `UpdateBillerRequest` | `BillerDto` | 200 | 400, 404, 409 as applicable |
| `POST /api/billers/{billerId}/services` | `billerId` path GUID; `CreateBillerServiceRequest` | `BillerServiceDto` | 201 | 400, 404, 409 as applicable |
| `GET /api/billers/{billerId}/services` | `billerId` path GUID | `IReadOnlyList<BillerServiceDto>` | 200 | 400, 404, 409 as applicable |
| `GET /api/billers/{billerId}/services/{serviceId}` | `billerId`, `serviceId` path GUIDs | `BillerServiceDto` | 200 | 400, 404, 409 as applicable |
| `PUT /api/billers/{billerId}/services/{serviceId}` | Path GUIDs; `UpdateBillerServiceRequest` | `BillerServiceDto` | 200 | 400, 404, 409 as applicable |
| `PATCH /api/billers/{billerId}/services/{serviceId}` | Path GUIDs; `UpdateBillerServiceStatusRequest` | `BillerServiceDto` | 200 | 400, 404, 409 as applicable |
| `POST /api/billers/{billerId}/services/{serviceId}/required-fields` | Path GUIDs; `CreateRequiredFieldRequest` | `RequiredFieldDto` | 201 | 400, 404, 409 as applicable |
| `GET /api/billers/{billerId}/services/{serviceId}/required-fields` | Path GUIDs | `IReadOnlyList<RequiredFieldDto>` | 200 | 400, 404, 409 as applicable |
| `PUT /api/billers/{billerId}/services/{serviceId}/required-fields/{fieldId}` | Path GUIDs; `UpdateRequiredFieldRequest` | `RequiredFieldDto` | 200 | 400, 404, 409 as applicable |
| `DELETE /api/billers/{billerId}/services/{serviceId}/required-fields/{fieldId}` | Path GUIDs | `{ message: string }` | 200 | 400, 404, 409 as applicable |
| `POST /api/billers/{billerId}/services/{serviceId}/validate-input` | Path GUIDs; `ValidateCustomerInputRequest` | `{ valid: true, message }` or `{ valid: false, errors }` | 200 / 400 | 400, 404, 409 as applicable |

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

These routes have **no authentication or authorization metadata**.

| Method and route | Request DTO / parameters | Success response DTO | Success | Errors |
|---|---|---|---:|---|
| `POST /api/notifications` | `CreateNotificationRequest` | `NotificationResponse` with `Location: /api/notifications/{id}` | 201 | 400 `{ error: string }` for invalid request/channel or missing/foreign payment |
| `GET /api/notifications/{id}` | `id` path GUID | `NotificationResponse` | 200 | 404 (empty body) |
| `GET /api/notifications/customer/{customerId}` | `customerId` path GUID | `IReadOnlyList<NotificationResponse>` | 200 | No route-specific error mapping |

`CreateNotificationRequest` has `PaymentId`, `CustomerId`, `Channel`,
`Recipient`, `TemplateKey`, and `Values` (`Dictionary<string,string>`).
`NotificationResponse` has `Id`, `PaymentId`, `CustomerId`, `Channel`,
`Recipient`, rendered `Message`, `RetryCount`, `Status`, `CreatedAt`,
`DeliveredAt`, and `LastError`.

### Health check

`GET /health` has no authentication metadata. It returns 200 with
`{ "status": "Healthy", "database": "Connected" }` when the database is
reachable, otherwise 503 with an empty body.

## Implemented mappings not registered by the production host

The Accounts and Wallet and Fees and Commissions endpoint extensions define 20
more mappings. Their complete per-route method, path, operation ID, access
policy, success/error status, and request/response DTO contracts are documented
in [person1-api.md](./person1-api.md), with schemas in
[person1-openapi.proposed.yaml](./person1-openapi.proposed.yaml).

Those module mappings require authenticated claims on protected operations and
validate ownership or persisted actor roles in their services. Anonymous
customer registration is explicitly allowed. The simulated-card top-up is
mapped only in Development/Testing and is absent in Production. The production
host does not configure an authentication provider or map these endpoint
extensions, so these module routes are not available through that host today.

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
