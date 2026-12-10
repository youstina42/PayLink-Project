# Person 1 — Accounts, Wallet, Fees and Commissions API

## Status and scope

This page distinguishes current HTTP routes from application service contracts and proposed HTTP routes. It describes only the assigned AccountsAndWallet and FeesAndCommissions modules.

**No HTTP endpoints are currently registered for either assigned module.** `Program.cs` registers their services and repositories, calls `AddOpenApi`, and maps the generated OpenAPI document only in Development, but it does not map AccountsAndWallet or FeesAndCommissions routes. There are no module controllers. The only current routes in `Program.cs` are `GET /health` and the three `/api/notifications` routes; those are outside this page’s module API scope.

The proposed contracts below are not implemented endpoints. They are recorded in [`person1-openapi.proposed.yaml`](./person1-openapi.proposed.yaml), which is expressly a proposed contract.

## Authentication and authorization status

There is no authentication scheme, `UseAuthentication`, or `UseAuthorization` registration in `Program.cs`. AccountsAndWallet’s `HttpAccountsAndWalletActorContext` can read an authenticated principal’s user ID and role claims, but reading claims does not authenticate a request. Service methods additionally compare actor identity/role with persisted users. Do not treat the actor context as a configured HTTP security boundary.

The OpenAPI proposal intentionally declares **no security scheme** because no scheme is implemented or agreed in the inspected source. Before any proposed endpoint is registered, the team must integrate a trusted authentication provider and authorization middleware, decide registration/login behavior, and ensure the adapter derives actor IDs from the authenticated principal instead of accepting them from request bodies.

Proposed authorization requirements:

- Customer reads, balance, transaction history and refund requests are scoped to the authenticated customer. Existing service reads also permit the service’s privileged roles (`Admin`, `Support`, `SupportEmployee`).
- Verification upgrades, account block/unblock, refund approval, and wallet credit use the existing AccountsAndWallet privileged-role checks (`Admin`, `Support`, `SupportEmployee`).
- Fee-rule updates require a persisted `Admin` role matching the trusted actor context.
- Fee-rule provisioning and commission processing are internal operations and require a trusted persisted `Admin` or `System` actor.
- Fee quote requests should be authenticated and scoped to the caller’s permitted service/payment context by the future HTTP adapter. The current fee calculation method itself does not authenticate callers.

The status codes below are **proposed API mappings**, not behavior already returned by HTTP handlers. Existing service exceptions have no assigned-module HTTP exception mapping.

The proposed JSON uses camelCase names and string enum labels for readability. The current application has no assigned-module HTTP serialization contract; its default enum serialization is not overridden in `Program.cs`. A future route implementation must deliberately map/configure enum serialization to match this proposal or revise the contract before exposing it.

## Implemented and registered endpoints

| Method and route | Status |
|---|---|
| — | No AccountsAndWallet or FeesAndCommissions HTTP routes are registered. `IAccountsAndWalletService` and `IFeesAndCommissionsService` are internal application contracts, not endpoints. |

## Proposed external routes

The following designs are conservative adapters over existing service operations and DTOs. The route names and HTTP status mappings are proposals.

| Proposed operation | Service contract / request | Response | Proposed success and errors | Authorization and main validation |
|---|---|---|---|---|
| `POST /api/accounts/customers` | `RegisterCustomerAsync(RegisterCustomerRequest)`. Body: `name`, `password`, `currency`, `registrationOperationId`. | `CustomerRegistrationDto` (`customerId`, `accountId`, `walletId`, `verificationLevel`). | `201`; `400` invalid input; `409` reused registration operation. | Signup/authentication policy is pending. Name and password required; password at least 8 characters; currency EGP; operation ID non-empty. Password is hashed by the existing service and is never returned. |
| `GET /api/accounts/customers/{customerId}` | `GetCustomerAsync(customerId)`. UUID path parameter. | `CustomerInformationDto`. | `200`; `400`, `401`, `403`, `404`. | Authenticated owner or privileged role. Unknown customer maps to `404`. |
| `GET /api/accounts/customers/{customerId}/wallet` | `GetWalletBalanceAsync(customerId)`. UUID path parameter. | `WalletBalanceDto` with available/held balances and currency. | `200`; `400`, `401`, `403`, `404`. | Authenticated owner or privileged role. Balances are ledger-derived. |
| `GET /api/accounts/customers/{customerId}/wallet/transactions` | `GetTransactionHistoryAsync(customerId)`. UUID path parameter. | Array of `WalletTransactionDto`. | `200`; `400`, `401`, `403`, `404`. | Authenticated owner or privileged role. The current service has no pagination contract; pagination is not implied by this proposal. |
| `PUT /api/accounts/customers/{customerId}/verification` | `UpgradeVerificationAsync(UpgradeVerificationRequest)`. Proposed body: `reason`; customer ID comes from the path and actor ID from trusted claims. | `CustomerInformationDto`. | `200`; `400`, `401`, `403`, `404`, `409`. | Admin/Support/SupportEmployee. Reason required; service upgrades to Verified and audits the change. |
| `POST /api/accounts/customers/{customerId}/block` | `BlockAccountAsync(AccountBlockRequest)`. Body: `reason`, optional `expiresAt`; actor ID comes from claims. | `AccountStatusDto`. | `200`; `400`, `401`, `403`, `404`, `409`. | Admin/Support/SupportEmployee. Reason required; expiration, if supplied, must be in the future. |
| `POST /api/accounts/customers/{customerId}/unblock` | `UnblockAccountAsync(AccountBlockRequest)`. Body: `reason`; actor ID comes from claims. | `AccountStatusDto`. | `200`; `400`, `401`, `403`, `404`, `409`. | Admin/Support/SupportEmployee. Reason required; account must be blocked. |
| `POST /api/accounts/customers/{customerId}/refund-requests` | `RequestRefundAsync(RefundRequestCommand)`. Body: `paymentId`, `reason`; customer and actor IDs are derived from route/claims. | `RefundRequestDto` with Pending status. | `201`; `400`, `401`, `403`, `404`, `409`. | Authenticated customer may request a refund only for their own completed payment. Full-payment only; one request per payment. No refund is credited at request time. |
| `POST /api/admin/refund-requests/{refundRequestId}/approval` | `ApproveRefundAsync(ApproveRefundCommand)`. Body: `reason`; approver ID comes from claims. | `RefundRequestDto` with Approved status and decision data. | `200`; `400`, `401`, `403`, `404`, `409`. | Admin/Support/SupportEmployee. Only pending requests for completed payments may be approved; approval credits the full eligible payment amount and creates ledger/audit records atomically. |
| `POST /api/fees/quotes` | `CalculateFeeQuoteAsync(FeeCalculationRequest)`. Body: `serviceId`, `paymentAmount`. | `FeeQuoteResult`, including fee, rule/promotion IDs and server-generated `quotedAtUtc`. | `200`; `400`, `401`, `403`, `404`, `409`. | Proposed authenticated caller; enforce caller’s service/payment scope. Positive amount with at most two decimal places and within active service limits. This is a quote, not payment authorization or a persisted fee lock. |
| `PUT /api/admin/fees/rules/{feeRuleId}` | `UpdateFeeRuleAsync(UpdateFeeRuleRequest)`. Body: `type`, `value`, `minimumFee`, serialized `tiers`, `reason`; `feeRuleId` comes from the route and `actorUserId` is derived from authenticated claims, not the request. | `FeeRuleDto`. | `200`; `400`, `401`, `403`, `404`, `409`. | Admin only. The actor ID must match the authenticated actor and the persisted administrator identity/role. The fee-rule ID identifies the target rule; it is not required to match the administrator's actor ID. Validates fee configuration and reason; audited atomically. |

## Internal service operations — not proposed as public routes

These are real application service methods but are not HTTP endpoints. They must be called only by trusted application workflows or carefully authorized adapters:

| Service operation | Input and output contract | Internal authorization/validation contract | HTTP method/route/status |
|---|---|---|---|
| `ValidatePaymentAsync` | `PaymentLimitCheckRequest` → `Task` (success or exception). | Payment amount must be positive and within configured single/daily limits; customer account must be allowed to spend. Internal Payment Processing call. | None; internal only. |
| `CreditWalletAsync` | `CreditWalletRequest` → `WalletTransactionDto`. | Admin/Support/SupportEmployee actor; positive amount, EGP matching wallet, reason and operation ID; optional payment must belong to customer; idempotent. Do not expose as arbitrary credit. | None; internal/admin workflow only. |
| `HoldFundsAsync` | `HoldFundsRequest` → `FundsHoldDto`. | Customer, assigned Agent, or System actor; payment must belong to customer and be Initiated/FundsHeld; amount must equal payment total; account, limits, currency and available balance are checked. | None; internal payment workflow only. |
| `ReleaseFundsAsync` / `CaptureFundsAsync` | `holdId`, `actorUserId`, `reason` → `WalletTransactionDto`. | System/Admin/Support/SupportEmployee actor; active hold and persisted Failed/Completed payment state respectively; operation is idempotent. | None; internal payment outcome workflow only. |
| `ProcessPaymentOutcomeAsync` | `PaymentOutcomeRequest` → nullable `WalletTransactionDto`. | System/Admin/Support/SupportEmployee actor; only matching persisted confirmed failure/success moves funds. Unknown returns no movement. | None; internal payment workflow only. |
| `TopUpByCardAsync` | `TopUpWalletRequest` → `WalletTransactionDto`. | Customer may top up only their own wallet; positive amount, currency match, reason and operation ID. The card method is simulated and has no processor. | None; no proposed public route until a card processor and its verified payment contract exist. |
| `TopUpByAgentCashAsync` | `AgentCashTopUpRequest` → `WalletTransactionDto`. | Agent role and persisted Agent record; authenticated agent ID must equal the supplied agent ID; positive amount, EGP wallet match, reason and idempotency checks. | None; no proposed public route until agent cash-handling/reconciliation controls are agreed. |
| `RequestRefundAsync` / `ApproveRefundAsync` | `RefundRequestCommand` → `RefundRequestDto`; `ApproveRefundCommand` → `RefundRequestDto`. | Customer may request only for their own completed payment, once. Admin/Support/SupportEmployee may approve only a pending request for a completed payment; the full eligible amount is credited and audited atomically. | Proposed restricted routes are listed above; no current HTTP handlers/status mapping. |
| `GetAuditTrailAsync` | `entityId` → `IReadOnlyList<AuditLogDto>`. | Authenticated owner/actor or privileged role; ledger ownership is checked for non-privileged reads. | None; not proposed until audit visibility policy and HTTP mapping are agreed. |
| `CalculateFeeAsync` | `FeeCalculationRequest` → `FeeCalculationResult`. | Internal authoritative payment-time calculation; validates amount, active service, persisted unambiguous rule and promotion using server time. Caller must be a trusted payment workflow; the service method itself does not authenticate. | None; internal Payment Processing contract. |
| `CalculateFeeQuoteAsync` | `FeeCalculationRequest` → `FeeQuoteResult`. | Read-only quote; same amount/service/rule validation, with server-generated quote time. No payment authorization or reservation. | Proposed restricted quote route listed above; no current handler/status mapping. |
| `ProvisionFeeRuleIfMissingAsync` | `FeeRuleProvisioningRequest` → `FeeRuleDto`. | Trusted Admin/System actor; active service and valid rule; create-if-missing and does not overwrite existing configuration. | None; internal biller/service provisioning contract. |
| `UpdateFeeRuleAsync` | `UpdateFeeRuleRequest` → `FeeRuleDto`. | Admin actor must match trusted context and persisted `User.Role`; rule validation, reason, and audit are required. | Proposed Admin-only route listed above; no current handler/status mapping. |
| `ProcessAgentCommissionAsync` | `paymentId` → nullable `AgentCommissionResult`. | Trusted Admin/System actor; only persisted Completed agent payments; uses original stored fee, correct agent wallet and idempotent transactional persistence. | None; Payment Processing internal callback only. |

These are internal service contracts, not implicit public API capabilities. In particular, arbitrary credits, holds, captures, payment outcome changes and commission awards must not be exposed as unrestricted customer routes.

## Integration dependencies

1. Implement authentication and authorization middleware and agree the token/identity contract; none is currently configured.
2. Implement controllers or minimal API route handlers and explicit exception-to-HTTP mappings. No assigned-module route handlers currently exist.
3. Keep Payment Processing as the owner of payment state transitions and connect its production pipeline to the real wallet operations. Hard Case 4 currently proves wallet reservation concurrency through a **test-only payment pipeline**; it does not prove complete production orchestration or persisted insufficient-funds rejection handling.
4. Configure `PAYLINK_TEST_SQLSERVER` in shared CI if SQL Server integration tests are expected to run there. Local independent SQL Server verification passed, but CI execution is not guaranteed.

The project’s existing route style is minimal APIs under `/api/...`; proposed paths follow that convention without asserting that they are implemented.
