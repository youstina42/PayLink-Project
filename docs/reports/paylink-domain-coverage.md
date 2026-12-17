# PayLink Domain Line Coverage

## Current measured result (Re-verified 2026-12-17)

Coverage was collected sequentially from both existing test projects, limited to
`PayLink.Api.Modules.*.Domain.*`, then merged as the deduplicated union of
covered/coverable source lines across both Cobertura XML reports; project
percentages are not added or averaged.

| Combined domain scope | Result |
|---|---:|
| Line coverage | **85.96% (251/292)** |
| Branch coverage | **81.20% (108/133)** |
| Method coverage | **87.0% (74/85)** |
| Fully covered methods | 76.4% (65/85) |
| Classes / source files | 29 / 15 |

| Test project report | Line coverage | Branch coverage |
|---|---:|---:|
| `PayLink.Tests` | 85.61% (250/292) | 81.20% (108/133) |
| `PayLink.Person1.Api.Tests` | 39.38% (115/292) | 29.32% (39/133) |

The project reports overlap in instrumented source lines. ReportGenerator
deduplicates that shared domain surface in the combined figure; the combined
result is not the sum of those numerators.

## Module-level results

| Domain module | Covered lines | Line coverage |
|---|---:|---:|
| AccountsAndWallet | 21/26 | 80.77% |
| FeesAndCommissions | 89/101 | 88.12% |
| Payments | 141/165 | 85.45% |

All three modules and the combined scope exceed 70% line coverage. This is
measured test evidence, not a claim that every behavior or external failure
mode is covered.

## Lowest-coverage domain types

| Type | Line coverage | Interpretation |
|---|---:|---|
| `WalletConcurrencyException` | 0% | Exception wrapper itself is unexecuted; independent-context SQL Server tests exercise the wallet concurrency protection and nonnegative balance invariant. |
| `PercentageFeeStrategy` | 69.2% | Slightly below the module target; current tests cover minimum fee and midpoint rounding. |
| `FixedFeeStrategy` | 72.7% | Above target. |

High-risk payment-state behavior and request fingerprints have higher measured
coverage (`PaymentStateBehavior` 94.7%, `PaymentRequestFingerprint` 92.8%).
No financial invariant was weakened to raise these results. The uncovered
exception wrapper does not warrant a test that merely repeats its constructor;
`PromotionalFeeStrategy` now has direct tests for its applicability guard,
zero-fee result, invalid amount, and configuration rejection.

## CI enforcement

`.github/workflows/ci.yml` collects Cobertura reports from both projects using
the same domain assembly filter, merges them with ReportGenerator, then reads
the merged line totals and fails the job below 70%. SQL Server integration
tests run in a separate CI step; the coverage collection itself does not
reconfigure the financial test environment.

The CI job definition was inspected and the equivalent two-project collection
and merge was executed sequentially locally. The two test projects share the
same API assembly output, so collection must not run concurrently. A
GitHub-hosted CI run of this workflow change was not available during this task.

## Reproduction

From the repository root in PowerShell, with .NET 9 SDK and restored
dependencies. This reproduces the reported coverage collection; opt-in
SQL/provider tests are run separately and are skipped here when their
environment variables are absent:

```powershell
dotnet test tests\PayLink.Tests\PayLink.Tests.csproj -c Release `
  /p:CollectCoverage=true `
  /p:CoverletOutput=.\TestResults\domain-coverage\paylink-tests\ `
  /p:CoverletOutputFormat=cobertura `
  '/p:Include=[PayLink.Api]PayLink.Api.Modules.*.Domain.*'

dotnet test tests\PayLink.Person1.Api.Tests\PayLink.Person1.Api.Tests.csproj -c Release `
  /p:CollectCoverage=true `
  /p:CoverletOutput=.\TestResults\domain-coverage\person1-tests\ `
  /p:CoverletOutputFormat=cobertura `
  '/p:Include=[PayLink.Api]PayLink.Api.Modules.*.Domain.*'

reportgenerator `
  '-reports:tests\PayLink.Tests\TestResults\domain-coverage\paylink-tests\coverage.cobertura.xml;tests\PayLink.Person1.Api.Tests\TestResults\domain-coverage\person1-tests\coverage.cobertura.xml' `
  '-targetdir:coverage-report' `
  '-reporttypes:Html;Cobertura;TextSummary'
```

Use an isolated test database and secret values from a secure local environment;
do not paste production credentials into a terminal transcript or commit them.
The latest verification run (2026-12-17) collected Cobertura domain coverage
sequentially from both projects (`PayLink.Tests` 250/292 lines = 85.61%;
`PayLink.Person1.Api.Tests` 115/292 lines = 39.38%), yielding a deduplicated
merged union of **251/292 lines (85.96%)** and **108/133 branches (81.20%)**
(exceeding the 70% domain coverage requirement). Separately, the full
infrastructure-enabled test run (SQL Server + Docker mocks + live RabbitMQ)
passed all **680 tests (617 + 63) with 0 failures and 0 skips**.
