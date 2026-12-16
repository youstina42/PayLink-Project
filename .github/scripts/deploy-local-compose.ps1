[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$RepositoryRoot,

    [Parameter(Mandatory)]
    [ValidatePattern('^[0-9a-fA-F]{40}$')]
    [string]$DeploymentSha
)

$ErrorActionPreference = 'Stop'

$RepositoryRoot = (Resolve-Path -LiteralPath $RepositoryRoot).Path
$ComposeFile = Join-Path $RepositoryRoot 'docker-compose.yml'
$EnvironmentFile = $env:PAYLINK_DEPLOY_ENV_FILE
$StateDirectory = if ($env:PAYLINK_DEPLOY_STATE_DIR) {
    $env:PAYLINK_DEPLOY_STATE_DIR
}
else {
    Join-Path $env:USERPROFILE '.paylink-deploy'
}

if ([string]::IsNullOrWhiteSpace($EnvironmentFile)) {
    throw 'Set PAYLINK_DEPLOY_ENV_FILE in the self-hosted runner environment to the external deployment .env file.'
}
if (-not [System.IO.Path]::IsPathRooted($EnvironmentFile)) {
    throw 'PAYLINK_DEPLOY_ENV_FILE must be an absolute path outside the checked-out repository.'
}
if (-not [System.IO.Path]::IsPathRooted($StateDirectory)) {
    throw 'PAYLINK_DEPLOY_STATE_DIR must be an absolute path.'
}

$EnvironmentFile = (Resolve-Path -LiteralPath $EnvironmentFile).Path
$repositoryPrefix = $RepositoryRoot.TrimEnd([char[]]@('\', '/')) + [System.IO.Path]::DirectorySeparatorChar
if ($EnvironmentFile.StartsWith($repositoryPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw 'PAYLINK_DEPLOY_ENV_FILE must be outside the checked-out repository so checkout cleanup cannot remove it.'
}
if (-not (Test-Path -LiteralPath $ComposeFile -PathType Leaf)) {
    throw "Compose file not found: $ComposeFile"
}
if (-not (Test-Path -LiteralPath $EnvironmentFile -PathType Leaf)) {
    throw "Deployment environment file not found: $EnvironmentFile"
}

New-Item -ItemType Directory -Path $StateDirectory -Force | Out-Null
$StateDirectory = (Resolve-Path -LiteralPath $StateDirectory).Path
if ($StateDirectory.StartsWith($repositoryPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw 'PAYLINK_DEPLOY_STATE_DIR must be outside the checked-out repository so checkout cleanup cannot remove rollback state.'
}
$StateFile = Join-Path $StateDirectory 'deployment-state.json'
$TemporaryStateFile = "$StateFile.tmp"
$TemporaryComposeFile = $null
$DeploymentSha = $DeploymentSha.ToLowerInvariant()

function Set-ComposeArguments {
    $script:ComposeGlobalArguments = @(
        '--env-file', $EnvironmentFile,
        '--project-directory', $RepositoryRoot,
        '--file', $ComposeFile
    )
}

Set-ComposeArguments

function Invoke-Compose {
    param(
        [Parameter(Mandatory)]
        [string[]]$ComposeArguments
    )

    & docker compose @ComposeGlobalArguments @ComposeArguments
    if ($LASTEXITCODE -ne 0) {
        throw "docker compose $($ComposeArguments -join ' ') failed with exit code $LASTEXITCODE."
    }
}

function Test-ContainerRunning {
    param([Parameter(Mandatory)][string]$ContainerName)

    $status = & docker inspect --format '{{.State.Status}}' $ContainerName 2>$null
    if ($LASTEXITCODE -ne 0) {
        return $false
    }

    return (($status -join '').Trim() -eq 'running')
}

function Test-ContainerHealthy {
    param([Parameter(Mandatory)][string]$ContainerName)

    $status = & docker inspect --format '{{if .State.Health}}{{.State.Health.Status}}{{else}}none{{end}}' $ContainerName 2>$null
    if ($LASTEXITCODE -ne 0) {
        return $false
    }

    return (($status -join '').Trim() -eq 'healthy')
}


function Test-HttpEndpointHealthy {
    param(
        [Parameter(Mandatory)]
        [string]$Uri
    )
    try {
        $response = Invoke-WebRequest `
            -Uri $Uri `
            -UseBasicParsing `
            -TimeoutSec 5

        return ($response.StatusCode -eq 200)
    }
    catch {
        return $false
    }
}


function Wait-ForStackHealth {
    param([int]$TimeoutSeconds = 300)

    $requiredContainers = @(
        'paylink-database',
        'paylink-rabbitmq',
        'paylink-api',
        'electroco-mock',
        'aquaco-mock',
        'topupnet-mock'
    )
    $stopwatch = [System.Diagnostics.Stopwatch]::StartNew()
    while ($stopwatch.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
        $containersRunning = $true
        foreach ($container in $requiredContainers) {
            if (-not (Test-ContainerRunning -ContainerName $container)) {
                $containersRunning = $false
                break
            }
        }

        if (
            $containersRunning -and
            (Test-ContainerHealthy -ContainerName 'paylink-database') -and
            (Test-ContainerHealthy -ContainerName 'paylink-rabbitmq') -and
            (Test-HttpEndpointHealthy -Uri 'http://127.0.0.1:8080/health') -and
            (Test-HttpEndpointHealthy -Uri 'http://127.0.0.1:5101/health') -and
            (Test-HttpEndpointHealthy -Uri 'http://127.0.0.1:5102/health') -and
            (Test-HttpEndpointHealthy -Uri 'http://127.0.0.1:5103/health')
        ) {
            return $true
        }

        $remainingSeconds = $TimeoutSeconds - $stopwatch.Elapsed.TotalSeconds
        if ($remainingSeconds -gt 0) {
            Start-Sleep -Seconds ([Math]::Min(5, [Math]::Ceiling($remainingSeconds)))
        }
    }

    return $false
}

$previousTag = $null
$previousComposeFile = $null
if (Test-Path -LiteralPath $StateFile -PathType Leaf) {
    try {
        $previousState = Get-Content -LiteralPath $StateFile -Raw | ConvertFrom-Json
    }
    catch {
        throw "Deployment state file is invalid; refusing an untracked deployment: $StateFile"
    }

    $previousTag = [string]$previousState.currentTag
    $previousComposeFile = [string]$previousState.composeFile
    if ([string]::IsNullOrWhiteSpace($previousTag)) {
        throw "Deployment state has no current image tag; refusing deployment without a rollback target: $StateFile"
    }
    if ($previousTag -notmatch '^[0-9a-fA-F]{40}$') {
        throw "Deployment state contains an invalid current image tag: $StateFile"
    }

    if ([string]::IsNullOrWhiteSpace($previousComposeFile) -or
        -not (Test-Path -LiteralPath $previousComposeFile -PathType Leaf)) {
        throw "The previous Compose definition is unavailable; refusing deployment without a complete rollback target: $StateFile"
    }

    foreach ($imageName in @('paylink-api', 'electroco-mock', 'aquaco-mock', 'topupnet-mock')) {
        $previousImage = & docker image inspect "${imageName}:$previousTag" 2>$null
        if ($LASTEXITCODE -ne 0) {
            throw "Previous image ${imageName}:$previousTag is unavailable; refusing deployment without a complete rollback stack."
        }
    }
}

$originalImageTag = $env:PAYLINK_IMAGE_TAG
try {
    $env:PAYLINK_IMAGE_TAG = $DeploymentSha
    Invoke-Compose -ComposeArguments @('config', '--quiet')

    Write-Host "Building and starting the PayLink Compose stack for $DeploymentSha."
    Invoke-Compose -ComposeArguments @('up', '--detach', '--build')

    if (-not (Wait-ForStackHealth)) {
        throw 'The full Compose stack did not become healthy within 300 seconds.'
    }

    $state = [ordered]@{
        currentTag = $DeploymentSha
        previousTag = $previousTag
        composeFile = Join-Path $StateDirectory "docker-compose-$DeploymentSha.yml"
        deployedAtUtc = [DateTime]::UtcNow.ToString('o')
    }
    $TemporaryComposeFile = "$($state.composeFile).tmp"
    Copy-Item -LiteralPath $ComposeFile -Destination $TemporaryComposeFile -Force
    Move-Item -LiteralPath $TemporaryComposeFile -Destination $state.composeFile -Force

    $stateJson = $state | ConvertTo-Json
    [System.IO.File]::WriteAllText(
        $TemporaryStateFile,
        $stateJson,
        [System.Text.UTF8Encoding]::new($false)
    )
    Move-Item -LiteralPath $TemporaryStateFile -Destination $StateFile -Force

    Write-Host "PayLink commit $DeploymentSha is healthy. Previous image: $previousTag"
}
catch {
    $deploymentError = $_.Exception.Message
    try {
        Invoke-Compose -ComposeArguments @('ps')
    }
    catch {
        Write-Host "Unable to list Compose status after deployment failure: $($_.Exception.Message)"
    }

    if ($previousTag) {
        Write-Warning "Deployment failed; restoring application images $previousTag. Database volumes and schema will not be rolled back."
        try {
            $env:PAYLINK_IMAGE_TAG = $previousTag
            $ComposeFile = $previousComposeFile
            Set-ComposeArguments
            Invoke-Compose -ComposeArguments @('up', '--detach', '--no-build')
            if (-not (Wait-ForStackHealth)) {
                throw "The previous deployment $previousTag did not pass health checks."
            }
        }
        catch {
            throw "Deployment failed: $deploymentError Rollback to $previousTag also failed: $($_.Exception.Message)"
        }

        throw "Deployment failed and was rolled back to ${previousTag}: $deploymentError"
    }

    throw "First deployment failed and no previous application image exists for rollback: $deploymentError"
}
finally {
    $env:PAYLINK_IMAGE_TAG = $originalImageTag
    if (Test-Path -LiteralPath $TemporaryStateFile) {
        Remove-Item -LiteralPath $TemporaryStateFile -Force
    }
    if ($TemporaryComposeFile -and (Test-Path -LiteralPath $TemporaryComposeFile)) {
        Remove-Item -LiteralPath $TemporaryComposeFile -Force
    }
}
