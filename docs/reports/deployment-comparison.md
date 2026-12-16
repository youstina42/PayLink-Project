# PayLink Deployment Approaches

**Comparison date:** 2026-12-16  
**Scope:** ASP.NET Core API, SQL Server, RabbitMQ, background workers, Docker
Compose, persistent data, health checks, and three development/test biller
mocks.

## Assumptions

This compares one small team environment and one continuously available
production-like deployment. No cloud region, VM size, database tier, traffic
profile, availability target, contract discount, or data-retention tier was
specified, so exact currency amounts would be false precision. Cost entries
are relative cost drivers, not price quotations. Use the linked official
calculators with the team's actual region and service sizes before budgeting.
The mock billers are a local/testing dependency and are not assumed to be
production services.

| Approach | Cost | Scalability | Availability | Operations / security | Database and broker | Deploy and rollback |
|---|---|---|---|---|---|---|
| **Local deployment** | Lowest marginal cloud spend; costs are the developer machine, electricity, internet, and staff time. Not a production availability guarantee. | Limited to one machine; API, SQL, broker, and workers compete for local CPU, RAM, and disk. | One machine is a single point of failure; local volumes are not a backup strategy. | Lowest operational complexity. Bind development ports to loopback, keep secrets in ignored `.env`, use non-production data. Laptop loss or compromise exposes local data/secrets. | Existing Compose runs SQL Server and RabbitMQ with named persistent volumes. The team owns backup and restore. | `docker compose build`; `docker compose up --detach`. Stop with `docker compose stop`; Compose down must not remove volumes. Roll back the application image/source only after checking migration compatibility. |
| **Cloud VM (comparison only)** | Fixed compute cost while allocated, plus managed disk, public IP/network egress, backups, monitoring, and potentially SQL Server licensing. One VM can be cheaper and simpler than splitting this small stack, but it does not provide managed database operations. | Scale-up is straightforward; scale-out requires load balancing, shared state, and separating stateful SQL/RabbitMQ from API replicas. | A single VM remains a single point of failure. Higher availability requires redundant VMs, storage/backup design, and tested recovery. | The operator patches the OS, Docker, SQL Server, RabbitMQ, host firewall, secrets, and monitoring. Harden SSH, use least privilege and private networking; do not expose SQL/RabbitMQ publicly. | Closest fit to current Compose and SQL Server/RabbitMQ design. The VM owner remains responsible for SQL/RabbitMQ backup, upgrades, capacity, and recovery. | Kept only as a comparison requested for the project report. PayLink has no VM deployment workflow or SSH deployment configuration. |
| **Managed cloud container service** | Usage-based container compute may reduce idle application costs; total cost includes managed SQL, storage, ingress, logs, network egress, backups, and a broker. May exceed a single VM for a small always-on stack. | Strongest option for independently scaling stateless API/worker containers and scaling to zero where acceptable. Stateful dependencies scale separately. | Platform handles container placement and service availability, but the team must configure replicas, probes, database HA, broker durability, and zone/region strategy. | Less host/container orchestration work; more platform, identity, network, policy, and observability configuration. Managed service identity and private endpoints can improve security, but configuration mistakes remain possible. | Best practice is managed SQL. RabbitMQ needs a compatible managed RabbitMQ service or a separately operated broker; replacing it with a different messaging service is an architecture/code change, not a drop-in deployment change. | Rolling revisions and traffic controls can simplify application rollback. Database migrations still require backward-compatible expand/contract sequencing and backups; deployment rollback does not reverse schema changes. |

## Team implementation and recommendation

The selected deployment approach is **local Docker Compose through a Windows
self-hosted GitHub Actions runner** on the team's laptop. After successful CI
for a push to `main`, the workflow checks out the tested commit, builds and
starts the full Compose stack, verifies service health, and attempts an
application-image rollback on failure. The Cloud VM row above is for
comparison only; there is no VM or SSH deployment implementation in the
repository. No local deployment success is claimed until this workflow has
been run on the team's laptop.

For the assignment-sized project, local Compose is the most reproducible
development/test environment. The VM keeps the existing SQL Server, RabbitMQ,
worker, and Compose packaging with a modest operational transition, but
requires explicit backups, monitoring, patching, and a recovery plan. A managed
container service is the stronger scaling/operations direction if production
availability is required, but it entails separately selecting managed SQL and
a RabbitMQ-compatible broker and validating the changes; it is not operational
in this repository.

## Current price sources

Microsoft's official pricing pages are dynamic and state that estimates vary
with region, agreement, currency, and date. They do not provide one
architecture-independent monthly number. For that reason this report records
the current pricing sources but does not invent a numeric estimate:

- [Azure Linux Virtual Machines pricing](https://azure.microsoft.com/en-us/pricing/details/virtual-machines/linux/) — accessed 2026-12-16.
- [Azure Container Apps pricing](https://azure.microsoft.com/en-us/pricing/details/container-apps/) — accessed 2026-12-16.
- [Azure SQL Database pricing](https://azure.microsoft.com/en-us/pricing/details/azure-sql-database/single/) — accessed 2026-12-16.
- [Azure Pricing Calculator](https://azure.microsoft.com/en-us/pricing/calculator/) — use the target region, agreement, expected monthly uptime/replicas, database capacity/HA, disk, egress, and logging assumptions before quoting.

The cost comparison intentionally excludes discounts, taxes, support plans,
license entitlements, data egress volumes, backup retention, and high
availability replicas because the team has not specified those inputs.
