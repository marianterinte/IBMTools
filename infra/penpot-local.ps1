# Local Penpot 2.20.0 on the existing rootless Podman machine. No Compose provider required.
[CmdletBinding()]
param(
    [ValidateSet('Start', 'Stop', 'Status')][string]$Action = 'Status',
    [string]$PodmanPath = 'podman.exe'
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$prefix = 'prism-penpot-local'
$label = "devprism.stack=$prefix"
$connection = @('--connection', 'podman-machine-default')
$projectRoot = Split-Path -Parent $PSScriptRoot
$stateDir = Join-Path $projectRoot '.local/penpot'
$envFile = Join-Path $stateDir '.env'
$origin = 'http://127.0.0.1:9001'
$services = @('db', 'valkey', 'backend', 'exporter', 'frontend')
$images = @{
    db = 'docker.io/library/postgres:15'
    valkey = 'docker.io/valkey/valkey:8.1'
    backend = 'docker.io/penpotapp/backend:2.20.0'
    exporter = 'docker.io/penpotapp/exporter:2.20.0'
    frontend = 'docker.io/penpotapp/frontend:2.20.0'
}

function Invoke-Podman([string[]]$Arguments) {
    & $PodmanPath @connection @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Podman failed: $($Arguments[0])." }
}

function Test-Resource([string]$Kind, [string]$Name) {
    & $PodmanPath @connection $Kind exists $Name
    if ($LASTEXITCODE -eq 1) { return $false }
    if ($LASTEXITCODE -ne 0) { throw "Could not check $Kind $Name." }
    $format = if ($Kind -eq 'container') { '{{index .Config.Labels "devprism.stack"}}' } else { '{{index .Labels "devprism.stack"}}' }
    $owner = Invoke-Podman @($Kind, 'inspect', '--format', $format, $Name)
    if ($owner -ne $prefix) { throw "An unrelated $Kind uses the name $Name." }
    return $true
}

if ((Invoke-Podman @('info', '--format', '{{.Host.Security.Rootless}}')) -ne 'true') { throw 'The rootless Podman connection is required.' }
if ($Action -eq 'Status') {
    Invoke-Podman @('ps', '-a', '--filter', "label=$label", '--format', '{{.Names}} {{.Status}} {{.Ports}}')
    return
}
if ($Action -eq 'Stop') {
    for ($i = $services.Length - 1; $i -ge 0; $i--) {
        $name = "$prefix-$($services[$i])"
        if (Test-Resource 'container' $name) { Invoke-Podman @('stop', $name) }
    }
    return
}

$dbVolumeExists = Test-Resource 'volume' "$prefix-db"
if (-not (Test-Path -LiteralPath $envFile -PathType Leaf)) {
    if ($dbVolumeExists) { throw 'The existing database needs its original local .env file.' }
    [IO.Directory]::CreateDirectory($stateDir) | Out-Null
    $password = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32)).ToLowerInvariant()
    $secret = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(64))
    [IO.File]::WriteAllLines($envFile, @("POSTGRES_PASSWORD=$password", "PENPOT_DATABASE_PASSWORD=$password", "PENPOT_SECRET_KEY=$secret"))
}
foreach ($image in $images.Values) {
    & $PodmanPath @connection image exists $image
    if ($LASTEXITCODE -eq 1) { Invoke-Podman @('pull', $image) }
    elseif ($LASTEXITCODE -ne 0) { throw 'Could not check local images.' }
}
if (-not (Test-Resource 'network' $prefix)) { Invoke-Podman @('network', 'create', '--label', $label, $prefix) | Out-Null }
foreach ($name in @("$prefix-db", "$prefix-assets")) {
    if (-not (Test-Resource 'volume' $name)) { Invoke-Podman @('volume', 'create', '--label', $label, $name) | Out-Null }
}

$flags = 'enable-login-with-password enable-registration enable-access-tokens disable-email-verification disable-secure-session-cookies disable-admin-console disable-mcp disable-telemetry'
$common = @('--env', "PENPOT_PUBLIC_URI=$origin", '--env', "PENPOT_FLAGS=$flags")
$settings = @{
    db = @('--network-alias', 'penpot-postgres', '--env-file', $envFile, '--env', 'POSTGRES_DB=penpot', '--env', 'POSTGRES_USER=penpot',
        '--env', 'POSTGRES_INITDB_ARGS=--data-checksums', '--volume', "${prefix}-db:/var/lib/postgresql/data")
    valkey = @('--network-alias', 'penpot-valkey', '--env', 'VALKEY_EXTRA_FLAGS=--maxmemory 128mb --maxmemory-policy volatile-lfu')
    backend = @('--network-alias', 'penpot-backend', '--env-file', $envFile) + $common + @(
        '--env', 'PENPOT_DATABASE_URI=postgresql://penpot-postgres/penpot', '--env', 'PENPOT_DATABASE_USERNAME=penpot',
        '--env', 'PENPOT_REDIS_URI=redis://penpot-valkey/0', '--env', 'PENPOT_OBJECTS_STORAGE_BACKEND=fs',
        '--env', 'PENPOT_OBJECTS_STORAGE_FS_DIRECTORY=/opt/data/assets', '--env', 'PENPOT_TELEMETRY_ENABLED=false',
        '--env', 'JAVA_TOOL_OPTIONS=-Xmx720m -XX:ActiveProcessorCount=2', '--volume', "${prefix}-assets:/opt/data/assets")
    exporter = @('--network-alias', 'penpot-exporter', '--env-file', $envFile) + $common + @(
        '--env', 'PENPOT_INTERNAL_URI=http://penpot-frontend:8080', '--env', 'PENPOT_REDIS_URI=redis://penpot-valkey/0',
        '--env', 'PENPOT_EXPORTER_MAX_CONCURRENT_JOBS=1', '--env', 'PENPOT_WASM_WORKER_POOL_MAX=1')
    frontend = @('--network-alias', 'penpot-frontend', '--publish', '127.0.0.1:9001:8080', '--volume', "${prefix}-assets:/opt/data/assets:ro") + $common
}

foreach ($service in $services) {
    $name = "$prefix-$service"
    if (Test-Resource 'container' $name) {
        if ((Invoke-Podman @('container', 'inspect', '--format', '{{.State.Running}}', $name)) -ne 'true') { Invoke-Podman @('start', $name) }
    } else {
        Invoke-Podman (@('run', '--detach', '--pull=never', '--http-proxy=false', '--label', $label, '--name', $name, '--network', $prefix) + $settings[$service] + @($images[$service])) | Out-Null
    }
    if ($service -eq 'db' -or $service -eq 'valkey') {
        $probe = if ($service -eq 'db') { @('pg_isready', '-U', 'penpot', '-d', 'penpot', '-h', '127.0.0.1') } else { @('valkey-cli', 'ping') }
        $ready = $false
        for ($i = 0; $i -lt 30; $i++) {
            & $PodmanPath @connection exec $name @probe 2>$null | Out-Null
            if ($LASTEXITCODE -eq 0) { $ready = $true; break }
            Start-Sleep -Seconds 2
        }
        if (-not $ready) { throw "$service did not become ready in time." }
    }
}
Write-Host "Penpot containers started. Initial database migrations may take a minute: $origin/"
