# Person 1 — Accounts, Wallet, Fees and Commissions API

## Status

The AccountsAndWallet and FeesAndCommissions modules now expose customer/staff refund management, customer/audit administration, and complete fee-rule administration. Their endpoint mappings are registered in production [`Program.cs`](../src/PayLink.Api/Program.cs), together with JWT bearer authentication/authorization, global `ProblemDetails` handling, allowlisted CORS, bill inquiry/payment routes, and daily totals reporting. See the [production endpoint inventory](./api-endpoint-inventory.md) for all production paths, methods, authorization, and implementation locations.

Protected mappings require valid JWT bearer claims. Their services also validate actor identity and, for privileged financial/administrative operations, the persisted user role/profile. `System` service accounts cannot obtain login tokens via `POST /api/auth/token`.

The isolated Testing host verifies module OpenAPI route metadata, while
`tests/PayLink.Tests/ProductionHostIntegrationTests.cs` verifies actual
`Program.cs` wiring, JWT RBAC, CORS, safe errors, generated bearer security
metadata, payment/report endpoints, and real `PaymentBillerAdapter` selection.

## Implemented mappings

`customerId`, `feeRuleId`, `refundRequestId`, and `promotionId` are GUID route
parameters. Actor IDs are derived from authenticated principals rather than
accepted from request bodies. The old 20-operation table has been replaced by
the current complete [endpoint inventory](./api-endpoint-inventory.md).

The simulated-card route is mapped only when the environment is Development or Testing. It accepts no card data and performs no real charge.

Fee quotes require authentication but do not claim customer ownership of a biller service: the current quote request contains a service ID and amount, and the mapping does not perform payment authorization. Payment Processing must enforce its own payment/customer/service relationship.

## Request and response contracts

HTTP request/response types are separate from EF entities. They use camelCase JSON names and GUID/date/date-time formats. The current schema is emitted by the Development endpoint `GET /openapi/v1.json`; the old YAML is a historical proposal. `DateOnly` promotion boundaries are inclusive; optional block expiry is a `DateTimeOffset`.

Registration requires `name`, `password`, `currency`, `registrationOperationId`, and a unique E.164 `mobileNumber`; optional email addresses are normalized and unique. Passwords are never returned. `GET /api/accounts/customers/{customerId}` returns mobile/email only to the customer owner or authorized staff. Financial request values use decimal amounts, with service-level validation for positive values, cents precision, limits and persisted configuration. Error bodies use Problem Details; unexpected service exceptions return generic 500 details.

The HTTP fee-rule update accepts `Fixed`, `Percentage`, or `Tiered`. `Promotional` is not a valid persisted fee-rule type; promotions are represented by `Promotion` date periods. The mapping was corrected to reject the incompatible enum value before service execution.

The production generated OpenAPI declares an HTTP Bearer JWT security scheme and applies it to protected endpoints; anonymous token issuance and the signed TopUpNet callback are not marked as bearer-protected.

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

`InitialFeeRuleProvisioner` validates all configured service IDs and rules before the first write, preserves existing administrator-modified rules, and can be safely rerun after partial provisioning. It is registered but intentionally not invoked automatically at startup. It requires a real active catalog and an existing trusted Admin/System actor; it must not be run in an unauthenticated startup scope or with a fabricated privileged user.

## Historical production-integration proposal (superseded)

> The following proposal predates the current composition-root integration and
> is preserved as project history only. It is not a to-do list: `Program.cs`
> currently configures JWT authentication/authorization, safe error handling,
> CORS, module services, and the production route groups. The simulated-card
> mapping remains Development/Testing-only. Do not apply these historical
> registration snippets a second time.

<details>
<summary>Superseded proposal text</summary>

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

7. **Solution and CI (historical proposal, superseded):** `tests/PayLink.Person1.Api.Tests/PayLink.Person1.Api.Tests.csproj` is included in `PayLink.sln`. The earlier proposal's statement that CI omitted this project's SQL Server tests is no longer current: `.github/workflows/ci.yml` now runs its SQL Server integration filter and verifies a nonempty, zero-skip TRX result. This workflow edit has not yet been executed by GitHub Actions, so it remains source-inspected rather than CI-run evidence.

</details>

## Verification commands and evidence

```powershell
dotnet build PayLink.sln
dotnet test PayLink.sln --collect:"XPlat Code Coverage"
dotnet test tests/PayLink.Person1.Api.Tests/PayLink.Person1.Api.Tests.csproj
```

The dedicated project targets .NET 9 and uses xUnit, Kestrel, the actual module mappings/services, an isolated EF InMemory store, and test-only authentication. Its SQL Server integration cases use actual migrations and uniquely named databases. InMemory coverage does not demonstrate SQL Server transaction/concurrency behavior. The historical local results below are retained with their dates and limitations; the current audit's verification is reported in the compliance matrix and final report.

OpenAPI verification compares the 20 expected path/method/operation-ID combinations and selected schema, required-field, status and environment properties to `/openapi/v1.json` from the isolated Testing host. The project owner additionally reports independent YAML parsing, reference resolution and example-schema checks for the proposal. No full formal OpenAPI validation was performed; the generated JSON tests do not substitute for that validation.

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

Historical local measurement: seven newly added SQL Server integration tests were reported as passing, and a local solution report (`coverage.cobertura.xml`, generated under the untracked `tests/PayLink.Tests/TestResults/` output) was reported to show AccountsAndWallet Domain line coverage of **71.43% (10/14)** and FeesAndCommissions Domain line coverage of **80.58% (112/139)**. That report artifact is not present in the current workspace, so these results could not be independently verified or reproduced. These are solution-report, module-specific figures; the separate Person 1 project is not included in that report.

The independent YAML, reference and example-schema checks are recorded, but a full formal OpenAPI validation remains outstanding. The historical note above that the 20 endpoint mappings were absent is superseded by the current production-host route registration and endpoint inventory. Current verification details and the remaining production-HTTP/SQL coverage boundary are recorded in [`paylink-hard-case-infrastructure-results.md`](reports/paylink-hard-case-infrastructure-results.md).

### Post-merge financial integration & documentation synchronization (14-12-2026)

- Synchronized `docs/person1-api.md` and `docs/person1-openapi.proposed.yaml` to reflect the 20 implemented Person 1 operations (including `mobileNumber` on `POST /api/accounts/customers` and `PUT /api/accounts/customers/{customerId}/mobile-number`) and documented the `GetCustomer` read-contract gap without changing production code.
- Added `tests/PayLink.Person1.Api.Tests/ProductionFinancialLifecycleSqlServerIntegrationTests.cs` covering 8 new SQL Server integration test methods (9 test cases with the 2-row TopUpNet callback theory): successful/failed retry settlement, concurrent duplicate TopUpNet callbacks, percentage/tiered/promotional fee strategies, persisted configurable payment limits and verification upgrade, approved post-completion refund concurrency, direct biller refusal, and customer mobile number persistence/authorization.
- Assistant-run Release build (`dotnet build PayLink.sln -c Release --no-restore`): succeeded with 0 warnings and 0 errors.
- Assistant-run tests without `PAYLINK_TEST_SQLSERVER` or `PAYLINK_PROVIDER_INTEGRATION_TESTS`: `PayLink.Tests` 469 passed, 0 failed, 26 skipped (495 total); `PayLink.Person1.Api.Tests` 46 passed, 0 failed, 16 skipped (62 total). All 16 SQL Server cases in `PayLink.Person1.Api.Tests` (7 `Person1SqlServerIntegrationTests`, 1 `ProductionPaymentPipelineSqlServerIntegrationTests`, and 8 new methods / 9 cases in `ProductionFinancialLifecycleSqlServerIntegrationTests`) require owner execution with `PAYLINK_TEST_SQLSERVER` set and are not claimed as SQL-verified here.

## Remaining team dependencies

- Biller Catalog must provide real persisted active service IDs (Electricity, Water, Mobile Top-Up, Internet) and an authorized provisioning workflow before `InitialFeeRuleProvisioner` can run (planned for a later batch; no IDs are fabricated).
- The payment HTTP endpoints (payment creation, bill inquiry, payment status, search, and daily totals), email/mobile login, `/api/auth/me`, and customer `mobileNumber` API responses are implemented in the current production host. The principal remaining gap is a SQL-backed production-host HTTP payment integration suite; the existing production-host tests use EF InMemory, while SQL Server tests exercise the underlying services/pipeline. See [`paylink-hard-case-infrastructure-results.md`](reports/paylink-hard-case-infrastructure-results.md).
- The previously tracked Batch 2 integration defects in `PaymentExecutionPipeline.RepairCompletedOutcomeAsync` (actor scope disposal before commission retry) and `TopUpNetCallbackHandoff` (commission inside the capture transaction) are corrected in current source; commission recovery is isolated and retried asynchronously.
- The CI workflow now runs SQL Server integration tests in both `PayLink.Tests` and `PayLink.Person1.Api.Tests`, as well as the provider and live RabbitMQ suites, and rejects absent/skipped required results. This current workflow edit has not yet been executed by GitHub Actions.
