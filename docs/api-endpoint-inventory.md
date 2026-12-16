# PayLink production REST endpoint inventory

The inventory reflects routes mapped by `Program.cs` and the endpoint
registration methods it calls. OpenAPI is available at `GET /openapi/v1.json`
in Development; the generated document declares the JWT bearer scheme and
security requirements for protected operations. Production maps 65 operations.
Development and Testing additionally map the explicitly simulated card top-up
operation (66 operations). No frontend or test-only route is counted.

All protected routes use the `Bearer` JWT scheme unless noted. Role checks are
shown as route policy; handlers/services additionally verify persisted actor
records where applicable. Standard errors use safe ProblemDetails responses
unless a module-specific response contract is stated.

## Authentication and payments

| Method | Path | Purpose | Authorization | Implementation |
|---|---|---|---|---|
| POST | `/api/auth/token` | Issue token using user ID, email, or mobile login | Anonymous; persisted non-System user and password required | [AuthenticationEndpoints.cs](../src/PayLink.Api/Modules/Authentication/Presentation/AuthenticationEndpoints.cs), [JwtTokenService.cs](../src/PayLink.Api/Modules/Authentication/Application/JwtTokenService.cs) |
| GET | `/api/auth/me` | Return the authenticated user's safe profile | Authenticated; persisted user and role must match claims | [AuthenticationEndpoints.cs](../src/PayLink.Api/Modules/Authentication/Presentation/AuthenticationEndpoints.cs) |
| POST | `/api/payments/inquiries` | Ask the configured active biller for an amount and fee quote; no wallet movement | Customer or Agent; persisted actor/profile and customer ownership checked | [PaymentEndpoints.cs](../src/PayLink.Api/Modules/Payments/Presentation/PaymentEndpoints.cs), [BillInquiryService.cs](../src/PayLink.Api/Modules/Payments/Application/Services/BillInquiryService.cs) |
| POST | `/api/payments` | Create/process an idempotent payment through the existing pipeline | Customer or Agent; persisted actor/profile and ownership checked | [PaymentEndpoints.cs](../src/PayLink.Api/Modules/Payments/Presentation/PaymentEndpoints.cs), `PaymentProcessingService` |
| GET | `/api/payments/{paymentId}` | Read payment, sanitized history, and associated ledger entries | Owner customer, processing agent, Admin, Support, or SupportEmployee | [PaymentEndpoints.cs](../src/PayLink.Api/Modules/Payments/Presentation/PaymentEndpoints.cs) |
| GET | `/api/payments/by-reference/{reference}` | Read payment by PayLink reference | Owner customer, processing agent, Admin, Support, or SupportEmployee | [PaymentEndpoints.cs](../src/PayLink.Api/Modules/Payments/Presentation/PaymentEndpoints.cs) |
| GET | `/api/payments` | Paginated, filterable history; staff can inspect the complete history | Authenticated; customer/agent scoped, staff can filter by customer | [PaymentEndpoints.cs](../src/PayLink.Api/Modules/Payments/Presentation/PaymentEndpoints.cs) |

Payment creation accepts an idempotency key. A repeat with identical details
returns the original payment (`200`, `Idempotent-Replay: true`); a different
request using that key returns `409`. Inquiry-based payment uses the persisted
amount, fee, total, and normalized input snapshot; inquiries expire ten minutes
after creation. Unsupported live inquiry adapters are not simulated.

## Accounts, wallets, refunds, customer administration, and audit

| Method | Path | Purpose | Authorization | Implementation |
|---|---|---|---|---|
| POST | `/api/accounts/customers` | Register customer, account, and wallet | Anonymous | [AccountsAndWalletEndpoints.cs](../src/PayLink.Api/Modules/AccountsAndWallet/Presentation/AccountsAndWalletEndpoints.cs) |
| GET | `/api/accounts/customers/{customerId}` | Read profile | Authenticated customer owner or authorized staff | Same |
| PUT | `/api/accounts/customers/{customerId}/mobile-number` | Update customer's mobile number | Customer role; own account only | Same |
| PUT | `/api/accounts/customers/{customerId}/email-address` | Update or clear email address | Customer role; own account only | Same |
| GET | `/api/accounts/customers/{customerId}/wallet` | Read wallet balance | Customer owner or authorized staff | Same |
| GET | `/api/accounts/customers/{customerId}/wallet/transactions` | Read paginated wallet ledger history | Customer owner or authorized staff | Same |
| PUT | `/api/accounts/customers/{customerId}/verification` | Upgrade customer verification | Admin/authorized staff | Same |
| POST | `/api/accounts/customers/{customerId}/block` | Block account with reason | Admin/authorized staff | Same |
| POST | `/api/accounts/customers/{customerId}/unblock` | Unblock account with reason | Admin/authorized staff | Same |
| POST | `/api/accounts/customers/{customerId}/refund-requests` | Request refund for an eligible completed payment | Customer; own payment only | Same |
| POST | `/api/accounts/admin/refund-requests/{refundRequestId}/approval` | Approve pending refund using existing atomic ledger workflow | Admin, Support, or SupportEmployee | Same |
| POST | `/api/accounts/admin/refund-requests/{refundRequestId}/rejection` | Reject pending request without money movement | Admin, Support, or SupportEmployee; reason required | Same |
| GET | `/api/accounts/customers/{customerId}/refund-requests` | List customer's paginated refund requests | Customer; own ID enforced | Same |
| GET | `/api/accounts/admin/refund-requests` | List staff-visible refund requests | Admin, Support, or SupportEmployee | Same |
| GET | `/api/accounts/refund-requests/{refundRequestId}` | Read an individual refund request | Owning customer or authorized staff | Same |
| GET | `/api/admin/customers` | Paginated customer directory with search and verification filter | Admin, Support, or SupportEmployee | Same |
| GET | `/api/admin/audit-logs` | Paginated/filterable audit trail; sensitive snapshots omitted and reasons redacted | Admin, Support, or SupportEmployee | Same |
| GET | `/api/accounts/admin/payment-limits` | Read persisted payment limits | Admin | Same |
| PUT | `/api/accounts/admin/payment-limits/{verificationLevel}` | Update limits with audit reason | Admin | Same |
| POST | `/api/accounts/customers/{customerId}/simulated-card-top-ups` | Explicit simulated top-up; not a real card charge | Authenticated customer; mapped only in Development/Testing | Same |
| POST | `/api/accounts/customers/{customerId}/agent-cash-top-ups` | Record agent cash top-up | Agent; persisted agent and customer checked | Same |

## Fees, commissions, and reports

| Method | Path | Purpose | Authorization | Implementation |
|---|---|---|---|---|
| POST | `/api/fees/quotes` | Calculate read-only fee quote | Authenticated | [FeesAndCommissionsEndpoints.cs](../src/PayLink.Api/Modules/FeesAndCommissions/Presentation/FeesAndCommissionsEndpoints.cs) |
| GET | `/api/admin/fees/rules` | List fee rules | Admin | Same |
| GET | `/api/admin/fees/rules/{feeRuleId}` | Read one fee rule | Admin | Same |
| POST | `/api/admin/fees/rules` | Create sole rule for active service; audit commits atomically | Admin | Same |
| PUT | `/api/admin/fees/rules/{feeRuleId}` | Update existing rule; historical payment snapshots remain unchanged | Admin | Same |
| GET | `/api/admin/fees/promotions` | List promotions, optionally filtered by biller | Admin | Same |
| GET | `/api/admin/fees/promotions/{promotionId}` | Read one promotion | Admin | Same |
| POST | `/api/admin/fees/promotions` | Create promotion | Admin | Same |
| PUT | `/api/admin/fees/promotions/{promotionId}` | Update promotion | Admin | Same |
| GET | `/api/admin/reports/daily-totals?date=YYYY-MM-DD` | Aggregate daily payment, fee, commission, and failed-biller totals | Admin | [DailyTotalsReportEndpoints.cs](../src/PayLink.Api/Modules/Reports/Presentation/DailyTotalsReportEndpoints.cs), [DailyTotalsReportService.cs](../src/PayLink.Api/Modules/Reports/Application/DailyTotalsReportService.cs) |

## Biller catalog

| Method | Path | Purpose | Authorization |
|---|---|---|---|
| GET | `/api/billers` | List active billers | Public |
| GET | `/api/billers/{id}` | Read active biller | Public |
| POST | `/api/billers` | Create biller | Admin |
| PUT / PATCH | `/api/billers/{id}` | Update biller / partial biller update | Admin |
| GET | `/api/admin/billers` | List billers including inactive records | Admin |
| POST | `/api/billers/{billerId}/services` | Create service | Admin |
| GET | `/api/billers/{billerId}/services` | List active services | Public |
| GET | `/api/billers/{billerId}/services/{serviceId}` | Read active service | Public |
| PUT / PATCH | `/api/billers/{billerId}/services/{serviceId}` | Update service / service status | Admin |
| POST | `/api/billers/{billerId}/services/{serviceId}/required-fields` | Create required input field | Admin |
| GET | `/api/billers/{billerId}/services/{serviceId}/required-fields` | List required input fields | Public |
| PUT | `/api/billers/{billerId}/services/{serviceId}/required-fields/{fieldId}` | Update required input field | Admin |
| DELETE | `/api/billers/{billerId}/services/{serviceId}/required-fields/{fieldId}` | Delete required input field | Admin |
| POST | `/api/billers/{billerId}/services/{serviceId}/validate-input` | Validate supplied service inputs | Public |

Implementation: [BillerCatalogEndpoints.cs](../src/PayLink.Api/Modules/BillerCatalog/Presentation/BillerCatalogEndpoints.cs).

## Reconciliation, notifications, callbacks, and health

| Method | Path | Purpose | Authorization |
|---|---|---|---|
| POST | `/api/reconciliation/settlement-files` | Import settlement CSV | Admin, Support, or SupportEmployee |
| GET | `/api/reconciliation/reports` | List reconciliation reports | Admin, Support, or SupportEmployee |
| GET | `/api/reconciliation/reports/{reportId}` | Read report | Admin, Support, or SupportEmployee |
| GET | `/api/reconciliation/reports/{reportId}/differences` | List report differences | Admin, Support, or SupportEmployee |
| GET | `/api/reconciliation/differences/open` | List unresolved differences | Admin, Support, or SupportEmployee |
| GET | `/api/reconciliation/differences/{differenceId}` | Read difference | Admin, Support, or SupportEmployee |
| POST | `/api/reconciliation/differences/{differenceId}/resolve` | Resolve difference | Admin, Support, or SupportEmployee |
| POST | `/api/notifications` | Create notification | Authenticated; customer ownership / staff access enforced |
| GET | `/api/notifications/{id}` | Read notification | Authenticated; customer ownership / staff access enforced |
| GET | `/api/notifications/customer/{customerId}` | List customer notifications | Authenticated; customer ownership / staff access enforced |
| POST | `/api/biller-callbacks/topupnet` | Process TopUpNet callback | HMAC-SHA256 signature and timestamp; no bearer JWT |
| GET | `/health` | Database connectivity health check | Public |

Implementation locations: [ReconciliationEndpoints.cs](../src/PayLink.Api/Modules/Reconciliation/Presentation/ReconciliationEndpoints.cs), [NotificationEndpoints.cs](../src/PayLink.Api/Modules/Notifications/Presentation/NotificationEndpoints.cs), and [BillerIntegrationEndpoints.cs](../src/PayLink.Api/Modules/BillerIntegration/Presentation/BillerIntegrationEndpoints.cs).

## HTTP behavior and remaining gaps

- REST handlers declare request/response types and status metadata for OpenAPI;
  malformed requests use framework validation and safe ProblemDetails.
- The TopUpNet callback retains its raw-body HMAC contract and existing 200,
  400, and 503 behavior.
- No HTTP API exposes arbitrary wallet credit, hold, capture, or release
  operations. No retry endpoint or NetCo adapter is implemented.
