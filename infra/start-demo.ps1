#Requires -Version 7.4
# Documentation V2.0/08-demo-local.md — one-command startup on a provisioned Windows workstation.
[CmdletBinding()]
param([switch]$Restart, [switch]$PrismOnly, [switch]$NoBrowser, [switch]$UseRunningPostgres, [switch]$Stop)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'starter-paths.ps1')
$local = Join-Path $root '.local'
$legacyLauncher = Join-Path $local 'start-bootstrap-preview.ps1'
$profilePath = Join-Path $local 'starter.settings.json'
$credentialsPath = Join-Path $local 'starter.credentials.ps1'
$pidPath = Join-Path $local 'starter-process.json'
$mcpPidPath = Join-Path $local 'starter-penpot-mcp-process.json'
$pluginPidPath = Join-Path $local 'starter-penpot-plugin-process.json'
$postgresPidPath = Join-Path $local 'starter-postgres-service.json'
$ps = Join-Path $PSHOME 'pwsh.exe'
$url = 'https://localhost:5081'
$previewUrl = 'http://127.0.0.1:5181'
$warnings = [System.Collections.Generic.List[string]]::new()
$logName = if ($Stop) { 'stopper.log' } else { 'starter.log' }
$runLog = Join-Path $local $logName
$logReady = $false
$stepNumber = 0

function Write-Status([string]$Message, [ConsoleColor]$Color = 'Green') {
    $script:stepNumber++
    $line = "$script:stepNumber. $Message"
    Write-Host $line -ForegroundColor $Color
    if ($logReady) { Add-Content -LiteralPath $runLog -Value $line }
}

function Invoke-Step([string]$Name, [scriptblock]$Action) {
    Add-Content -LiteralPath $runLog -Value "`n[$Name]"
    $PSNativeCommandUseErrorActionPreference = $false
    & $Action *>> $runLog
    if ($LASTEXITCODE -ne 0) { throw "$Name (cod $LASTEXITCODE)." }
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
        Add-Content -LiteralPath $runLog -Value "[$Name] $($_.Exception.Message)"
        $result = if ($Stop) { 'oprire incompletă' } else { 'indisponibil' }
        Write-Status "${Name}: $result." Yellow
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

function Save-ProcessReceipt([string]$Path, [Diagnostics.Process]$Process, [hashtable]$Record = @{}) {
    $Record.ProcessId = $Process.Id
    $Record.Started = $Process.StartTime.ToUniversalTime().ToString('o')
    $Record | ConvertTo-Json | Set-Content -LiteralPath $Path
}

function Stop-RecordedProcess([string]$Path) {
    $process = Get-StarterRecordedProcess $Path
    if ($process -and !$process.HasExited) {
        $process.Kill($true)
        if (!$process.WaitForExit(10000)) { throw "Process $($process.Id) is still running." }
    }
    if (Test-Path -LiteralPath $Path) { Remove-Item -LiteralPath $Path }
}

function Start-Postgres {
    if ($UseRunningPostgres) {
        Write-Status 'PostgreSQL: conexiunea va fi verificată de Prism.' Cyan
        return
    }
    $name = $profile.Starter.PostgresService
    if ([string]::IsNullOrWhiteSpace($name)) {
        Write-Status 'PostgreSQL: conexiunea va fi verificată de Prism.' Cyan
        return
    }
    if (Test-StarterPostgresEndpoint $profile.Starter 2>> $runLog) {
        Write-Status 'PostgreSQL: deja pornit.' Cyan
        return
    }
    $service = Get-Service -Name $name
    $startedHere = $false
    if ($service.Status -eq 'Stopped') {
        try {
            Start-Service -InputObject $service 3>> $runLog
            $startedHere = $true
        }
        catch {
            if (Test-StarterPostgresEndpoint $profile.Starter 2>> $runLog) {
                Write-Status 'PostgreSQL: deja pornit.' Cyan
                return
            }
            throw "PostgreSQL: Windows nu a putut porni serviciul '$name': $($_.Exception.GetBaseException().Message)"
        }
    }
    $service.WaitForStatus('Running', [TimeSpan]::FromSeconds(20))
    if ($startedHere) {
        $serviceProcess = Get-CimInstance Win32_Service | Where-Object Name -eq $name
        if ($serviceProcess.ProcessId -gt 0) {
            Save-ProcessReceipt $postgresPidPath (Get-Process -Id $serviceProcess.ProcessId) @{ Service = $name }
        }
    }
    if ($startedHere) { Write-Status 'PostgreSQL: pornit.' }
    else { Write-Status 'PostgreSQL: deja pornit.' Cyan }
}

function Start-Prism {
    $listeners = @(Get-PrismListeners)
    $revision = Get-BuildRevision
    $ready = !$Restart -and (Get-PrismDatabaseStatus) -eq 'ready' -and (Test-PrismFrontend)
    $previous = $null
    if ($listeners.Count -eq 1 -and (Test-Path -LiteralPath $pidPath -PathType Leaf)) {
        $record = Get-Content -LiteralPath $pidPath -Raw | ConvertFrom-Json
        $process = Get-StarterRecordedProcess $pidPath
        if ($process.Id -eq $listeners[0]) { $previous = $process }
    }
    if ($ready -and !$previous) {
        Write-Status "Prism: deja pornit separat — $url/projects" Cyan
        return
    }
    if ($ready -and $revision -and $record.Revision -eq $revision -and
        ($PrismOnly -or $record.Demo -or (Test-Http "$previewUrl/api/health"))) {
        Write-Status "Prism: deja pornit — $url/projects" Cyan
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
    if ((& $node --version 2>> $runLog) -ne "v$nodeVersion") { throw "Node.js $nodeVersion este necesar (vezi .node-version)." }
    $env:DOTNET_ROOT = Split-Path -Parent $dotnet
    $env:Path = "$(Split-Path -Parent $node);$env:DOTNET_ROOT;$env:Path"
    if ((& $dotnet --version 2>> $runLog) -ne $sdk) { throw ".NET SDK $sdk este necesar (vezi global.json)." }

    # Publish to a fresh directory before stopping the running instance; Windows locks loaded DLLs.
    $package = 'starter-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff')
    $output = Join-Path $local $package
    $npm = Find-Executable "node-v$nodeVersion-win-x64/npm.cmd" 'npm.cmd'
    $lock = Join-Path $root 'web/package-lock.json'
    $stamp = Join-Path $root 'web/node_modules/.prism-starter-lock'
    $fingerprint = "$nodeVersion/$((Get-FileHash -LiteralPath $lock).Hash)"
    if (!(Test-Path -LiteralPath $stamp) -or (Get-Content -LiteralPath $stamp -Raw).Trim() -ne $fingerprint) {
        Invoke-Step 'Instalare dependențe frontend' { & $npm --prefix web ci }
        Set-Content -LiteralPath $stamp -Value $fingerprint
    }
    Invoke-Step 'Verificare tipuri frontend' { & $node web/node_modules/typescript/bin/tsc -b web/tsconfig.json }
    Invoke-Step 'Compilare frontend' { & $node web/node_modules/vite/bin/vite.js build web --config web/vite.config.ts }
    Invoke-Step 'Publicare Prism' { & $dotnet publish src/DevPrism.Api/DevPrism.Api.csproj -c Release -o $output -p:RestoreLockedMode=true }
    if (Test-Path -LiteralPath $profilePath -PathType Leaf) {
        Copy-Item -LiteralPath $profilePath -Destination (Join-Path $output 'appsettings.Production.json')
    }
    $environment['ASPNETCORE_ENVIRONMENT'] = 'Production'
    $environment['DOTNET_ENVIRONMENT'] = 'Production'
    $environment['AppPreview__StartOnStartup'] = if ($PrismOnly) { 'false' } else { 'true' }
    $stdout = Join-Path $local "$package.stdout.log"
    $stderr = Join-Path $local "$package.stderr.log"
    try {
        if ($useLegacy) {
            $arguments = '-NoProfile -File "' + $legacyLauncher + '" -Publish ' + $package
            if ($previous) { $arguments += " -PreviousProcess $($previous.Id)" }
            $legacy = Start-Process $ps -ArgumentList $arguments -Environment $environment -PassThru -NoNewWindow `
                -RedirectStandardOutput (Join-Path $local 'starter-launcher.stdout.log') `
                -RedirectStandardError (Join-Path $local 'starter-launcher.stderr.log')
            $legacy.WaitForExit()
            if ($legacy.ExitCode -ne 0) { throw 'Lansatorul local a eșuat. Detalii: .local/starter-launcher.stderr.log.' }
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
        Save-ProcessReceipt $pidPath $process @{ Revision = $revision; Demo = !$PrismOnly }
        Wait-Prism $process
        Write-Status "Prism: pornit — $url/projects"
    } catch {
        Add-Content -LiteralPath $runLog -Value "[Prism] $($_.Exception.Message) — .local/$package.stdout.log; .local/$package.stderr.log"
        throw 'Prism: API-ul și frontendul nu sunt disponibile.'
    }
}

function Start-Dependencies {
    $podman = Find-StarterTool $root 'podman.exe' ($env:AppPreview__PodmanPath ?? $profile.AppPreview.PodmanPath)
    if (!$podman) { throw 'Podman was not found. Install Podman or restore the workstation profile.' }
    $state = & $podman machine inspect --format '{{.State}}' podman-machine-default 2>> $runLog
    if ($LASTEXITCODE -ne 0) { throw 'Set up the podman-machine-default machine first.' }
    if ($state -eq 'stopped') { Invoke-Step 'Starting Podman' { & $podman machine start podman-machine-default } }
    if ((& $podman --connection podman-machine-default info --format '{{.Host.Security.Rootless}}' 2>> $runLog) -ne 'true') { throw 'Conexiunea Podman nu este disponibilă.' }
    if ($state -eq 'stopped') { Write-Status 'Podman: pornit.' }
    else { Write-Status 'Podman: deja pornit.' Cyan }

    Invoke-Optional 'Penpot' {
        $api = 'http://127.0.0.1:9001/api/rpc/command/get-profile'
        if (!(Test-Http $api POST)) {
            Invoke-Step 'Starting Penpot' { & $ps -NoProfile -File (Join-Path $PSScriptRoot 'penpot-local.ps1') -Action Start -PodmanPath $podman }
            if (!(Wait-Http $api 45 POST)) { throw 'The local API did not become ready on port 9001.' }
            Write-Status 'Penpot: pornit — http://127.0.0.1:9001/'
        } else { Write-Status 'Penpot: deja pornit — http://127.0.0.1:9001/' Cyan }
    }
    Invoke-Optional 'Grafana și Grafana MCP' {
        $monitoringId = [guid]::Empty
        if ($profile.Monitoring.ProjectId) { $monitoringId = [guid]$profile.Monitoring.ProjectId }
        $grafana = 'http://127.0.0.1:3000/api/health'
        $mcp = 'http://127.0.0.1:8000/healthz'
        $loki = 'http://127.0.0.1:3100/ready'
        $grafanaReady = Test-Http $grafana
        $mcpReady = Test-Http $mcp
        $lokiReady = Test-Http $loki
        if (!$grafanaReady -or !$mcpReady -or ($monitoringId -ne [guid]::Empty -and !$lokiReady)) {
            Invoke-Step 'Starting Grafana services' { & $ps -NoProfile -File (Join-Path $PSScriptRoot 'grafana-local.ps1') -Action Start -PodmanPath $podman -MonitoringProjectId $monitoringId }
        }
        if (!(Wait-Http $grafana 30) -or !(Wait-Http $mcp 30)) {
            throw 'One or more health endpoints did not become ready.'
        }
        if ($grafanaReady -and $mcpReady) { Write-Status 'Grafana și Grafana MCP: deja pornite.' Cyan }
        else { Write-Status 'Grafana și Grafana MCP: disponibile.' }
        Invoke-Optional 'Loki' {
            if ($monitoringId -ne [guid]::Empty) {
                if (!(Wait-Http $loki 35)) { throw 'Loki did not become ready.' }
            } elseif (!(Test-Http $loki)) { throw 'Loki needs Monitoring:ProjectId in .local/starter.settings.json.' }
            if ($lokiReady) { Write-Status 'Loki: deja pornit.' Cyan }
            else { Write-Status 'Loki: pornit.' }
        }
    }
}

function Start-PenpotMcp {
    $manifest = 'http://localhost:4400/manifest.json'
    if ((Test-Http $manifest) -and (Test-PenpotMcpListener)) {
        Write-Status 'Penpot MCP: deja pornit.' Cyan
        return
    } else {
        $node = Find-Executable "node-v$nodeVersion-win-x64/node.exe" 'node.exe'
        if ((& $node --version 2>> $runLog) -ne "v$nodeVersion") { throw "Node.js $nodeVersion is required (see .node-version)." }
        Invoke-Step 'Preparing Penpot MCP' { & $ps -NoProfile -File (Join-Path $PSScriptRoot 'penpot-mcp-local.ps1') -PrepareOnly }
        $package = Join-Path $local 'penpot-mcp/2.20.0/packages'
        # Launch the two long-running processes directly instead of via npm/pnpm CMD wrappers.
        if (!(Test-PenpotMcpListener)) {
            Stop-RecordedProcess $mcpPidPath
            $environment = @{
                PENPOT_MCP_SERVER_HOST = 'localhost'; PENPOT_MCP_SERVER_PORT = '4401'; PENPOT_MCP_WEBSOCKET_PORT = '4402';
                PENPOT_MCP_ALLOWED_HOSTS = 'localhost,127.0.0.1,[::1]'; PENPOT_MCP_REMOTE_MODE = 'true';
                PENPOT_MCP_REPL_ENABLE = 'false'; PENPOT_MCP_DEVENV = 'false'; PENPOT_MCP_LOG_LEVEL = 'info'; XDG_CACHE_HOME = $local
            }
            $process = Start-Process $node -ArgumentList 'dist/index.js' -WorkingDirectory (Join-Path $package 'server') `
                -Environment $environment -NoNewWindow -PassThru -RedirectStandardOutput (Join-Path $local 'starter-penpot-mcp.stdout.log') `
                -RedirectStandardError (Join-Path $local 'starter-penpot-mcp.stderr.log')
            Save-ProcessReceipt $mcpPidPath $process
        }
        if (!(Test-Http $manifest)) {
            Stop-RecordedProcess $pluginPidPath
            $process = Start-Process $node -ArgumentList 'node_modules/vite/bin/vite.js preview --host localhost --port 4400 --strictPort' `
                -WorkingDirectory (Join-Path $package 'plugin') -NoNewWindow -PassThru `
                -RedirectStandardOutput (Join-Path $local 'starter-penpot-plugin.stdout.log') -RedirectStandardError (Join-Path $local 'starter-penpot-plugin.stderr.log')
            Save-ProcessReceipt $pluginPidPath $process
        }
        if (!(Wait-Http $manifest 20)) { throw 'Plugin manifest not ready. See .local/starter-penpot-plugin.stderr.log.' }
        $deadline = [DateTime]::UtcNow.AddSeconds(15)
        while (!(Test-PenpotMcpListener)) {
            if ([DateTime]::UtcNow -ge $deadline) { throw 'MCP server not ready. See .local/starter-penpot-mcp.stderr.log.' }
            Start-Sleep -Milliseconds 300
        }
    }
    Write-Status 'Penpot MCP: pornit.'
}

function Test-PenpotMcpListener {
    try {
        $response = Invoke-WebRequest 'http://localhost:4401/mcp' -NoProxy -TimeoutSec 3 -SkipHttpErrorCheck
        return $response.StatusCode -in 200, 405
    } catch { return $false }
}

function Stop-Demo {
    Invoke-Optional 'Prism' {
        Stop-RecordedProcess $pidPath
        if (@(Get-PrismListeners).Count) { throw 'Port 5081 is still in use by a process that stopper did not start.' }
        Write-Status 'Prism: oprit.'
    }
    if (!$PrismOnly) {
        Invoke-Optional 'Penpot MCP' {
            Stop-RecordedProcess $pluginPidPath
            Stop-RecordedProcess $mcpPidPath
            if ((Test-Http 'http://localhost:4400/manifest.json') -or (Test-PenpotMcpListener)) {
                throw 'A Penpot MCP component started separately is still running.'
            }
            Write-Status 'Penpot MCP: oprit.'
        }
        Invoke-Optional 'Containere demo' {
            $podman = Find-StarterTool $root 'podman.exe' ($env:AppPreview__PodmanPath ?? $profile.AppPreview.PodmanPath)
            if (!$podman) { throw 'Podman was not found.' }
            $state = & $podman machine inspect --format '{{.State}}' podman-machine-default 2>> $runLog
            if ($LASTEXITCODE -ne 0) { throw 'Could not check the Podman machine.' }
            if ($state -eq 'stopped') { Write-Status 'Containere demo: deja oprite.' Cyan; return }
            Invoke-Optional 'Preview DishRating' {
                $project = [guid]::Empty
                if (![guid]::TryParse(($env:AppPreview__ProjectId ?? $profile.AppPreview.ProjectId), [ref]$project)) {
                    Write-Status 'Preview DishRating: neconfigurat.' Cyan
                    return
                }
                $name = 'prism-dishrating-' + $project.ToString('N')
                foreach ($preview in $name, "$name-review") {
                    $pods = & $podman --connection podman-machine-default pod ps --filter "name=^$preview$" `
                        --filter "label=devprism.app-preview=$preview" --format '{{.Id}}' 2>> $runLog
                    if ($LASTEXITCODE -ne 0) { throw "Could not inspect preview $preview." }
                    foreach ($id in $pods) { Invoke-Step "Stopping $preview" { & $podman --connection podman-machine-default pod stop $id } }
                }
                Write-Status 'Preview DishRating: oprit.'
            }
            Invoke-Optional 'Penpot' {
                Invoke-Step 'Stopping Penpot' { & $ps -NoProfile -File (Join-Path $PSScriptRoot 'penpot-local.ps1') -Action Stop -PodmanPath $podman }
                Write-Status 'Penpot: oprit.'
            }
            Invoke-Optional 'Grafana, Grafana MCP și Loki' {
                Invoke-Step 'Stopping Grafana services' { & $ps -NoProfile -File (Join-Path $PSScriptRoot 'grafana-local.ps1') -Action Stop -PodmanPath $podman }
                Write-Status 'Grafana, Grafana MCP și Loki: oprite.'
            }
        }
    }
    Invoke-Optional 'PostgreSQL' {
        $process = Get-StarterRecordedProcess $postgresPidPath
        if (!$process) { Write-Status 'PostgreSQL: lăsat în starea existentă.' Cyan; return }
        $record = Get-Content -LiteralPath $postgresPidPath -Raw | ConvertFrom-Json
        $service = Get-CimInstance Win32_Service | Where-Object Name -eq $record.Service
        if ($service.ProcessId -ne $process.Id) { throw 'The running service does not match the starter receipt.' }
        Stop-Service -Name $record.Service 3>> $runLog
        (Get-Service -Name $record.Service).WaitForStatus('Stopped', [TimeSpan]::FromSeconds(20))
        Remove-Item -LiteralPath $postgresPidPath
        Write-Status 'PostgreSQL: oprit.'
    }
}

$mutex = [System.Threading.Mutex]::new($false, 'Local\DevPrismDemoStarter')
$locked = $false
try {
    try { $locked = $mutex.WaitOne(0) } catch [System.Threading.AbandonedMutexException] { $locked = $true }
    if (!$locked) { throw 'Un alt starter sau stopper rulează deja.' }
    Set-Location -LiteralPath $root
    # Preserve certificate verification for npm, including on workstations with private roots.
    if ($env:NODE_TLS_REJECT_UNAUTHORIZED -eq '0') { Remove-Item Env:NODE_TLS_REJECT_UNAUTHORIZED }
    $env:NODE_USE_SYSTEM_CA = '1'
    New-Item -ItemType Directory -Force -Path $local | Out-Null
    Set-Content -LiteralPath $runLog -Value "$(Get-Date -Format o) — $root"
    $logReady = $true
    $ProgressPreference = 'SilentlyContinue'
    $nodeVersion = (Get-Content -LiteralPath (Join-Path $root '.node-version') -Raw).Trim()
    $profile = if (Test-Path -LiteralPath $profilePath -PathType Leaf) {
        try { Get-Content -LiteralPath $profilePath -Raw | ConvertFrom-Json -ErrorAction Stop }
        catch { throw 'Configurație JSON invalidă în .local/starter.settings.json.' }
    }
    if ($Stop) {
        Stop-Demo
        if ($warnings.Count) { Write-Host "Detalii: .local/$logName" -ForegroundColor DarkGray; exit 2 }
        exit 0
    }
    Start-Postgres
    if (!$PrismOnly) {
        Invoke-Optional 'Podman' { Start-Dependencies }
        Invoke-Optional 'Penpot MCP' { Start-PenpotMcp }
    }
    Start-Prism
    if (!$NoBrowser) { Invoke-Optional 'Browser' { Start-Process "$url/projects" } }
    if (!$PrismOnly) {
        Invoke-Optional 'Preview DishRating' {
            if (!(Wait-Http "$previewUrl/api/health" 200) -or !(Test-Http "$previewUrl/")) {
                throw 'Preview not ready. Check App preview in Prism and the startup log; a running older Prism may need starter.bat -Restart.'
            }
            Write-Status "Preview DishRating: disponibil — $previewUrl/"
        }
    }
    if ($warnings.Count) { Write-Host "Detalii: .local/$logName" -ForegroundColor DarkGray; exit 2 }
} catch {
    Write-Status (($_.Exception.Message -split '\r?\n', 2)[0]) Red
    if ($logReady) {
        Add-Content -LiteralPath $runLog -Value "[Eroare] $($_.Exception.Message)"
        Write-Host "Detalii: .local/$logName" -ForegroundColor DarkGray
    }
    exit 1
} finally {
    if ($locked) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
