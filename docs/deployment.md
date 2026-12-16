# Local Docker Compose deployment

PayLink has one automated deployment target: the team's Windows deployment
laptop, using Docker Compose through a GitHub Actions self-hosted runner.
There is no remote VM or SSH deployment workflow. The laptop must remain
powered on, connected, and available for deployment jobs.

## Architecture and execution flow

1. `.github/workflows/ci.yml` runs for pushes and pull requests on GitHub-hosted
   Ubuntu runners. It restores, formats, builds and tests the solution, runs
   the required SQL Server, RabbitMQ and Docker-provider integration tests,
   enforces merged domain line coverage, and builds the Compose images.
2. `.github/workflows/deploy.yml` listens for completion of `CI` on `main`.
   It deploys only a successful push run from this repository, checks that
   the tested commit is still the latest `main`, and checks out that exact
   commit. Pull-request runs and non-main pushes are not deployed.
3. The Windows self-hosted runner runs
   `.github/scripts/deploy-local-compose.ps1`. The script builds and starts
   the complete `docker-compose.yml` stack: SQL Server, RabbitMQ, PayLink API,
   and ElectroCo, AquaCo and TopUpNet mocks. The notification, reconciliation
   and payment retry workers are hosted by the API process; they are not
   separate Compose services.
4. The script confirms all six containers are running, SQL Server and
   RabbitMQ report healthy, and `GET http://127.0.0.1:8080/health` succeeds.
   The health endpoint checks API/database connectivity; the script checks
   RabbitMQ independently. It retries for up to five minutes and fails the
   workflow if health does not recover.

The Compose stack publishes ports only on loopback. `sqlserver_data` and
`rabbitmq_data` are named persistent volumes. Deployment uses
`docker compose up`; it does not run `down`, pass `--volumes`, or prune volumes. Keep the
Compose project directory consistent: Compose derives the project and volume
names from it unless explicitly overridden. Do not change that name casually,
as a different name creates new volumes and can make existing data appear
missing.

## Self-hosted runner setup

### Prerequisites

- A dedicated Windows 10/11 laptop with Docker Desktop and Docker Compose v2.
- PowerShell 7 (`pwsh`), Git, and outbound HTTPS access to GitHub and the
  container registries used by the Compose images.
- Sufficient free disk space for SQL Server/RabbitMQ data and image builds.
- A GitHub self-hosted runner installed in this repository and configured with
  the additional label `paylink-deploy`. The workflow also requires the
  standard `self-hosted`, `windows`, and `x64` labels.
- The runner account must be able to access the running Docker engine and the
  external deployment environment file. If Docker Desktop runs in a user
  session, install/run the runner under that same dedicated team account and
  verify the engine is available to it.

In the repository's **Settings → Actions → Runners**, choose **New
self-hosted runner**, select Windows x64, and follow GitHub's current
registration instructions. Register it with the `paylink-deploy` label and,
where appropriate, install it as a service for the dedicated deployment
account. Do not copy the temporary registration token into the repository or
this document. Restrict who can push to `main` and maintain the repository's
existing branch protections. Do not route pull-request workflows to this
runner.

The laptop must stay awake with Docker Desktop running. If the runner is
offline, GitHub will leave the deployment job queued until a matching runner
is available; it will not deploy elsewhere.

## Local configuration and secrets

The deployment uses a private environment file stored outside the checked-out
repository. Configure `PAYLINK_DEPLOY_ENV_FILE` in the Windows environment of
the runner service account, for example:

```text
PAYLINK_DEPLOY_ENV_FILE=C:\PayLink\config\paylink.env
```

Set it before starting/restarting the runner service. The file must contain
the Compose-required values:

```dotenv
MSSQL_SA_PASSWORD=<unique strong local SQL password>
RABBITMQ_USER=paylink
RABBITMQ_PASSWORD=<unique strong local RabbitMQ password>
ASPNETCORE_ENVIRONMENT=Development
TOPUPNET_CALLBACK_SECRET=<unique random callback secret>
JWT_SIGNING_KEY=<unique random signing key of at least 32 characters>
ELECTROCO_SIGNING_SECRET=<unique random provider signing secret>
```

Use unique random values, protect the file with Windows ACLs so only the
deployment account and administrators can read it, and do not commit it. The
repository's `.env.example` contains placeholders and a development-only
ElectroCo value; replace all sample values before deployment. `Development`
keeps Development-only OpenAPI/simulated-card behavior available for the
team's local demonstration. This Compose topology uses mock billers and is
not a production payment environment.

Optionally set `PAYLINK_DEPLOY_STATE_DIR` to an absolute, persistent writable
directory outside the checked-out repository for `deployment-state.json`. If
omitted, the script stores state in `.paylink-deploy` under the runner service
account's profile. The state file contains image tags, the previous healthy
Compose-file snapshot path, and deployment time, not credentials.

No GitHub deployment secrets are required: the runner reads the local
environment file and does not transmit its contents to Actions. CI-only test
values and the optional `ELECTROCO_SIGNING_SECRET` CI secret in `ci.yml` remain
separate from deployment configuration.

## Image versioning, health checks and rollback

Compose tags the API and all three mock images with `PAYLINK_IMAGE_TAG`. The
deployment script sets that value to the full CI-tested commit SHA, so the
previous stack images remain available locally. After a successful health
check, `deployment-state.json` records the current and previous image tags
and the script retains that deployment's Compose-file snapshot. The next
deployment verifies that all previous application images and the prior
Compose definition still exist before replacing the running stack.

If building, starting, or health verification fails, the script selects the
previous Compose-file snapshot, sets the previous image tag, and restarts the
previous application and mock images with
`docker compose up --detach --no-build`, then repeats the full health check.
The failed deployment still reports failure to GitHub even if rollback
succeeds. If rollback health checks fail, the workflow reports both failures
for manual recovery. On the first deployment there is no previous version to restore; the stack
is left available for diagnosis, and the named database volumes are
preserved. Before enabling automatic deployments, use the manual command
below on the currently verified baseline commit so the first state record and
rollback target are established.

The API applies EF Core migrations at startup. Rollback restores application
and mock images only; it does not reverse database migrations or restore
database data. A migration that is incompatible with the prior application
may prevent the old version from starting. Keep migrations backward
compatible and take/verify backups before schema changes. Recover schema or
data only through the team's reviewed database recovery procedure; never
blindly reverse a migration.

## Manual local deployment

From the repository root in PowerShell, point at the same external
configuration and use the checked-out commit. The script applies the same
image versioning, health checks, and rollback behavior as CI:

```powershell
$env:PAYLINK_DEPLOY_ENV_FILE = 'C:\PayLink\config\paylink.env'
$env:PAYLINK_DEPLOY_STATE_DIR = 'C:\PayLink\state'
$sha = (git rev-parse HEAD).Trim()
pwsh -NoProfile -File .\.github\scripts\deploy-local-compose.ps1 `
  -RepositoryRoot (Get-Location).Path `
  -DeploymentSha $sha
```

To confirm deployment, inspect the Compose services and call the actual API
health endpoint:

```powershell
docker compose --env-file $env:PAYLINK_DEPLOY_ENV_FILE ps
Invoke-RestMethod http://127.0.0.1:8080/health
```

The script additionally verifies SQL Server's and RabbitMQ's Docker health
states and checks that all three mock containers are running. Development
OpenAPI is available at `http://127.0.0.1:8080/openapi/v1.json`.

To stop the local stack while retaining data:

```powershell
docker compose --env-file $env:PAYLINK_DEPLOY_ENV_FILE stop
```

Do not use `docker compose down --volumes` or `docker volume prune` as a
deployment, rollback, or routine shutdown step.

## Verification boundary

The workflow, deployment script, and documentation describe the intended
pipeline. They have not been executed on the team's self-hosted laptop in this
change, so no successful local deployment or post-deployment health result is
claimed. The first deployment requires the runner, Docker Desktop, external
environment file, permissions, and persistent storage to be configured and
verified on that laptop.
