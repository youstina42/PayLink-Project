# Continuous integration

## Workflow

`.github/workflows/ci.yml` runs for pushes and pull requests. It uses a
GitHub-hosted Ubuntu runner, read-only repository permissions, .NET 9, and the
repository's Docker Compose topology. The workflow:

1. Restores `PayLink.sln`, verifies formatting, and builds the complete
   solution in Release.
2. Writes a temporary runner-only Compose environment file, starts SQL Server,
   RabbitMQ, the API, and all three biller mocks, then waits for API and mock
   health. The API health check also requires SQL connectivity.
3. Runs both test projects and separately runs Docker provider, live RabbitMQ,
   and SQL Server integration filters.
4. Reads each required integration suite's TRX result. The job fails if a TRX
   file is absent, contains no tests, or has skipped/not-executed or failed
   cases. This prevents an opt-in test's xUnit skip from looking like a green
   integration run.
5. Collects domain-only Cobertura from both test projects, merges overlapping
   source lines with ReportGenerator, and fails if the merged line coverage
   is below 70% or the report is missing.
6. Builds and uploads the coverage report and stops the temporary Compose
   containers. Cleanup does not pass `--volumes`.

The output uses the actual Docker-backed providers and broker tests. Unit and
non-infrastructure tests run in the full-solution step; required integration
filters run separately with their opt-in environment variables set.

## Test infrastructure and configuration

The workflow creates a fresh `RUNNER_TEMP/paylink-compose.env` containing
short-lived CI-only test values and does not print it. Those values are not
production credentials. `ELECTROCO_SIGNING_SECRET` may be supplied as the
GitHub Actions secret of the same name; CI has a clearly named test-only
fallback for pull requests where repository secrets are unavailable. The
live RabbitMQ test receives the Compose test user/password via environment
variables.

SQL tests use `PAYLINK_TEST_SQLSERVER` against the disposable runner SQL
Server. Test fixtures create uniquely named databases from `master`, apply
repository migrations, and clean up those test databases only. They must not
be redirected to a developer or production database.

Provider tests require the running `electroco-mock`, `aquaco-mock`, and
`topupnet-mock` services and their host URLs. The live RabbitMQ test requires
`PAYLINK_RABBITMQ_INTEGRATION_TESTS=true`, `RABBITMQ_HOST`, `RABBITMQ_PORT`,
`RABBITMQ_USER`, and `RABBITMQ_PASSWORD`. SQL tests require
`PAYLINK_TEST_SQLSERVER`. The CI job sets these values explicitly and stores
test result files under the runner temporary directory.

The remote deployment workflow separately reads `DEPLOY_HOST`, `DEPLOY_USER`,
`DEPLOY_SSH_KEY`, `DEPLOY_PATH`, and verified `DEPLOY_KNOWN_HOSTS` from GitHub
repository secrets. It is not executed for pull-request CI.

## Current verification boundary

The workflow edits are present in the repository, but no GitHub Actions run
was started or claimed during the documentation audit. Historical Release
build/test results are identified as historical in the accompanying final
report; no local test or build was run for the current documentation changes.
Local success would not prove that GitHub-hosted Docker execution, repository
secrets, or the `workflow_run` deployment handoff are configured correctly.
