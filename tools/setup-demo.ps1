<#
.SYNOPSIS
    Safe, idempotent local demonstration setup for PayLink.
.DESCRIPTION
    Provisions Demo Admin, Support, Agent (+ wallet), ElectroCo, AquaCo, TopUpNet,
    their services, required fields, and initial fee rules without overwriting existing rows.
    Passwords are never hardcoded; supply PAYLINK_DEMO_*_PASSWORD env vars or enter interactively.
#>
[CmdletBinding()]
param(
    [string]$ConnectionString = $env:ConnectionStrings__DefaultConnection
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($ConnectionString)) {
    $repoRoot = Split-Path -Parent $PSScriptRoot
    $envPath = Join-Path $repoRoot '.env'
    if (Test-Path $envPath) {
        $saLine = Get-Content $envPath | Where-Object { $_ -match '^\s*MSSQL_SA_PASSWORD\s*=' } | Select-Object -First 1
        if ($saLine) {
            $saPassword = ($saLine -split '=', 2)[1].Trim().Trim('"').Trim("'")
            if (-not [string]::IsNullOrWhiteSpace($saPassword)) {
                $ConnectionString = "Server=localhost,1433;Database=PayLinkDB;User Id=sa;Password=$saPassword;TrustServerCertificate=True;"
            }
        }
    }
}

if ([string]::IsNullOrWhiteSpace($ConnectionString)) {
    Write-Error "Provide -ConnectionString or set ConnectionStrings__DefaultConnection (or MSSQL_SA_PASSWORD in .env)."
    exit 1
}

$env:ConnectionStrings__DefaultConnection = $ConnectionString
$projectPath = Join-Path $PSScriptRoot 'PayLink.DemoSetup\PayLink.DemoSetup.csproj'
dotnet run --project $projectPath
exit $LASTEXITCODE
