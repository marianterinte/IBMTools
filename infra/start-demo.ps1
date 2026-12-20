# Documentation V2.0/08-demo-local.md — one-command startup on a provisioned Windows workstation.
[CmdletBinding()]
param([switch]$Restart, [switch]$PrismOnly, [switch]$NoBrowser)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$local = Join-Path $root '.local'
$launcher = Join-Path $local 'start-bootstrap-preview.ps1'
$profilePath = Join-Path $local 'starter.settings.json'
$pidPath = Join-Path $local 'starter-process.json'
$ps = Join-Path $PSHOME 'pwsh.exe'
$url = 'https://localhost:5081'
$previewUrl = 'http://127.0.0.1:5181'
$warnings = [System.Collections.Generic.List[string]]::new()

function Invoke-Step([string]$Name, [scriptblock]$Action) {
    Write-Host "`n$Name"
    & $Action
    if ($LASTEXITCODE -ne 0) { throw "$Name failed (exit $LASTEXITCODE)." }
}

function Test-Http([string]$Url, [string]$Method = 'GET') {
    try {
        $request = @{ Uri = $Url; Method = $Method; TimeoutSec = 3; NoProxy = $true }
        if ($Method -eq 'POST') { $request.ContentType = 'application/json'; $request.Body = '{}' }
        return (Invoke-WebRequest @request).StatusCode -eq 200
    } catch { return $false }
}

function Test-Prism {
    try { return (Invoke-RestMethod "$url/api/v1/health" -TimeoutSec 3 -NoProxy).database -eq 'ready' }
    catch { return $false }
}

function Wait-Http([string]$Url, [int]$Seconds, [string]$Method = 'GET') {
    $deadline = [DateTime]::UtcNow.AddSeconds($Seconds)
    do {
        if (Test-Http $Url $Method) { return $true }
        Start-Sleep -Seconds 1
    } while ([DateTime]::UtcNow -lt $deadline)
    return $false
}

function Invoke-Optional([string]$Name, [scriptblock]$Action) {
    try { & $Action }
    catch {
        $warnings.Add($Name)
        Write-Warning ("{0}: {1}" -f $Name, $_.Exception.Message)
    }
}

function Find-Executable([string]$Portable, [string]$Name) {
    $path = Join-Path $root $Portable
    if (Test-Path -LiteralPath $path -PathType Leaf) { return $path }
    return (Get-Command $Name -CommandType Application | Select-Object -First 1).Source
}

function Start-Postgres {
    $name = $profile.Starter.PostgresService
    if ([string]::IsNullOrWhiteSpace($name)) { return }
    $service = Get-Service -Name $name
    if ($service.Status -eq 'Stopped') {
        try { Start-Service -InputObject $service }
        catch { throw "Could not start PostgreSQL service '$name'. Run the starter with an account allowed to start it." }
    }
    $service.WaitForStatus('Running', [TimeSpan]::FromSeconds(20))
    Write-Host "PostgreSQL service running: $name"
}

function Start-Prism {
    $listeners = @(Get-NetTCPConnection -LocalPort 5081 -State Listen -ErrorAction SilentlyContinue | Select-Object -ExpandProperty OwningProcess -Unique)
    $ready = !$Restart -and (Test-Prism)
    if ($ready -and ($PrismOnly -or (Test-Http "$previewUrl/api/health"))) { Write-Host "Prism already ready: $url"; return }
    if ($ready -and !(Test-Path -LiteralPath $pidPath -PathType Leaf)) {
        Write-Host "Prism already ready: $url"
        return
    }
    if (!(Test-Path -LiteralPath $launcher -PathType Leaf)) { throw 'Missing .local/start-bootstrap-preview.ps1. Provision this workstation first (see the demo runbook).' }
    $previous = 0
    if ($listeners.Count) {
        if ($listeners.Count -ne 1 -or !(Test-Path -LiteralPath $pidPath -PathType Leaf)) { throw 'Port 5081 is occupied. Stop the existing Prism instance before restarting with starter.bat.' }
        $record = Get-Content -LiteralPath $pidPath -Raw | ConvertFrom-Json
        $process = Get-Process -Id $listeners[0]
        # PowerShell may read the JSON timestamp as a string or a DateTime, depending on its version.
        $recordedStart = ([datetimeoffset]$record.Started).UtcDateTime
        if ($record.ProcessId -ne $process.Id -or $recordedStart -ne $process.StartTime.ToUniversalTime()) {
            throw 'Port 5081 belongs to a process this starter did not launch. Stop it explicitly before restarting.'
        }
        $previous = $process.Id
    }

    $sdk = (Get-Content -LiteralPath (Join-Path $root 'global.json') -Raw | ConvertFrom-Json).sdk.version
    $nodeVersion = (Get-Content -LiteralPath (Join-Path $root '.node-version') -Raw).Trim()
    $dotnet = Find-Executable ".tools/dotnet-$sdk/dotnet.exe" 'dotnet.exe'
    $node = Find-Executable ".tools/node-v$nodeVersion-win-x64/node.exe" 'node.exe'
    if ((& $node --version) -ne "v$nodeVersion") { throw "Node.js $nodeVersion is required (see .node-version)." }
    $env:DOTNET_ROOT = Split-Path -Parent $dotnet
    $env:Path = "$(Split-Path -Parent $node);$env:DOTNET_ROOT;$env:Path"
    if ((& $dotnet --version) -ne $sdk) { throw ".NET SDK $sdk is required (see global.json)." }

    # Publish to a fresh directory before stopping the running instance; Windows locks loaded DLLs.
    $package = 'starter-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff')
    $output = Join-Path $local $package
    $npm = Find-Executable ".tools/node-v$nodeVersion-win-x64/npm.cmd" 'npm.cmd'
    $lock = Join-Path $root 'web/package-lock.json'
    $stamp = Join-Path $root 'web/node_modules/.prism-starter-lock'
    $fingerprint = "$nodeVersion/$((Get-FileHash -LiteralPath $lock).Hash)"
    if (!(Test-Path -LiteralPath $stamp) -or (Get-Content -LiteralPath $stamp -Raw).Trim() -ne $fingerprint) {
        Invoke-Step 'Installing frontend dependencies' { & $npm --prefix web ci }
        Set-Content -LiteralPath $stamp -Value $fingerprint
    }
    Invoke-Step 'Building frontend' { & $npm --prefix web run build }
    Invoke-Step 'Publishing Prism' { & $dotnet publish src/DevPrism.Api/DevPrism.Api.csproj -c Release -o $output -p:RestoreLockedMode=true }
    if (Test-Path -LiteralPath $profilePath -PathType Leaf) {
        Copy-Item -LiteralPath $profilePath -Destination (Join-Path $output 'appsettings.Production.json')
    }
    $env:ASPNETCORE_ENVIRONMENT = 'Production'
    $env:DOTNET_ENVIRONMENT = 'Production'
    $env:AppPreview__StartOnStartup = if ($PrismOnly) { 'false' } else { 'true' }
    $argsForLaunch = @('-NoProfile', '-File', $launcher, '-Publish', $package)
    if ($previous) { $argsForLaunch += @('-PreviousProcess', $previous) }
    Write-Host "`nStarting Prism"
    & $ps @argsForLaunch
    if ($LASTEXITCODE -ne 0 -or !(Test-Prism)) {
        throw "Prism did not become ready. Check .local/$package.stdout.log and .local/$package.stderr.log."
    }
    $id = Get-NetTCPConnection -LocalPort 5081 -State Listen | Select-Object -ExpandProperty OwningProcess -Unique
    $process = Get-Process -Id $id
    @{ ProcessId = $process.Id; Started = $process.StartTime.ToUniversalTime().ToString('o') } | ConvertTo-Json | Set-Content -LiteralPath $pidPath
}

function Start-Dependencies {
    $podman = (Get-Command podman.exe -CommandType Application | Select-Object -First 1).Source
    $state = & $podman machine inspect --format '{{.State}}' podman-machine-default
    if ($LASTEXITCODE -ne 0) { throw 'Set up the podman-machine-default machine first.' }
    if ($state -eq 'stopped') { Invoke-Step 'Starting Podman' { & $podman machine start podman-machine-default } }
    if ((& $podman --connection podman-machine-default info --format '{{.Host.Security.Rootless}}') -ne 'true') { throw 'The rootless Podman connection is not ready.' }
    Write-Host 'Podman rootless ready'

    Invoke-Optional 'Penpot' {
        $api = 'http://127.0.0.1:9001/api/rpc/command/get-profile'
        if (!(Test-Http $api POST)) {
            Invoke-Step 'Starting Penpot' { & $ps -NoProfile -File (Join-Path $PSScriptRoot 'penpot-local.ps1') -Action Start -PodmanPath $podman }
            if (!(Wait-Http $api 45 POST)) { throw 'The local API did not become ready on port 9001.' }
        }
        Write-Host 'Penpot ready: http://127.0.0.1:9001/'
    }
    Invoke-Optional 'Grafana / MCP / Loki' {
        $monitoringId = [guid]::Empty
        if ($profile.Monitoring.ProjectId) { $monitoringId = [guid]$profile.Monitoring.ProjectId }
        $grafana = 'http://127.0.0.1:3000/api/health'
        $mcp = 'http://127.0.0.1:8000/healthz'
        $loki = 'http://127.0.0.1:3100/ready'
        if (!(Test-Http $grafana) -or !(Test-Http $mcp) -or ($monitoringId -ne [guid]::Empty -and !(Test-Http $loki))) {
            Invoke-Step 'Starting Grafana services' { & $ps -NoProfile -File (Join-Path $PSScriptRoot 'grafana-local.ps1') -Action Start -PodmanPath $podman -MonitoringProjectId $monitoringId }
        }
        if (!(Wait-Http $grafana 30) -or !(Wait-Http $mcp 30) -or ($monitoringId -ne [guid]::Empty -and !(Wait-Http $loki 35))) {
            throw 'One or more health endpoints did not become ready.'
        }
        Write-Host 'Grafana and Grafana MCP ready: http://127.0.0.1:3000/'
        if ($monitoringId -ne [guid]::Empty) { Write-Host 'Loki ready' }
        elseif (!(Test-Http $loki)) { throw 'Loki needs Monitoring:ProjectId in .local/starter.settings.json.' }
    }
    Invoke-Optional 'Penpot MCP' {
        $manifest = 'http://localhost:4400/manifest.json'
        if (!(Test-Http $manifest)) {
            $script = Join-Path $PSScriptRoot 'penpot-mcp-local.ps1'
            $process = Start-Process $ps -ArgumentList @('-NoProfile', '-File', ('"' + $script + '"')) -WorkingDirectory $root -PassThru -WindowStyle Hidden `
                -RedirectStandardOutput (Join-Path $local 'starter-penpot-mcp.stdout.log') -RedirectStandardError (Join-Path $local 'starter-penpot-mcp.stderr.log')
            if (!(Wait-Http $manifest 45)) { throw "Plugin manifest not ready (process $($process.Id)). See .local/starter-penpot-mcp.stderr.log." }
        }
        Write-Host 'Penpot MCP manifest ready; canvas operations require the editor plugin session.'
    }
}

$mutex = [System.Threading.Mutex]::new($false, 'Local\DevPrismDemoStarter')
$locked = $false
try {
    try { $locked = $mutex.WaitOne(0) } catch [System.Threading.AbandonedMutexException] { $locked = $true }
    if (!$locked) { throw 'Another Prism starter is already running.' }
    Set-Location $root
    New-Item -ItemType Directory -Force -Path $local | Out-Null
    $profile = if (Test-Path -LiteralPath $profilePath -PathType Leaf) { Get-Content -LiteralPath $profilePath -Raw | ConvertFrom-Json }
    Start-Postgres
    if (!$PrismOnly) { Invoke-Optional 'Demo dependencies' { Start-Dependencies } }
    Start-Prism
    if (!$NoBrowser) { Invoke-Optional 'Opening browser' { Start-Process "$url/projects" } }
    if (!$PrismOnly) {
        Invoke-Optional 'DishRating preview' {
            if (!(Wait-Http "$previewUrl/api/health" 200) -or !(Test-Http "$previewUrl/")) {
                throw 'Preview not ready. Check App preview in Prism and the startup log; a running older Prism may need starter.bat -Restart.'
            }
            Write-Host "DishRating ready: $previewUrl/"
        }
    }
    Write-Host "`nPrism: $url/projects"
    if ($warnings.Count) { Write-Warning ('Review: ' + ($warnings -join ', ')); exit 2 }
} catch {
    Write-Host $_.Exception.Message -ForegroundColor Red
    exit 1
} finally {
    if ($locked) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
