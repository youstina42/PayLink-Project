# PayLink Hard-Case and Infrastructure Verification

## Test environment and result

The completed integration run used a uniquely named Docker Compose project with
an isolated SQL Server database and volume, RabbitMQ, the API, and the ElectroCo,
AquaCo, and TopUpNet Docker mocks. Existing application databases and volumes
were not deleted or reused. The test database helpers create uniquely named
`PayLinkTest_*` databases and remove only those databases after each test.

| Test group | Result |
|---|---:|
| `PayLink.Tests` full suite with SQL Server and provider/Rabbit opt-ins | 613 passed, 0 failed, 0 skipped |
| `PayLink.Person1.Api.Tests` full suite with SQL Server | 63 passed, 0 failed, 0 skipped |
| Combined | 676 passed, 0 failed, 0 skipped |
| Docker provider adapter tests | 10 passed |
| Live RabbitMQ publish/consume test | 1 passed |

The production host was also exercised through the real `Program` route graph
with `TestServer`. That host test substitutes an EF InMemory database and a
no-op notification queue. Therefore it is production endpoint-registration
evidence, not a production-Kestrel + SQL Server + live-provider payment test.

## Hard-case evidence map

| Hard case | Evidence actually run | Gaps / evidence boundary |
|---|---|---|
| 1. Duplicate payment requests | `PaymentIdempotencyTests.Same_key_and_same_payload_creates_only_one_payment_row`, `Same_key_with_different_details_is_rejected`, `Replay_returns_the_original_payment_result`, and `Concurrent_requests_with_the_same_key_create_one_payment_and_one_execution`; SQL Server: `PaymentIdempotencySqlServerIntegrationTests.Concurrent_requests_with_the_same_key_persist_one_payment_and_one_key`. | Concurrency and unique-key guarantees were verified on SQL Server, but duplicate/conflict requests were not driven through actual production-host HTTP in the SQL test. No production-host HTTP test asserted exactly one provider dispatch and one wallet charge for duplicate requests. |
| 2. ElectroCo 12-second timeout | `PaymentExecutionPipelineTests.Biller_timeout_transitions_to_unknown_and_keeps_funds_held`, `Unknown_payment_retries_query_status_only_and_preserve_hold_for_inconclusive_results`, and `SentToBiller_payment_is_never_dispatched_again`. | These are service/pipeline tests, not a real 12-second Docker timeout against the production host. Exact 10-second configuration and 1/5/15-minute status polling were not waited out against infrastructure. No blind resend/automatic refund behavior is tested in the pipeline cases. |
| 3. AquaCo refusal | `PaymentExecutionPipelineTests.Biller_refusal_fails_releases_and_refunds_the_payment` and `AquaCo_error_code_failure_is_released_and_records_the_failure_reason`; Docker provider tests exercise real AquaCo XML inquiries and amount validation. | End-to-end refusal through production HTTP, with real AquaCo mock, SMS and push providers, SQL ledger, and audit verification was not run. Notification senders in this repository simulate delivery. |
| 4. Simultaneous wallet payments | SQL Server: `HardCase4SqlServerIntegrationTests.Two_distinct_concurrent_payments_cannot_reserve_more_than_the_wallet_balance`; separate DbContext instances and synchronized attempts verify one hold, nonnegative available balance, and one winner. SQL ledger-derived balance test: `AccountsAndWalletSqlServerIntegrationTests.Wallet_balance_is_derived_from_persisted_ledger_entries`. | This is the real relational concurrency test, but it invokes the service pipeline, not the HTTP host. |
| 5. SMS outage | `Batch3NotificationsAndRabbitMqTests.HardCase5_sms_outage_does_not_block_payment_completion_or_push_and_retries_three_times_using_time_provider`; SQL worker-claim/recovery tests in `Batch3SqlServerIntegrationTests`. | Provider failure/retry behavior uses test senders and time control. A live SMS provider does not exist. RabbitMQ outage + API restart + durable SQL fallback was not run as one real-infrastructure scenario. |
| 6. Duplicate TopUpNet callback | `Batch2SqlServerIntegrationTests.Concurrent_duplicate_and_conflicting_topupnet_callbacks_settle_once_and_audit_conflict_on_sql_server`; `Batch3SqlServerIntegrationTests.Concurrent_reconciliation_retry_and_topupnet_callback_settle_same_unknown_payment_once_on_sql_server`; Docker test `TopUpNet_mock_unknown_payment_callback_is_recorded_and_acknowledged`. | SQL races and actual mock callback delivery were tested in different suites. Concurrent duplicate/replay/signature verification through the externally reachable production callback endpoint was not jointly exercised. |
| 7. Reconciliation discrepancy | `Batch3ReconciliationRegressionTests.HardCase7_failed_payment_listed_as_paid_in_settlement_flags_discrepancy_without_recharging_and_enforces_authorized_manual_resolution`; SQL Server race/import tests in `Batch3SqlServerIntegrationTests`; `Batch3FinalCorrectionsTests` covers duplicate imports and no blind refund. | Discrepancy lifecycle and SQL race protections are covered, but not as a single externally hosted production-HTTP + SQL Server scenario. |
| 8. New biller isolation | `PaymentBillerAdapterTests.Routes_to_live_adapter_with_stable_reference_and_preserves_cancellation`, adapter DI tests, and all three Docker provider tests verify the configured adapter boundary. | No automated “add a fourth biller by only adding integration/configuration files” change-set test was run. Existing registered adapter keys and catalog data still require configuration/catalog changes; no new provider was fabricated. |

## RabbitMQ and worker verification

| Requirement | Evidence |
|---|---|
| Live message publish/consume | One live RabbitMQ test passed. |
| Connection reuse, publisher confirms, disconnect recovery | `Batch3NotificationsAndRabbitMqTests.RabbitMq_queue_reuses_single_connection_and_confirmed_channel_and_recovers_after_broker_disconnect` uses a controlled broker/connection test double. |
| Poison messages, bounded retries, dead-lettering | `RabbitMq_consumer_dead_letters_malformed_poison_messages_and_bounds_transient_retries` uses test doubles; the live RabbitMQ case also exercises poison-message dead-lettering. |
| Duplicate notification delivery protection | Observer idempotency and SQL worker claim tests. |
| Expired worker-lease recovery | `Expired_processing_lease_is_recovered_after_worker_crash` and SQL Server notification worker claim tests. |
| Broker outage/recovery with durable DB fallback across restart | SQL is the durable source and recovery is implemented; no full live broker-outage/restart scenario was executed. |

Notification transport uses RabbitMQ for wake-up delivery and SQL-backed durable
notification rows/leases for recovery. The implementation is event-driven
within the layered modular monolith; it is not a separate notification service.
Reconciliation is a layered module using its service boundary and worker leases;
RabbitMQ is not used to process settlement decisions. Settlement-file
connectors in this repository are filesystem-based; production SFTP/HTTPS
connectors are not implemented. See
`docs/notifications-and-reconciliation.md` and ADR
`docs/adr/0001-notifications-and-reconciliation-event-processing.md`.

## Provider integration scope

- ElectroCo Docker tests exercised the real HTTP adapter for API v2 inquiry and
  payment.
- AquaCo Docker tests exercised real XML request/response traffic, outstanding
  amount enforcement, and invalid amount handling.
- TopUpNet Docker tests exercised asynchronous callback delivery to the API.
- Provider tests are isolated by adapter/base URL. The complete matrix of
  timeouts, malformed payloads, callback replay, and one-provider-outage while
  another completes was not run against all three Docker mocks.

## Financial accounting evidence

- Customer wallet balances are derived from ledger entries; SQL tests verify
  this and concurrent holds do not produce negative available balances.
- Capture and release flows write `CAPTURE`/`RELEASE` ledger entries and
  corresponding audit actions in the Accounts and Wallets module.
- Refunds use a persisted request, uniqueness/concurrency protections, and a
  `REFUND` ledger entry; SQL tests cover concurrent decisions.
- Agent commissions are persisted with their ledger entry reference and audit
  record, and SQL tests cover duplicate processing.
- Payment fee, amount, and total snapshots remain on each payment and are not
  recalculated for in-flight recovery.
- The daily report derives earned service fees from completed payment snapshots
  and excludes payments with a persisted `REFUND`; commissions are summed from
  persisted commission records joined to their actual `COMMISSION` ledger
  entries. This prevents duplicating a commission that has no corresponding
  ledger movement.

There is no platform-owned wallet or separate platform revenue ledger. Fee
income is represented by the immutable fee snapshot on a completed payment,
while the customer ledger records the total capture. This is sufficient for
the current fee-total report, but it is not a full double-entry settlement or
treasury ledger. No platform ledger was added because the repository contains
no verified platform-wallet ownership, settlement funding, or commission
funding policy; inventing an account or balancing transaction would risk
duplicating accounting. A future general-ledger/settlement requirement needs
an approved chart-of-accounts and migration/backfill policy.

## Current gaps

The full suites pass, but the specified hard-case *combination* of production
Kestrel HTTP + isolated SQL Server + live RabbitMQ/provider mocks is not
implemented for every case. Production-host payment create/inquiry tests are
not present in `ProductionHostIntegrationTests`; its SQL Server integration
tests currently target service/pipeline behavior. The exact gaps are listed in
the matrix above. No results are claimed for scenarios that were not run.
