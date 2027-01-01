#Requires -Version 7.4
# Documentation V2.0/08-demo-local.md — one-command startup on a provisioned Windows workstation.
[CmdletBinding()]
param([switch]$Restart, [switch]$PrismOnly, [switch]$NoBrowser, [switch]$UseRunningPostgres)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'starter-paths.ps1')
$local = Join-Path $root '.local'
$legacyLauncher = Join-Path $local 'start-bootstrap-preview.ps1'
$profilePath = Join-Path $local 'starter.settings.json'
$credentialsPath = Join-Path $local 'starter.credentials.ps1'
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

function Get-PrismDatabaseStatus {
    try {
        $status = (Invoke-RestMethod "$url/api/v1/health" -TimeoutSec 5 -NoProxy -SkipHttpErrorCheck).database
        if ($status -in 'ready', 'notConfigured', 'migrationRequired', 'unreachable') { return $status }
    } catch { }
    return 'no response'
}

function Test-PrismFrontend {
    try {
        $page = Invoke-WebRequest "$url/projects" -Headers @{ Accept = 'text/html' } -TimeoutSec 5 -NoProxy
        return $page.StatusCode -eq 200 -and $page.Content -match '<div id="root"' -and $page.Content -match '/assets/[^" ]+\.js'
    } catch { return $false }
}

function Wait-Prism([Diagnostics.Process]$Process) {
    $deadline = [DateTime]::UtcNow.AddSeconds(110)
    do {
        if ($Process -and $Process.HasExited) { break }
        $status = Get-PrismDatabaseStatus
        if ($status -eq 'ready' -and (Test-PrismFrontend)) { return }
        if ($status -in 'migrationRequired', 'notConfigured') { break }
        Start-Sleep -Seconds 1
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Prism is not ready (database: $($status ?? 'no response'))."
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
    foreach ($base in '.tools', '.local/toolchains') {
        $path = Join-Path $root $base $Portable
        if (Test-Path -LiteralPath $path -PathType Leaf) { return $path }
    }
    return (Get-Command $Name -CommandType Application | Select-Object -First 1).Source
}

function Get-BuildRevision {
    $git = Get-Command git.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if (!$git) { return }
    $revision = & $git.Source rev-parse --verify HEAD 2>$null
    if ($LASTEXITCODE -ne 0) { return }
    $changes = & $git.Source status --porcelain --untracked-files=normal -- src web Directory.Build.props global.json .node-version 2>$null
    if ($LASTEXITCODE -eq 0 -and !$changes) { return $revision }
}

function Get-PrismListeners {
    netstat.exe -ano -p tcp | ForEach-Object {
        if ($_ -match '^\s*TCP\s+\S+:5081\s+\S+:0\s+\S+\s+(\d+)\s*$') { [int]$Matches[1] }
    } | Sort-Object -Unique
}

function Start-Postgres {
    if ($UseRunningPostgres) {
        Write-Host 'Using the existing PostgreSQL endpoint; Prism will verify the configured database.'
        return
    }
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
    $listeners = @(Get-PrismListeners)
    $revision = Get-BuildRevision
    $ready = !$Restart -and (Get-PrismDatabaseStatus) -eq 'ready' -and (Test-PrismFrontend)
    $previous = $null
    if ($listeners.Count -eq 1 -and (Test-Path -LiteralPath $pidPath -PathType Leaf)) {
        $record = Get-Content -LiteralPath $pidPath -Raw | ConvertFrom-Json
        $process = Get-Process -Id $listeners[0]
        if ($record.ProcessId -eq $process.Id -and ([datetimeoffset]$record.Started).UtcDateTime -eq $process.StartTime.ToUniversalTime()) {
            $previous = $process
        }
    }
    if ($ready -and !$previous) {
        Write-Host "Prism is already running outside the starter: $url (build revision not verified)."
        return
    }
    if ($ready -and $revision -and $record.Revision -eq $revision -and
        ($PrismOnly -or $record.Demo -or (Test-Http "$previewUrl/api/health"))) {
        Write-Host "Prism already ready: $url ($($revision.Substring(0, 8)))"
        return
    }
    if ($listeners.Count -and !$previous) {
        throw 'Port 5081 is occupied by a process not started here. Stop it explicitly before starting Prism.'
    }

    $environment = @{}
    $useLegacy = !(Test-Path -LiteralPath $credentialsPath -PathType Leaf) -and
        !$env:ConnectionStrings__DevPrism -and !$profile.ConnectionStrings.DevPrism -and
        (Test-Path -LiteralPath $legacyLauncher -PathType Leaf)
    if (!$useLegacy -and (Test-Path -LiteralPath $credentialsPath -PathType Leaf)) {
        try {
            $environment = & $credentialsPath
            if ($environment -isnot [hashtable]) { throw 'Expected a hashtable.' }
        } catch { throw 'Could not load the private environment from .local/starter.credentials.ps1.' }
    }
    if (!$useLegacy -and !$environment['ConnectionStrings__DevPrism'] -and !$env:ConnectionStrings__DevPrism -and !$profile.ConnectionStrings.DevPrism) {
        throw 'No PostgreSQL connection is configured. See the demo runbook for .local/starter.credentials.ps1 or ConnectionStrings__DevPrism.'
    }
    Set-StarterProcessPaths $root $profile $environment

    $sdk = (Get-Content -LiteralPath (Join-Path $root 'global.json') -Raw | ConvertFrom-Json).sdk.version
    $dotnet = Find-Executable "dotnet-$sdk/dotnet.exe" 'dotnet.exe'
    $node = Find-Executable "node-v$nodeVersion-win-x64/node.exe" 'node.exe'
    if ((& $node --version) -ne "v$nodeVersion") { throw "Node.js $nodeVersion is required (see .node-version)." }
    $env:DOTNET_ROOT = Split-Path -Parent $dotnet
    $env:Path = "$(Split-Path -Parent $node);$env:DOTNET_ROOT;$env:Path"
    if ((& $dotnet --version) -ne $sdk) { throw ".NET SDK $sdk is required (see global.json)." }

    # Publish to a fresh directory before stopping the running instance; Windows locks loaded DLLs.
    $package = 'starter-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff')
    $output = Join-Path $local $package
    $npm = Find-Executable "node-v$nodeVersion-win-x64/npm.cmd" 'npm.cmd'
    $lock = Join-Path $root 'web/package-lock.json'
    $stamp = Join-Path $root 'web/node_modules/.prism-starter-lock'
    $fingerprint = "$nodeVersion/$((Get-FileHash -LiteralPath $lock).Hash)"
    if (!(Test-Path -LiteralPath $stamp) -or (Get-Content -LiteralPath $stamp -Raw).Trim() -ne $fingerprint) {
        Invoke-Step 'Installing frontend dependencies' { & $npm --prefix web ci }
        Set-Content -LiteralPath $stamp -Value $fingerprint
    }
    Invoke-Step 'Checking frontend types' { & $node web/node_modules/typescript/bin/tsc -b web/tsconfig.json }
    Invoke-Step 'Building frontend' { & $node web/node_modules/vite/bin/vite.js build web --config web/vite.config.ts }
    Invoke-Step 'Publishing Prism' { & $dotnet publish src/DevPrism.Api/DevPrism.Api.csproj -c Release -o $output -p:RestoreLockedMode=true }
    if (Test-Path -LiteralPath $profilePath -PathType Leaf) {
        Copy-Item -LiteralPath $profilePath -Destination (Join-Path $output 'appsettings.Production.json')
    }
    $environment['ASPNETCORE_ENVIRONMENT'] = 'Production'
    $environment['DOTNET_ENVIRONMENT'] = 'Production'
    $environment['AppPreview__StartOnStartup'] = if ($PrismOnly) { 'false' } else { 'true' }
    $stdout = Join-Path $local "$package.stdout.log"
    $stderr = Join-Path $local "$package.stderr.log"
    Write-Host "`nStarting Prism (backend + frontend)"
    try {
        if ($useLegacy) {
            $arguments = '-NoProfile -File "' + $legacyLauncher + '" -Publish ' + $package
            if ($previous) { $arguments += " -PreviousProcess $($previous.Id)" }
            $legacy = Start-Process $ps -ArgumentList $arguments -Environment $environment -PassThru -NoNewWindow
            $legacy.WaitForExit()
            if ($legacy.ExitCode -ne 0) { throw 'The private launcher failed.' }
            Wait-Prism
            $process = Get-Process -Id (Get-PrismListeners)
        } else {
            if ($previous -and !$previous.HasExited) {
                $previous.Kill()
                if (!$previous.WaitForExit(5000)) { throw 'The previous Prism process did not stop.' }
            }
            if (@(Get-PrismListeners).Count) { throw 'Port 5081 is still occupied.' }
            $process = Start-Process $dotnet -ArgumentList 'DevPrism.Api.dll' -Environment $environment -WorkingDirectory $output `
                -NoNewWindow -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru
        }
        @{ ProcessId = $process.Id; Started = $process.StartTime.ToUniversalTime().ToString('o');
           Revision = $revision; Demo = !$PrismOnly } | ConvertTo-Json | Set-Content -LiteralPath $pidPath
        Wait-Prism $process
        Write-Host "Prism backend, PostgreSQL and frontend ready: $url"
    } catch { throw "$($_.Exception.Message) See .local/$package.stdout.log and .local/$package.stderr.log." }
}

function Start-Dependencies {
    $podman = Find-StarterTool $root 'podman.exe' ($env:AppPreview__PodmanPath ?? $profile.AppPreview.PodmanPath)
    if (!$podman) { throw 'Podman was not found. Install Podman or restore the workstation profile.' }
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
}

function Start-PenpotMcp {
    $manifest = 'http://localhost:4400/manifest.json'
    if (!(Test-Http $manifest)) {
        $script = Join-Path $PSScriptRoot 'penpot-mcp-local.ps1'
        $node = Find-Executable "node-v$nodeVersion-win-x64/node.exe" 'node.exe'
        if ((& $node --version) -ne "v$nodeVersion") { throw "Node.js $nodeVersion is required (see .node-version)." }
        $nodeDir = Split-Path -Parent $node
        $process = Start-Process $ps -ArgumentList @('-NoProfile', '-File', ('"' + $script + '"')) -WorkingDirectory $root -PassThru -NoNewWindow `
            -Environment @{ Path = "$nodeDir;$env:Path" } `
            -RedirectStandardOutput (Join-Path $local 'starter-penpot-mcp.stdout.log') -RedirectStandardError (Join-Path $local 'starter-penpot-mcp.stderr.log')
        if (!(Wait-Http $manifest 60)) { throw "Plugin manifest not ready (process $($process.Id)). See .local/starter-penpot-mcp.stderr.log." }
    }
    Write-Host 'Penpot MCP manifest ready; canvas operations require the editor plugin session.'
}

$mutex = [System.Threading.Mutex]::new($false, 'Local\DevPrismDemoStarter')
$locked = $false
try {
    try { $locked = $mutex.WaitOne(0) } catch [System.Threading.AbandonedMutexException] { $locked = $true }
    if (!$locked) { throw 'Another Prism starter is already running.' }
    Set-Location -LiteralPath $root
    Write-Host "Prism checkout: $root"
    # Preserve certificate verification for npm, including on workstations with private roots.
    if ($env:NODE_TLS_REJECT_UNAUTHORIZED -eq '0') { Remove-Item Env:NODE_TLS_REJECT_UNAUTHORIZED }
    $env:NODE_USE_SYSTEM_CA = '1'
    New-Item -ItemType Directory -Force -Path $local | Out-Null
    $nodeVersion = (Get-Content -LiteralPath (Join-Path $root '.node-version') -Raw).Trim()
    $profile = if (Test-Path -LiteralPath $profilePath -PathType Leaf) {
        try { Get-Content -LiteralPath $profilePath -Raw | ConvertFrom-Json -ErrorAction Stop }
        catch { throw 'Invalid JSON in .local/starter.settings.json.' }
    }
    Start-Postgres
    if (!$PrismOnly) {
        Invoke-Optional 'Podman / Penpot / Grafana' { Start-Dependencies }
        Invoke-Optional 'Penpot MCP' { Start-PenpotMcp }
    }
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
