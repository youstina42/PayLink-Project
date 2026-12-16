# PayLink Production HTTP Security Review

## Scope and evidence

This review covers production-host registration and the authentication, payment,
wallet, biller-callback, CORS, error-handling, and administrative authorization
paths exercised by the existing tests. The production-host HTTP tests build the
real `Program` endpoint graph using `TestServer`; SQL-backed tests use isolated
SQL Server databases. Provider callback and Docker mock tests are identified
separately where they do not exercise the complete production host.

## Findings

| # | Severity | File | Lines | Vulnerability | Confidence |
|---|----------|------|-------|---------------|------------|
| 1 | 🟡 MEDIUM | `src/PayLink.Api/Modules/BillerIntegration/DependencyInjection/BillerIntegrationServiceCollectionExtensions.cs` | 86-109 | Production accepted an externally configured TopUpNet callback HMAC secret with no minimum length, permitting weak secrets and easier callback forgery. **Fixed:** production startup rejects the known development secret and secrets shorter than 32 UTF-8 bytes. | 8/10 |

No additional confirmed vulnerability was established by the evidence reviewed.
This is not a claim that every route or deployment configuration has undergone
formal penetration testing.

## Fix and regression coverage

- Production configuration validation is implemented in
  `BillerIntegrationServiceCollectionExtensions.ValidateProductionCallbackSecret`.
- Regression cases in
  `tests/PayLink.Tests/BillerIntegration/Unit/BillerIntegrationRegistrationTests.cs`
  reject short secrets, accept a 32-byte value, and verify that the failing
  message does not disclose the configured secret.
- The affected production registration test fixture was lengthened to remain a
  valid configuration.
- Focused validation: **12 passed, 0 failed**.

The change is fail-closed at startup and does not change callback signatures,
payloads, or payment behavior.

## Remaining security risk

Length validation cannot prove cryptographic entropy. Deployment operators must
provide a unique, randomly generated secret with at least 32 bytes of entropy
through secret configuration; the value must not be stored in source control or
logged. The callback path's duplicate/replay behavior has dedicated regression
coverage, but full production-host callback replay and secret-rotation exercises
were not part of this run.

## Related verified safeguards

- `JwtAuthenticationTests` covers email/mobile normalization, duplicate
  identifiers, user-ID compatibility, invalid credentials, System-account
  denial, expired JWTs, invalid signatures, and `/api/auth/me`.
- `ProductionHostIntegrationTests` covers JWT-protected routes, CORS allowlisting,
  OpenAPI registration, and ProblemDetails without exception-detail leakage.
- Payment identity and customer ownership are resolved from persisted users and
  authenticated claims; request bodies do not authorize a different actor.
- SQL Server tests cover idempotency uniqueness and concurrent callback/refund
  operations.

These are test-backed behaviors, not a substitute for deployment configuration
review, secret rotation, TLS verification, or a full external security test.
