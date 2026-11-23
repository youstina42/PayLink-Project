# PayLink

A bill-payment and digital-wallet backend system.

## Technology Stack
- .NET 9 (ASP.NET Core)
- SQL Server 2022
- Docker and Docker Compose
- GitHub Actions
- xUnit

## Prerequisites
- Docker Desktop

## Run the Project

```bash
git clone https://github.com/youstina42/PayLink-Project.git
cd PayLink-Project
docker compose up --build
```

Open http://localhost:8080/health. You should see `PayLink is running`.

## Project Structure
- `src/PayLink.Api` - the ASP.NET Core application and its Dockerfile
- `tests/PayLink.Tests` - unit tests (xUnit)
- `docs/` - requirements, design, prompt log and reports
- `.github/workflows/ci.yml` - the CI pipeline
- `docker-compose.yml` - starts the API and SQL Server

## Team Members
(write each member's name and role here)
