# Linux VM deployment

The deployment workflow sends the exact commit that passed CI to a Linux VM over SSH. It runs only after a successful `CI` workflow run caused by a push to `main`; pull-request CI runs are never deployed. A stale CI run is skipped if `main` has moved to a newer commit.

## VM prerequisites

Prepare a Linux VM with:

- Docker Engine and the Docker Compose v2 plugin.
- `bash`, `tar`, and `curl`.
- An SSH user that can run Docker Compose and write to the deployment directory.
- A persistent disk with enough space for SQL Server/RabbitMQ volumes and release builds.
- An HTTPS reverse proxy and DNS/certificate configuration if the API is to be reachable externally.

Configure the VM's SSH account for key-based login. Create the deployment directory (for example, `/opt/paylink`) and a private `.env` file there. The workflow sends committed source archives; the VM does not need a GitHub repository token or a local Git checkout.

The VM `.env` must contain strong, unique values for:

```dotenv
MSSQL_SA_PASSWORD=<unique strong SQL Server password>
RABBITMQ_USER=paylink
RABBITMQ_PASSWORD=<unique strong RabbitMQ password>
ASPNETCORE_ENVIRONMENT=Production
TOPUPNET_CALLBACK_SECRET=<unique random callback secret of at least 32 bytes>
JWT_SIGNING_KEY=<private random key of at least 32 bytes>
ELECTROCO_SIGNING_SECRET=<private random signing secret of at least 32 bytes>
```

Generate callback/JWT/signing secrets with a cryptographically secure random generator and keep them unique per environment. Set the file to owner-readable only (for example, `chmod 600 /opt/paylink/.env`). Do not put these runtime application secrets in GitHub Actions; deployment uses SSH and reads them from the VM. The workflow keeps the SQL Server and RabbitMQ named volumes across releases and does not remove volumes when rolling back.

Optional operational settings can be overridden via environment variables (using `__` nesting) or `appsettings.json` without redeploying code:

- `Notifications__MaxRetries` (default `3`), `Notifications__RetryDelayMinutes__0..2` (default `1, 2, 4`), `Notifications__ClaimLeaseSeconds` (default `120`), `Notifications__PollIntervalSeconds` (default `10`), `Notifications__RabbitMqConsumerMaxTransientRetries` (default `3`).
- `Reconciliation__Enabled` (default `true`), `Reconciliation__DailyRunHourUtc` (default `2`), `Reconciliation__PollIntervalSeconds` (default `60`), `Reconciliation__MaxJobRetries` (default `3`), `Reconciliation__ClaimLeaseMinutes` (default `5`), `Reconciliation__SettlementDirectory` (optional path for automated daily CSV pickup), `Reconciliation__MaxSettlementFileBytes` (default `5242880`), `Reconciliation__MaxSettlementRows` (default `100000`). Settlement file markers, file age, and closed periods do not establish completeness or authorize refunds; reconciliation requires a definitive non-resubmitting provider status query for each `Unknown` payment.

Compose binds the API, database, RabbitMQ, and mock-provider ports to `127.0.0.1`. The API health check is `http://127.0.0.1:8080/health`. Put a TLS-terminating reverse proxy in front of the API if external access is needed; do not expose SQL Server, RabbitMQ, or mock-provider ports publicly.

## GitHub Actions secrets

Add these as repository secrets:

| Secret | Value |
|---|---|
| `DEPLOY_HOST` | VM DNS name or IP address |
| `DEPLOY_USER` | SSH deployment account |
| `DEPLOY_SSH_KEY` | Private SSH key authorized for that account |
| `DEPLOY_PATH` | Absolute deployment directory, such as `/opt/paylink` (no spaces) |
| `DEPLOY_KNOWN_HOSTS` | Verified SSH host-key line(s) for the VM |

Verify the host-key fingerprint through a trusted channel before saving it in `DEPLOY_KNOWN_HOSTS`; do not rely on an unverified runtime `ssh-keyscan`. The SSH public key corresponding to `DEPLOY_SSH_KEY` must be installed in the VM account's `authorized_keys`.

## Rollback behavior and limitations

Each release is unpacked into a commit-specific directory. The workflow switches the `current` release symlink, builds and starts the Compose stack, then polls `/health` for up to 150 seconds. If Compose startup or health verification fails, it switches back to the previous release and rebuilds/restarts that version. On the first deployment, there is no previous release to restore; a failed first deployment is stopped without deleting persistent volumes.

The API applies EF Core migrations at startup. The workflow rolls back application code and containers, not database schema or data. Keep migrations backward-compatible with the previous application release and maintain VM-level backups before deploying schema changes.

This repository's Compose stack points biller integrations at simulated local mock services. It is suitable for development and demonstrations, not for processing real biller transactions. Real provider endpoints, callback URLs, credentials, TLS, backups, and monitoring must be configured and reviewed before any production financial use. A cloud-provider-specific VM provisioning/IaC template is not included because no cloud vendor, region, or VM size was selected.
