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

## Local deployment

After a successful `CI` run caused by a push to `main`, `deploy.yml` checks
out the tested commit and deploys it to the team's Windows laptop through a
self-hosted runner labelled `paylink-deploy`. It also verifies that the commit
is still the latest `main` commit before deployment. Pull requests and
non-main pushes do not deploy.

The runner reads its Compose secrets from an external local file selected by
`PAYLINK_DEPLOY_ENV_FILE`; no deployment credentials are passed as GitHub
Actions secrets. The Compose stack and health checks are described in
[`deployment.md`](deployment.md). The workflow and script have not been run
on the team's laptop, so source configuration is not proof of a successful
deployment.

## Current verification boundary

The workflow and deployment-script edits are present in the repository, but
no GitHub Actions run or self-hosted laptop deployment was started or claimed.
Historical Release build/test results are identified as historical in the
accompanying final report; no solution build or test run was performed for
these deployment changes. Local source validation cannot prove that the
GitHub-hosted Docker job, runner labels, local secrets file, or
`workflow_run` handoff are configured correctly.
