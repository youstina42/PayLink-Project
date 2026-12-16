# PayLink Final Project Report

**Editable source:** this Markdown file  
**Report scope:** verified repository implementation and explicitly labelled
historical test records, as of 2026-12-16.

> **Evidence rule:** this report distinguishes source inspection, historical
> automated evidence, and work actually executed during this documentation
> audit. It does not claim an unrun benchmark, GitHub workflow, remote
> deployment, or current test result.

## 1. Project and architecture overview

PayLink is a bill-payment and digital-wallet backend. The system supports
customer and agent payment flows, biller inquiries and payments, wallet
ledgering, fees and commissions, callback processing, notifications, fraud
checks, reconciliation, and administration.

The selected architecture is a **Layered Modular Monolith**. `PayLink.Api`
contains feature modules with presentation, application, and domain
responsibilities. The API and workers share the application deployment and
database; RabbitMQ wakes notification workers, while SQL-backed notification
rows and leases remain durable. Notifications and reconciliation are modules,
not independent microservices. Biller-specific protocol translation is
isolated behind adapters.

## 2. Design pattern catalogue

| Pattern | PayLink use | Evidence |
|---|---|---|
| Modular monolith / layered architecture | Modules such as AccountsAndWallet, BillerCatalog, Payments, FeesAndCommissions, Notifications, and Reconciliation preserve internal ownership while sharing one host. | `src/PayLink.Api/Program.cs`; `docs/adr/` |
| Adapter | ElectroCo REST/JSON, AquaCo XML, and TopUpNet asynchronous integration implement the biller boundary. | `src/PayLink.Api/Modules/BillerIntegration/`; mock integration tests |
| Strategy | Fixed, percentage, tiered, and promotional fee calculations. | FeesAndCommissions domain strategies and tests |
| Observer / durable notification work | Payment transitions create notification work; RabbitMQ is a wake-up transport over SQL-backed work rows. | Notification observers, queue, worker |
| Idempotency and uniqueness | Request fingerprints plus database uniqueness prevent duplicate payment execution. | Payment idempotency service and SQL integration tests |
| State machine | Explicit payment-state transitions and terminal-state enforcement. | Payments domain and `PaymentTests` |
| Repository/service boundaries | Application services coordinate modules and persistence instead of putting business rules into route handlers. | Feature application services |

## 3. Functional requirements

The 28-row requirement-by-requirement matrix, implementation routes, exact
test names, priorities as evidenced, and verification limits are in
[`fr-1-to-28-compliance-matrix.md`](./fr-1-to-28-compliance-matrix.md).
The original assignment PDF was not present in the repository. The tracked
requirements do not preserve priority for most FRs. The matrix preserves only
the observed priorities and marks the others as unstated; it does not infer a
Could priority.

The endpoint inventory records 65 Production HTTP operations and 66 in
Development/Testing, where the additional operation is the explicitly
simulated card top-up route. Runtime Development OpenAPI was retrieved during
this audit and returned 66 operations. The exact routes and authorization
requirements are recorded in `docs/api-endpoint-inventory.md`.

The EF `PayLinkDbContext` declares 31 `DbSet` properties. This is not being
used as proof of the exact count of migration-backed physical SQL tables; that
count was not independently verified here.

## 4. Automated tests and hard cases

Historical reports recorded an infrastructure-enabled run of 676 passing tests
(613 in `PayLink.Tests`, 63 in `PayLink.Person1.Api.Tests`) with zero failures
and zero skips. That result is historical and was not rerun for this report.
The hard-case evidence and gaps are documented in
[`paylink-hard-case-infrastructure-results.md`](./paylink-hard-case-infrastructure-results.md).

| Hard case | Evidence status |
|---|---|
| 1 — duplicate payment / idempotency | SQL idempotency tests historically cover concurrent same-key requests and one persisted payment/key; no combined production-host HTTP + one charge + provider dispatch assertion. |
| 2 — ElectroCo timeout | Pipeline tests cover Unknown, held funds, status-query-only retry; no real 12-second Docker call followed by elapsed 1/5/15-minute polling. |
| 3 — AquaCo refusal | Pipeline and mock adapter tests cover failure/release; full production-host + SQL + real notification sender path not jointly verified. |
| 4 — simultaneous wallet payments | SQL Server integration uses separate DbContexts and verifies one winner/nonnegative balance; historical result, service-level rather than HTTP-host. |
| 5 — SMS outage | Controlled sender/time tests cover payment independence and retry behavior; external SMS/push senders are simulated and broker-restart scenario not combined. |
| 6 — TopUpNet callback | SQL concurrency, callback processor, and mock callback tests exist; all signature/replay/settlement properties were not exercised through one external production host scenario. |
| 7 — reconciliation discrepancy | Regression tests cover discrepancy, no recharge, and authorized resolution; combined hosted SQL scenario not executed. |
| 8 — new biller isolation | Three adapter/mock integrations exist; a fourth-provider change-set proving only integration/config changes was not run. |

### Broker and provider integrations

Historical results record real Docker tests for ElectroCo HTTP, AquaCo XML,
TopUpNet callback delivery, and one live RabbitMQ publish/consume test. Other
RabbitMQ connection recovery, confirms, poison-message, and bounded-retry
tests include controlled test doubles. The full failure matrix, all providers
under malformed/time-out/outage conditions, and restart-safe broker outage
were not run as one integrated scenario.

## 5. Domain coverage

The latest recorded merged domain coverage is **85.9% line (251/292)**,
**81.2% branch (108/133)**, and **87.0% method (74/85)** across both test
projects. It exceeds the assignment's 70% line threshold, but it is historical,
not a recalculation performed in this audit. CI source now checks merged
coverage against 70%; the workflow has not been run on GitHub since the edit.
Reproduction and scope are in `docs/reports/paylink-domain-coverage.md`.

## 6. Performance

The load harness exists at `tools/PayLink.LoadTest/Program.cs` and is
documented in `docs/reports/paylink-load-test.md`. The requirement of 100
payments per second sustained for one minute has **not been measured**. The
recorded blocker is lack of a prepared isolated, sufficiently funded test
customer pool. Throughput, successful count, latency percentiles, SQL
contention, deadlocks, and post-run financial measurements remain unreported.
No bottleneck is inferred.

## 7. Auditability and financial accounting

Wallet balances are computed from ledger entries; holds, releases, captures,
refunds, and commission entries use persisted financial records. Historical
SQL tests cover nonnegative concurrent holds, balance derivation, concurrent
refund approval, and duplicate commission prevention. Focused audit tests
assert actor, time, reason, and details.

No measured end-to-end percentage proving every production money movement has
an audit record was produced. There is no separate platform revenue ledger.
Daily earned-fee reporting uses completed payment fee snapshots and excludes a
fully refunded payment when a persisted refund ledger entry exists. Commission
totals use persisted commission ledger records. A platform-owned revenue
account or balancing policy is not established by the repository, so no
additional ledger was fabricated. This is not a full double-entry treasury or
settlement general ledger.

## 8. CI and deployment

The existing GitHub Actions CI workflow was edited to restore, check formatting,
build, run both test projects, require configured SQL Server/provider/RabbitMQ
integration results, enforce coverage inputs/results and threshold, build
images, and clean Compose containers without deleting volumes. The workflow
change was not validated by a GitHub Actions run. Its mandatory integration
infrastructure and environment variables are documented in `docs/ci.md`.

The deployment workflow is configured to run after successful CI for a push
to `main`, using a Windows self-hosted runner on the team's laptop. Its script
builds and starts the complete Compose stack and checks SQL Server, RabbitMQ,
mock-container, and API health. It tags application and mock images by commit
and attempts rollback to the previous image set after a failed health check.
This pipeline has not been run on the team's laptop, so no deployment success
is claimed. Database migrations are not automatically reversed. Configuration
and recovery limits are documented in `docs/deployment.md`.

## 9. ElectroCo v2 change request

ElectroCo's adapter is isolated within Biller Integration and has tests for
request/response translation and signed requests; a Docker integration test
covers real mock HTTP inquiry/payment. The checked-in test evidence supports
the adapter boundary and decimal EGP model. No fresh isolated change-set test
was run in this audit, so the strict claim that every future v2 change touches
only adapter/configuration files remains a modifiability target rather than a
measured guarantee.

## 10. Deployment comparison

The one-page local, Cloud VM, and managed container service comparison—with
current official pricing source links, assumptions, and an explanation of the
team's selected local Compose deployment—is in
[`deployment-comparison.md`](./deployment-comparison.md). Exact cloud price
figures are omitted because region, size, database tier, availability, traffic,
and agreement inputs are unspecified.

## 11. TDD and AI lessons

Previously inspected Git history contains test/implementation/refactor
sequences for:

| Feature | Test-first / implementation / refactor commits |
|---|---|
| Accounts and Wallet | `78acab5` → `907e438` → `7a93c2c` |
| Fees and Commissions | `3cb6190` → `f6fb7f7` → `67edfbe` |
| Payment idempotency | `bd83506` → `adb3f2c` → `3e1df9a` |
| Payment state behavior | `86f9041` → `5a9a5bf` → `033c455` |

The sequence supports test-before-implementation history, but no captured
failing-test output artifact was verified for each RED commit. Do not equate
commit ordering alone with complete executable RED/GREEN/REFACTOR proof.

`docs/prompt-log.md` contains authentic historical prompts and several
rejected/corrected suggestions. No new prompt-log entry remains in the working
tree. This report does not fabricate five new conversations or five rejected
suggestions: the available evidence does not provide five new, independently
attributable prompt/answer/verdict records. Model identity is recorded as
unavailable when not surfaced.

## 12. Limitations and conclusion

PayLink has a substantial modular backend, documented routes, three configured
mock billers, SQL-backed ledger and concurrency safeguards, durable
notification work, and historical domain/infrastructure test evidence.
Assignment completion cannot be claimed without qualification: benchmark
results are absent; several hard cases lack a combined production-host
infrastructure test; external SMS/push and production settlement transport are
not implemented; NetCo batch is optional and absent; no remote deployment or
current GitHub CI run was verified; and original priorities/source PDF are
missing for much of the FR set.

### Documentation work performed for this deliverable

This report, the compliance matrix, and deployment comparison are deliverables.
`README.md` was rewritten for onboarding;
`docs/ci.md` was added; `docs/deployment.md` and `docs/payment-api-reference.md`
were synchronized with the current source, including the actual
`Payments:BillerTimeoutSeconds` option and the distinct POST/GET response DTOs.
The CI workflow and several module-documentation corrections are listed in the
final handoff summary. A demo script was removed by the user after generation
and is not recreated in this workspace.
