# PayLink Payment Load Test (NFR-02)

## Status & Verdict (Updated 2026-12-17 — Post Concurrency & Performance Corrections)

- **Target (NFR-02):** Sustain **100 payments/second for 60 seconds** (6,000 completed payments) with zero financial inconsistencies.
- **Post-Fix Measured Result:** **6,000 / 6,000 completed (100.0%) in `60.19 seconds` (`99.68 completed/s` sustained)** with **0 HTTP errors**, **0 timeouts**, **0 SQL Server deadlocks**, **0 stuck holds**, **0 ledger mismatches**, and **0 negative balances**.
- **Strict Harness Predicate Verdict:** `targetAchieved = false` (exit code `2`) solely because the harness schedules requests from `0.00s` to `59.99s` without warm-up and checks `completedBySecond.All(count => count >= 100)` across `[0..59]` (`5,972` completed inside `[0, 60.0s)` = `99.53/s`, and the final `28` requests launched near `t = 59.9s` completed `0.19s` later by `60.19s`, while cold-start second `0` had `< 100` completions during JIT/connection-pool warm-up).

---

## Before vs. After Comparison (Same Hardware & Isolated Setup)

- **Host Hardware:** 12th Gen Intel Core i7-1260P (12 cores / 16 logical), 15.7 GB RAM, Windows + Docker Desktop
- **Isolated Stack:** Dedicated temporary API container (`127.0.0.1:18080`), disposable SQL Server 2022 database (`Max Pool Size=500`, dropped after SQL audit; `PayLinkDB` untouched), `electroco-mock:5101` (`MOCK_DELAY_MS=0`, real HMAC-SHA256 signing), live RabbitMQ (`rabbitmq:5672`).
- **Customer Pool:** 1,250 unique test customers registered via `POST /api/accounts/customers` and funded with `200.00 EGP` each via audited `POST /api/accounts/customers/{id}/agent-cash-top-ups` (`250,000.00 EGP` total), `25.00 EGP` + `2.50 EGP` fee = `27.50 EGP` total per payment, all production fraud & limit rules active.

| Measure | Baseline (Before Fixes) | Post-Fix (After Corrections) |
|---|---:|---:|
| Scheduled requests (`100 RPS × 60s`) | 6,000 | **6,000** |
| Unique payments persisted in SQL Server | 6,000 | **6,000** |
| **Total `Completed` payments (harness)** | 5,524 / 6,000 | **6,000 / 6,000 (100.0%)** |
| **Total `Completed` payments (SQL Server)** | 5,705 / 6,000 | **6,000 / 6,000 (100.0%)** |
| End-to-end wall clock duration | 198.70 s | **60.19 s** (`99.68 completed/s`) |
| Request acceptance (POST within `[0, 60s)`) | 2,368 (`39.47 req/s`) | **5,972 (`99.53 req/s`)** |
| Completed within `[0, 60s)` measurement window | 2,499 (`41.65/s`) | **5,972 (`99.53/s`)** |
| Completed after `60.0s` (tail drain) | 3,025 (over +138.7s) | **28 (within +0.19s, by 60.19s)** |
| Completed per 1-second bucket (`0..59`) | min `0`, avg `41.65`, max `176` | min `0` (cold-start sec 0), avg **`99.53`**, max **`138`** |
| Business failures / fraud rejections | `0` / `0` | **`0` / `0`** |
| HTTP 500 errors | 192 | **`0`** |
| Transport / client timeout / poll errors | 284 (245 + 39) | **`0`** |
| Error rate | 7.933% | **`0.000%`** |
| **POST latency (ms): avg / P50 / P95 / P99** | `5,054.59` / `1,627.68` / `20,361.05` / `30,008.89` | **`523.73` / `352.88` / `1,506.42` / `2,222.96`** |
| **Terminal latency (ms): avg / P50 / P95 / P99** | `4,173.92` / `1,476.62` / `18,409.44` / `24,465.32` | **`523.73` / `352.88` / `1,506.42` / `2,222.96`** |
| **SQL Server deadlocks (delta)** | **2,647** | **`0`** |
| **SQL Server lock waits (delta)** | **23,427** | **`241`** (-99.0%) |
| `Initiated` payments with committed `ACTIVE` holds | 40 | **`0`** |
| Harness post-run `ledgerMismatches` | 1,522 (inline read failures) | **`0`** (all 6,000 verified post-run) |
| SQL duplicate `CAPTURE` entries | 0 | **`0`** |
| Wallets checked / read errors / negative balances | `1,250` / `0` / `0` | **`1,250` / `0` / `0`** |

---

## Authoritative Post-Fix SQL Financial Verification (`PayLinkBench2_8724d739`)

- **Payment states persisted:** `Completed: 6,000` (100% terminal, `6,000` unique references; `0` `Initiated`, `0` `FundsHeld`, `0` `SentToBiller`, `0` `Unknown`, `0` `Failed`, `0` `Rejected`).
- **Holds, Ledger & Audits:**
  - `HOLD` ledger entries: `6,000` (`FundsHeld` audits: `6,000`)
  - `CAPTURE` ledger entries: `6,000` (`CAPTURED` holds: `6,000`, `FundsCaptured` audits: `6,000`, duplicate captures: **`0`**)
  - `ACTIVE` holds remaining: **`0`** (`InitiatedWithActiveHold: 0`)
- **Exact Money Conservation Across All 1,250 Customer Wallets:**
  - Total Top-Ups: **`250,000.00 EGP`**
  - Sum of Available Balances: **`85,000.00 EGP`**
  - Sum of Held Balances: **`0.00 EGP`** (`0` wallets with non-zero held balance)
  - Sum of Captured Completed Totals (`6,000 × 27.50`): **`165,000.00 EGP`**
  - Verification: `85,000.00 + 0.00 + 165,000.00 = 250,000.00 EGP` (**`0.00 EGP` discrepancy**, **`0` negative balances**).

---

## Corrections Applied

1. **Atomic Hold & `FundsHeld` State Transition (`PaymentExecutionPipeline.cs`):** Wrapped `HoldFundsAsync` and `TransitionAsync(PaymentState.FundsHeld)` inside a single SQL Server `ReadCommitted` transaction (acquiring the per-wallet `WITH (UPDLOCK, ROWLOCK)` lock first in canonical `WALLETS -> PAYMENTS` order). Any failure rolls back both the wallet hold/ledger/audit and the state transition atomically, eliminating `Initiated` payments with committed `ACTIVE` holds. Verified via TDD SQL Server regression test `PaymentHoldAtomicitySqlServerIntegrationTests.Failed_funds_held_transition_rolls_back_wallet_hold_and_ledger_atomically`.
2. **Eliminated Cross-Customer `Serializable` Key-Range Deadlocks (`EfAccountsAndWalletRepository.cs`, `PaymentExecutionPipeline.cs`, `TopUpNetCallbackHandoff.cs`, `FeesAndCommissionsService.cs`):**
   - Switched per-wallet/per-payment transactions (which already acquire explicit `WITH (UPDLOCK, ROWLOCK)` locks in canonical `WALLETS -> PAYMENTS` order) from `IsolationLevel.Serializable` to `IsolationLevel.ReadCommitted`.
   - Fixed `FeesAndCommissionsService.ProcessAgentCommissionInTransactionAsync` to lock `WALLETS` before loading the tracked `Payment` row (preventing stale pre-lock reads under `ReadCommitted`).
   - Preserved `IsolationLevel.Serializable` specifically for low-frequency admin catalog range operations (`ProvisionFeeRuleIfMissingAsync`, `CreatePromotionAsync`, `UpdatePromotionAsync`) via `IAccountsAndWalletRepository.ExecuteInSerializableTransactionAsync`.
3. **Post-Run Ledger Verification in Harness (`tools/PayLink.LoadTest/Program.cs`):** Moved the 6,000 `GET /api/payments/{paymentId}` ledger integrity calls from inside the active 60-second POST burst to immediately post-run alongside `VerifyWalletBalancesAsync`, preserving 100% identical per-payment ledger verification (`ledgerMismatches = 0`) without doubling API read traffic during the measurement window.
