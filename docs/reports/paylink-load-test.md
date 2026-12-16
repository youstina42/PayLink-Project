# PayLink Payment Load Test

## Status

The reproducible HTTP harness is implemented at
`tools/PayLink.LoadTest/Program.cs`. It compiles in Release with **0 warnings
and 0 errors**. A 100 payments/second, 60-second run was **not executed**, so
there is no measured throughput, latency, error rate, SQL contention, or
deadlock result to report.

The isolated QA `PayLinkDB` had a System user but no customers, billers,
services, fee rules, or wallets. No legitimate funded customer pool was
available. The harness will not overwrite wallet balances, insert ledger
credits, call the non-production simulated-card endpoint, or treat rejected
requests as successful payments. This is the reason no performance number is
reported.

## Harness behavior and safety

- Sends to the actual `POST /api/payments` production route on a loopback HTTP
  API host; it refuses non-loopback hosts.
- Requires `--confirm-isolated` as an explicit assertion that the API points to
  an isolated, non-production database.
- Uses pre-provisioned Customer JWTs and biller-input values from a local CSV.
  Tokens are held in memory and are never included in console output or result
  files.
- Requires enough unique accounts to respect the configured maximum requests
  per customer. Defaults to one request per customer; configure a higher value
  only after checking the active fraud and payment-limit rules.
- Sends each payment once with a unique idempotency key. It never blindly
  resubmits; asynchronous payments are observed only through `GET
  /api/payments/{paymentId}`.
- Counts only terminal `Completed` results as successful payments. Failed,
  rejected, unresolved, and HTTP/transport-error outcomes are reported
  separately.
- Checks each terminal payment's related ledger for exactly one `CAPTURE` or
  `RELEASE` of the persisted total, and checks each account's wallet API for
  negative available or held balances.
- Reports scheduled/request latency percentiles and end-to-end terminal
  latency percentiles. It does not instrument SQL Server counters or deadlock
  events; collect those independently during a run.

## Preparation requirements

Use the isolated Compose API and database, actual mock billers, and an isolated
database created specifically for this benchmark. Prepare a CSV with the exact
headers below. Accounts must be newly registered test customers, funded through
an approved, audited top-up workflow, and otherwise have no test payments or
holds. Each `billerInputValue` must be valid and unique for the configured
service. Do not copy production tokens or customer data.

```csv
customerId,accessToken,billerInputValue
00000000-0000-0000-0000-000000000001,<test-customer-jwt>,<unique-provider-input>
```

For 100 RPS over 60 seconds with at most five requests per customer, provide at
least 1,200 unique funded customers. The `--max-requests-per-customer` option
does not override fraud rules; it controls only harness distribution. Ensure
the amount, service, provider input, daily limit, velocity rules, and each
wallet's available balance permit the actual payments.

## Reproduction command

From the repository root in PowerShell, after starting the isolated API and
mock biller stack and preparing the CSV:

```powershell
dotnet run --project tools\PayLink.LoadTest\PayLink.LoadTest.csproj -c Release -- `
  --base-url http://127.0.0.1:8080 `
  --accounts-file C:\PayLinkQA\funded-customers.csv `
  --service-id <active-service-guid> `
  --input-name meterNumber `
  --amount 25 `
  --rps 100 `
  --duration-seconds 60 `
  --max-requests-per-customer 5 `
  --max-concurrency 500 `
  --completion-timeout-seconds 120 `
  --confirm-isolated `
  --output C:\PayLinkQA\load-results.json
```

Replace the service/input/amount and account file with values for the active
test biller service. The sample amount is a command placeholder, not a
recommendation or measured value. The harness returns a non-zero exit code if it misses the target of 100 completed
payments in each one-second bucket, if any request is rejected/errors, if
payments remain unresolved, if payment ledger checks fail, or if wallet checks
report errors/negative balances.

## Result to record after execution

No result rows are populated because the benchmark was not run:

| Measure | Result |
|---|---|
| Sustained request rate | Not measured |
| Completed payments | Not measured |
| Failed/rejected/error/unresolved requests | Not measured |
| Average / P50 / P95 / P99 POST latency | Not measured |
| Average / P50 / P95 / P99 terminal latency | Not measured |
| SQL contention/deadlocks | Not measured by HTTP harness |
| Ledger/wallet post-run correctness | Not measured |

The current confirmed blocker is test-data provisioning/funding, not a measured
application bottleneck. A bottleneck must not be inferred until the benchmark
is run with the conditions above.
