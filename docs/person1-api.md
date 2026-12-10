# Person 1 — Accounts, Wallet, Fees and Commissions API

## Status

The AccountsAndWallet and FeesAndCommissions Presentation files contain **19 implemented endpoint mappings**. They have been exercised through an isolated Kestrel Testing host. Production [`Program.cs`](../src/PayLink.Api/Program.cs) does not map either endpoint extension, does not configure authentication/authorization middleware, and does not bind commission or provisioner options. Consequently, these are implemented mappings—not currently registered production routes.

The isolated host configures a test-only header authentication handler, Kestrel on a dynamic loopback port, EF InMemory test data, Problem Details, and built-in OpenAPI. Its generated document verifies route metadata and responses but is not a production OpenAPI document. It intentionally has no production security scheme.

Protected mappings require authenticated claims. Their services also validate actor identity and, for privileged financial/administrative operations, the persisted user role/profile. An actual production authentication provider and token/claim contract remain a team decision; none is invented here.

## Implemented mappings

`customerId`, `feeRuleId`, `refundRequestId`, and `promotionId` are GUID route parameters. Actor IDs are derived from the authenticated principal rather than accepted from request bodies.

| Method and path | Operation ID | Access rule | Success | Documented error statuses |
|---|---|---|---:|---|
| `POST /api/accounts/customers` | `RegisterCustomer` | Anonymous registration mapping; production abuse controls/auth policy remain to be decided | 201 | 400, 409, 500 |
| `GET /api/accounts/customers/{customerId}` | `GetCustomer` | Authenticated owner or permitted persisted privileged reader | 200 | 401, 403, 404, 500 |
| `GET /api/accounts/customers/{customerId}/wallet` | `GetWalletBalance` | Authenticated owner or permitted persisted privileged reader | 200 | 401, 403, 404, 500 |
| `GET /api/accounts/customers/{customerId}/wallet/transactions` | `GetWalletTransactionHistory` | Authenticated owner or permitted persisted privileged reader | 200 | 401, 403, 404, 500 |
| `PUT /api/accounts/customers/{customerId}/verification` | `UpgradeCustomerVerification` | Admin, Support, or SupportEmployee; persisted actor validation | 200 | 400, 401, 403, 404, 409, 500 |
| `POST /api/accounts/customers/{customerId}/block` | `BlockCustomerAccount` | Admin, Support, or SupportEmployee; persisted actor validation | 200 | 400, 401, 403, 404, 409, 500 |
| `POST /api/accounts/customers/{customerId}/unblock` | `UnblockCustomerAccount` | Admin, Support, or SupportEmployee; persisted actor validation | 200 | 400, 401, 403, 404, 409, 500 |
| `POST /api/accounts/customers/{customerId}/refund-requests` | `RequestRefund` | Customer; service checks ownership and completed payment | 202 | 400, 401, 403, 404, 409, 500 |
| `POST /api/accounts/admin/refund-requests/{refundRequestId}/approval` | `ApproveRefund` | Admin, Support, or SupportEmployee; persisted actor validation | 200 | 400, 401, 403, 404, 409, 500 |
| `POST /api/accounts/customers/{customerId}/simulated-card-top-ups` | `SimulatedCardTopUp` | Customer; own wallet | 200 | 400, 401, 403, 404, 409, 500 |
| `POST /api/accounts/customers/{customerId}/agent-cash-top-ups` | `AgentCashTopUp` | Agent; service validates persisted Agent profile and customer/wallet | 200 | 400, 401, 403, 404, 409, 500 |
| `POST /api/fees/quotes` | `CalculateFeeQuote` | Any authenticated actor with valid identity; read-only quote | 200 | 400, 401, 403, 404, 409, 500 |
| `PUT /api/admin/fees/rules/{feeRuleId}` | `UpdateFeeRule` | Admin; service validates claim/context and persisted user role | 200 | 400, 401, 403, 404, 409, 500 |
| `GET /api/accounts/admin/payment-limits` | `GetPaymentLimitRules` | Admin; persisted role validation | 200 | 401, 403, 500 |
| `PUT /api/accounts/admin/payment-limits/{verificationLevel}` | `UpdatePaymentLimitRule` | Admin; persisted role validation | 200 | 400, 401, 403, 404, 500 |
| `GET /api/admin/fees/promotions` | `GetPromotions` | Admin; optional `billerId` query filter | 200 | 401, 403, 404, 500 |
| `GET /api/admin/fees/promotions/{promotionId}` | `GetPromotion` | Admin; persisted role validation | 200 | 401, 403, 404, 500 |
| `POST /api/admin/fees/promotions` | `CreatePromotion` | Admin; existing biller and non-overlap validation | 201 | 400, 401, 403, 404, 409, 500 |
| `PUT /api/admin/fees/promotions/{promotionId}` | `UpdatePromotion` | Admin; persisted role and non-overlap validation | 200 | 400, 401, 403, 404, 409, 500 |

The simulated-card route is mapped only when the environment is Development or Testing. It accepts no card data and performs no real charge. The dedicated HTTP tests verify that it is absent from the Production test host's generated OpenAPI.

Fee quotes require authentication but do not claim customer ownership of a biller service: the current quote request contains a service ID and amount, and the mapping does not perform payment authorization. Payment Processing must enforce its own payment/customer/service relationship.

## Request and response contracts

HTTP request/response types are separate from EF entities. They use camelCase JSON names and GUID/date/date-time formats. Required request fields and response DTO schemas are specified in [`person1-openapi.proposed.yaml`](./person1-openapi.proposed.yaml). `DateOnly` promotion boundaries are inclusive; optional block expiry is a `DateTimeOffset`.

Registration requires `name`, `password`, `currency`, and `registrationOperationId`; only EGP is currently supported. The password is never returned. Financial request values use decimal amounts, with service-level validation for positive values, cents precision, limits and persisted configuration. Error bodies from mapped operations are Problem Details; unexpected service exceptions return generic 500 details and are not included in responses or application log messages.

The HTTP fee-rule update accepts `Fixed`, `Percentage`, or `Tiered`. `Promotional` is not a valid persisted fee-rule type; promotions are represented by `Promotion` date periods. The mapping was corrected to reject the incompatible enum value before service execution.

The JSON proposal records required roles as descriptive `x-required-role` extensions. It does not declare an OpenAPI `securityScheme` because the production authentication scheme is not configured. ASP.NET's generated OpenAPI currently reports operations, request/response schemas and declared status codes but does not express a production scheme.

## Financial and authorization boundaries

- No public arbitrary wallet credit, hold, release, capture, payment-outcome mutation, or commission-award route is mapped.
- Refund requests are for eligible completed payments; credit occurs only after privileged approval. The current service supports full-payment refunds only.
- An `Unknown` payment outcome is not automatically released or captured.
- Fee-rule, limit-rule, and promotion administration validate authenticated actor IDs and persisted roles in the service, and record reasoned audit events transactionally.
- Promotion writes use inclusive overlap checks in a serializable transaction. SQL Server concurrency verification is pending when the SQL test connection is unavailable.
- Agent commission processing remains an internal service call; it uses the stored fee, configurable rate, commission marker and ledger transaction.

## Configuration and provisioning

The commission option is `FeesAndCommissions:AgentCommissionRatePercent`, default **40**, valid from 0 to 100. Production must bind `FeesAndCommissionsOptions` for a non-default rate. Initial rule provisioning options are under `FeesAndCommissions:InitialFeeRules`, including four catalog IDs (`ElectricityServiceId`, `WaterServiceId`, `MobileTopUpServiceId`, `InternetServiceId`). They must be actual active `BillerService` IDs supplied by Biller Catalog; placeholders or guessed IDs must not be used. Configurable fee values default to electricity/water 2.50 EGP, mobile 1.5% with 1 EGP minimum, and internet 2 EGP through 200 EGP / 4 EGP above.

Payment limits are persisted in existing `LimitRule` rows, not process configuration. Admin mappings update the Basic and Verified rows in place, with monetary precision/consistency validation and audit history. Default limits remain 5 EGP minimum, 10,000 EGP maximum, 5,000 EGP Basic daily, and 30,000 EGP Verified daily. Subsequent AccountsAndWallet validation reads persisted values.

`InitialFeeRuleProvisioner` validates all configured service IDs and rules before the first write, preserves existing administrator-modified rules, and can be safely rerun after partial provisioning. It is not registered or invoked in production. It requires a real active catalog and an existing trusted Admin/System actor; it must not be run in an unauthenticated startup scope or with a fabricated privileged user.

## Proposed production integration (not applied)

The following changes are the integration contract only. They are **not** applied to shared `Program.cs`, the solution, CI, or authentication configuration.

1. **Authentication/authorization:** choose and configure the team's trusted provider, claim mapping, issuer/audience/validation and role policy. Then register:

   ```csharp
   builder.Services.AddAuthentication(/* selected production scheme */);
   builder.Services.AddAuthorization();
   ```

   No scheme name or token format is proposed here. Ensure authenticated user ID and role claims are consistent with persisted `User` records.

2. **Problem Details and middleware:** register and order the framework handlers:

   ```csharp
   builder.Services.AddProblemDetails();
   // After app.Build(), before endpoint execution:
   app.UseExceptionHandler();
   app.UseStatusCodePages();
   app.UseAuthentication();
   app.UseAuthorization();
   ```

   Keep the module's explicit safe error mappings; do not expose exception messages or sensitive values.

3. **Endpoint extensions:** import both Presentation namespaces and, after middleware:

   ```csharp
   app.MapAccountsAndWalletEndpoints();
   app.MapFeesAndCommissionsEndpoints();
   ```

   Review anonymous registration policy before exposing it. Keep the simulated-card mapping environment-gated; it must remain absent in Production.

4. **Commission options:** bind and validate before `FeesAndCommissionsService` is constructed:

   ```csharp
   builder.Services.AddOptions<FeesAndCommissionsOptions>()
       .BindConfiguration(FeesAndCommissionsOptions.SectionName)
       .Validate(options => options.AgentCommissionRatePercent is >= 0m and <= 100m,
           "Agent commission rate must be between zero and one hundred.")
       .ValidateOnStart();
   ```

5. **Initial fee-rule provisioner:** bind `InitialFeeRuleProvisioningOptions` at `InitialFeeRuleProvisioningOptions.SectionName` and register `InitialFeeRuleProvisioner` as scoped. Do not invoke it until Biller Catalog has persisted active service IDs and a trusted persisted Admin/System actor is available in the actor context. Current startup has neither a catalog integration nor a safe startup actor context, so an automatic startup invocation is not proposed.

6. **Production OpenAPI:** `Program.cs` already registers `AddOpenApi()` and maps `/openapi/v1.json` only in Development. Once production route/auth policy is approved, production exposure can be explicitly enabled and protected, for example:

   ```csharp
   if (app.Configuration.GetValue<bool>("OpenApi:ExposeInProduction"))
       app.MapOpenApi().RequireAuthorization();
   ```

   Configure a documented security scheme only after the actual provider is chosen. Do not treat the isolated test-host document as production output.

7. **Solution and CI:** the dedicated test project is intentionally not in `PayLink.sln`. When approved, add it with:

   ```powershell
   dotnet sln PayLink.sln add tests/PayLink.Person1.Api.Tests/PayLink.Person1.Api.Tests.csproj
   ```

   Add a CI test step for `dotnet test tests/PayLink.Person1.Api.Tests/PayLink.Person1.Api.Tests.csproj`. To execute SQL Server tests, securely inject the GitHub Actions secret as `PAYLINK_TEST_SQLSERVER`; never print or commit the connection. The project already runs with SQL tests skipped when that environment variable is absent.

## Verification commands and evidence

```powershell
dotnet build PayLink.sln
dotnet test PayLink.sln --collect:"XPlat Code Coverage"
dotnet test tests/PayLink.Person1.Api.Tests/PayLink.Person1.Api.Tests.csproj
```

The dedicated project targets .NET 9 and uses xUnit, Kestrel, the actual module mappings/services, an isolated EF InMemory store, and test-only authentication. Its SQL Server integration cases use actual migrations and uniquely named databases. InMemory coverage does not demonstrate SQL Server transaction/concurrency behavior. The final local result table and current domain line coverage are recorded after the final verification run in this document and the module documentation.

OpenAPI verification compares the 19 expected path/method/operation-ID combinations and selected schema, required-field, status and environment properties to `/openapi/v1.json` from the isolated Testing host. The project owner additionally reports independent YAML parsing, reference resolution and example-schema checks for the proposal. No full formal OpenAPI validation was performed; the generated JSON tests do not substitute for that validation.

### Assistant-run verification without SQL Server (11-12-2026)

- `dotnet build PayLink.sln`: succeeded with 0 warnings and 0 errors.
- `dotnet test PayLink.sln --collect:"XPlat Code Coverage"`: 102 passed, 12 skipped, 0 failed.
- `dotnet test tests/PayLink.Person1.Api.Tests/PayLink.Person1.Api.Tests.csproj`: 42 passed, 7 skipped, 0 failed.
- Combined across those separate commands: 144 passed, 19 skipped, 0 failed. The dedicated-project SQL tests were skipped because `PAYLINK_TEST_SQLSERVER` was unavailable; SQL persistence and concurrency have not been independently verified here.
- The solution Cobertura report measured AccountsAndWallet Domain at 71.43% (10/14 lines) and FeesAndCommissions Domain at 80.58% (112/139 lines). The dedicated test project is not in the solution and is excluded from that report.
- Generated OpenAPI HTTP regression tests passed for all 19 operations in the isolated Testing host. The proposed YAML was checked for 19 unique operation IDs, component reference targets, paths and declared path parameters. No YAML parser or full OpenAPI validator was installed, so those checks are targeted structural checks, not full specification validation. Examples use synthetic UUID placeholders and do not identify persisted catalog records.
- `PAYLINK_TEST_SQLSERVER` was unavailable, so the 7 new real-SQL Server cases were skipped; no production database was accessed.

### Latest owner-verified SQL Server run (11-12-2026)

The project owner independently ran both test suites with SQL Server configured and reported successful builds:

| Suite | Passed | Failed | Skipped |
|---|---:|---:|---:|
| `PayLink.sln` | 116 | 0 | 0 |
| `PayLink.Person1.Api.Tests` | 49 | 0 | 0 |
| Combined | 165 | 0 | 0 |

All seven newly added SQL Server integration tests passed. From the latest solution report, [`coverage.cobertura.xml`](../tests/PayLink.Tests/TestResults/0d72a780-eac4-458d-b62a-cc0f56f7666d/coverage.cobertura.xml), AccountsAndWallet Domain line coverage is **71.43% (10/14)** and FeesAndCommissions Domain line coverage is **80.58% (112/139)**. These are solution-report, module-specific figures; the separate Person 1 project is not included in that report.

The independent YAML, reference and example-schema checks are recorded, but a full formal OpenAPI validation remains outstanding. The 19 endpoint mappings described above are still not registered in the production host; the SQL-enabled test result does not change that integration status.

## Remaining team dependencies

- Production `Program.cs` authentication, authorization, error middleware, endpoint mapping, commission options binding and provisioner registration remain unintegrated.
- Biller Catalog must provide real active service IDs and an authorized provisioning workflow.
- Person 3 owns production payment orchestration: validate limits and account state; calculate and persist the authoritative fee/payment total; call holds and confirmed outcome handling; and invoke commission only after a persisted completed agent payment. The existing Hard Case 4 test-only pipeline does not prove complete production orchestration or rejected-payment persistence.
- Shared `PayLink.sln` and CI integration are still pending approval. The solution test command does not discover the dedicated project until it is added to the solution; run its explicit project command meanwhile.
- Authentication identity contract, registration abuse controls, and any customer identity uniqueness schema changes require team agreement.
