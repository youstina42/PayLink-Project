<#
.SYNOPSIS
    Safe, idempotent local demonstration setup for PayLink.
.DESCRIPTION
    Provisions Demo Admin, Support, Agent (+ wallet), ElectroCo, AquaCo, TopUpNet,
    their services, required fields, initial fee rules, and payment limits without
    overwriting existing records or resetting existing passwords.

    Passwords are never hardcoded; supply PAYLINK_DEMO_*_PASSWORD in .env or the shell,
    or enter them interactively when prompted. Pass -ResetDemoPasswords explicitly in
    local Development to reset only the three fixed demo staff/agent passwords.
#>
[CmdletBinding()]
param(
    [string]$ConnectionString = $env:ConnectionStrings__DefaultConnection,
    [switch]$ResetDemoPasswords,
    [switch]$Migrate
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$envPath = Join-Path $repoRoot '.env'

function Read-DotEnvValue {
    param([string]$FilePath, [string]$Key)
    if (-not (Test-Path -LiteralPath $FilePath -PathType Leaf)) {
        return $null
    }
    $pattern = "^\s*$([regex]::Escape($Key))\s*="
    $line = Get-Content -LiteralPath $FilePath | Where-Object { $_ -match $pattern } | Select-Object -First 1
    if (-not $line) {
        return $null
    }
    return ($line -split '=', 2)[1].Trim().Trim('"').Trim("'")
}

if ([string]::IsNullOrWhiteSpace($ConnectionString)) {
    $saPassword = Read-DotEnvValue -FilePath $envPath -Key 'MSSQL_SA_PASSWORD'
    if (-not [string]::IsNullOrWhiteSpace($saPassword)) {
        $ConnectionString = "Server=tcp:127.0.0.1,1433;Database=PayLinkDB;User Id=sa;Password=$saPassword;TrustServerCertificate=True;"
    }
}

if ([string]::IsNullOrWhiteSpace($ConnectionString)) {
    Write-Error "Provide -ConnectionString or set ConnectionStrings__DefaultConnection (or MSSQL_SA_PASSWORD in .env)."
    exit 1
}

foreach ($varName in @(
    'ASPNETCORE_ENVIRONMENT',
    'PAYLINK_DEMO_ADMIN_PASSWORD',
    'PAYLINK_DEMO_SUPPORT_PASSWORD',
    'PAYLINK_DEMO_AGENT_PASSWORD'
)) {
    if ([string]::IsNullOrWhiteSpace([Environment]::GetEnvironmentVariable($varName))) {
        $fromFile = Read-DotEnvValue -FilePath $envPath -Key $varName
        if (-not [string]::IsNullOrWhiteSpace($fromFile)) {
            [Environment]::SetEnvironmentVariable($varName, $fromFile, 'Process')
        }
    }
}

$env:ConnectionStrings__DefaultConnection = $ConnectionString
$projectPath = Join-Path $PSScriptRoot 'PayLink.DemoSetup\PayLink.DemoSetup.csproj'

$toolArgs = @()
if ($Migrate) {
    $toolArgs += '--migrate'
}
if ($ResetDemoPasswords) {
    $toolArgs += '--reset-demo-passwords'
}

if ($toolArgs.Count -gt 0) {
    dotnet run --project $projectPath -- @toolArgs
}
else {
    dotnet run --project $projectPath
}
exit $LASTEXITCODE
