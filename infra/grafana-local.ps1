# Spec: Documentation V2.0/11-grafana-local.md. Dedicated Grafana and read-only MCP on loopback.
[CmdletBinding()]
param([ValidateSet('Start', 'Stop', 'Status', 'CopyInitialPassword')][string]$Action = 'Status',
    [string]$PodmanPath = 'podman.exe', [guid]$MonitoringProjectId = [guid]::Empty)

$ErrorActionPreference = 'Stop'
$prefix = 'prism-grafana-local'
$grafana = "$prefix-grafana"
$mcp = "$prefix-mcp"
$loki = "$prefix-loki"
$passwordSecret = "$prefix-initial-admin"
$store = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'DevPrismAi'
$passwordFile = Join-Path $store 'grafana-initial-admin.dpapi'
$connection = @('--connection', 'podman-machine-default')
$grafanaImage = 'docker.io/grafana/grafana:13.4.0'
$mcpImage = 'docker.io/grafana/mcp-grafana:2.7.0'
$lokiImage = 'docker.io/grafana/loki:3.7.11'
$label = "devprism.stack=$prefix"

function Invoke-Podman([string[]]$Arguments) {
    & $PodmanPath @connection @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Podman failed: $($Arguments[0])." }
}

function Write-GrafanaFile([string]$Destination, [string]$Text) {
    $Text | & $PodmanPath @connection exec -i $grafana tee $Destination | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not write $Destination to Grafana." }
}

function Test-OwnedResource([string]$Kind, [string]$Name) {
    & $PodmanPath @connection $Kind exists $Name
    if ($LASTEXITCODE -eq 1) { return $false }
    if ($LASTEXITCODE -ne 0) { throw "Could not check $Kind $Name." }
    $format = if ($Kind -eq 'container') { '{{json .Config.Labels}}' } else { '{{json .Labels}}' }
    $labels = Invoke-Podman @($Kind, 'inspect', '--format', $format, $Name) | ConvertFrom-Json
    if ($labels.'devprism.stack' -ne $prefix) { throw "An unrelated resource uses $Name." }
    return $true
}

if ($Action -eq 'CopyInitialPassword') {
    if (!(Test-Path -LiteralPath $passwordFile -PathType Leaf)) { throw 'No initial Grafana password is stored for this Windows account.' }
    $secure = ConvertTo-SecureString ([IO.File]::ReadAllText($passwordFile))
    try { Set-Clipboard ([Net.NetworkCredential]::new('', $secure).Password) }
    finally { $secure.Dispose() }
    Write-Host 'Initial Grafana password copied to clipboard. Sign in as admin and change it in Grafana.'
    return
}

if ((Invoke-Podman @('info', '--format', '{{.Host.Security.Rootless}}')) -ne 'true') { throw 'The rootless Podman connection is required.' }
if ($Action -eq 'Status') {
    Invoke-Podman @('ps', '-a', '--filter', "label=$label", '--format', '{{.Names}} {{.Status}} {{.Ports}}')
    return
}
if ($Action -eq 'Stop') {
    foreach ($name in @($mcp, $grafana, $loki)) {
        if ((Test-OwnedResource 'container' $name) -and (Invoke-Podman @('inspect', '--format', '{{.State.Running}}', $name)) -eq 'true') {
            Invoke-Podman @('stop', $name) | Out-Null
        }
    }
    return
}

$monitoring = $MonitoringProjectId -ne [guid]::Empty
if (!$monitoring -and (Test-OwnedResource 'container' $mcp)) {
    $savedLabels = Invoke-Podman @('inspect', '--format', '{{json .Config.Labels}}', $mcp) | ConvertFrom-Json
    if ($savedLabels.'devprism.monitoring') {
        $MonitoringProjectId = [guid]::ParseExact($savedLabels.'devprism.monitoring', 'N')
        $monitoring = $true
    }
}
$images = @($grafanaImage, $mcpImage)
if ($monitoring) { $images += $lokiImage }
foreach ($image in $images) {
    & $PodmanPath @connection image exists $image
    if ($LASTEXITCODE -eq 1) { Invoke-Podman @('pull', $image) }
    elseif ($LASTEXITCODE -ne 0) { throw 'Could not check the local images.' }
}
if (!(Test-OwnedResource 'network' $prefix)) { Invoke-Podman @('network', 'create', '--label', $label, $prefix) | Out-Null }
if (!(Test-OwnedResource 'volume' "$prefix-data")) { Invoke-Podman @('volume', 'create', '--label', $label, "$prefix-data") | Out-Null }
if (Test-OwnedResource 'container' $grafana) {
    if ((Invoke-Podman @('inspect', '--format', '{{.State.Running}}', $grafana)) -ne 'true') { Invoke-Podman @('start', $grafana) | Out-Null }
} else {
    # Keep the bootstrap password out of command arguments, logs and checked-in files. Grafana applies it only to a new DB.
    & $PodmanPath @connection secret exists $passwordSecret
    if ($LASTEXITCODE -eq 1) {
        if (!(Test-Path -LiteralPath $passwordFile)) {
            $bytes = New-Object byte[] 32
            $random = [Security.Cryptography.RandomNumberGenerator]::Create()
            try { $random.GetBytes($bytes); $secure = ConvertTo-SecureString ([Convert]::ToBase64String($bytes)) -AsPlainText -Force }
            finally { $random.Dispose(); [Array]::Clear($bytes, 0, $bytes.Length) }
            try {
                [IO.Directory]::CreateDirectory($store) | Out-Null
                [IO.File]::WriteAllText($passwordFile, (ConvertFrom-SecureString $secure))
            } finally { $secure.Dispose() }
        }
        $secure = ConvertTo-SecureString ([IO.File]::ReadAllText($passwordFile))
        try {
            # Write without Windows CRLF: Grafana's __FILE loader would retain the carriage return.
            $process = New-Object Diagnostics.Process
            $process.StartInfo.FileName = (Get-Command $PodmanPath -CommandType Application).Source
            $process.StartInfo.Arguments = "--connection podman-machine-default secret create --label $label $passwordSecret -"
            $process.StartInfo.UseShellExecute = $false
            $process.StartInfo.RedirectStandardInput = $true
            $process.StartInfo.RedirectStandardOutput = $true
            try {
                $null = $process.Start()
                $inputBytes = [Text.Encoding]::ASCII.GetBytes([Net.NetworkCredential]::new('', $secure).Password)
                try { $process.StandardInput.BaseStream.Write($inputBytes, 0, $inputBytes.Length) }
                finally { [Array]::Clear($inputBytes, 0, $inputBytes.Length); $process.StandardInput.BaseStream.Close() }
                $null = $process.StandardOutput.ReadToEnd()
                $process.WaitForExit()
                if ($process.ExitCode -ne 0) { throw 'Could not create the Grafana bootstrap secret.' }
            } finally { $process.Dispose() }
        } finally { $secure.Dispose() }
    } elseif ($LASTEXITCODE -ne 0) { throw 'Could not check the Grafana bootstrap secret.' }
    else {
        $labels = Invoke-Podman @('secret', 'inspect', '--format', '{{json .Spec.Labels}}', $passwordSecret) | ConvertFrom-Json
        if ($labels.'devprism.stack' -ne $prefix) { throw 'An unrelated Podman secret uses the Grafana bootstrap name.' }
    }
    Invoke-Podman @('run', '--detach', '--pull=never', '--http-proxy=false', '--label', $label, '--name', $grafana,
        '--network', $prefix, '--network-alias', 'grafana', '--publish', '127.0.0.1:3000:3000', '--volume', "${prefix}-data:/var/lib/grafana",
        '--secret', "$passwordSecret,target=grafana-admin", '--env', 'GF_SECURITY_ADMIN_PASSWORD__FILE=/run/secrets/grafana-admin',
        '--env', 'GF_SERVER_ROOT_URL=http://127.0.0.1:3000/', '--env', 'GF_USERS_ALLOW_SIGN_UP=false',
        '--env', 'GF_AUTH_ANONYMOUS_ENABLED=false', '--env', 'GF_ANALYTICS_REPORTING_ENABLED=false',
        '--env', 'GF_ANALYTICS_CHECK_FOR_UPDATES=false', '--env', 'GF_ANALYTICS_CHECK_FOR_PLUGIN_UPDATES=false', $grafanaImage) | Out-Null
}
if ($monitoring) {
    $project = $MonitoringProjectId.ToString('N')
    $uid = "prism-$project"
    if (!(Test-OwnedResource 'volume' "$prefix-logs")) { Invoke-Podman @('volume', 'create', '--label', $label, "$prefix-logs") | Out-Null }
    if (!(Test-OwnedResource 'container' $loki)) {
        $context = Join-Path ([IO.Path]::GetTempPath()) ("prism-loki-" + [guid]::NewGuid().ToString('N'))
        $null = New-Item -ItemType Directory -Path $context
        try {
            Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'monitoring-loki.yaml') -Destination $context
            [IO.File]::WriteAllText((Join-Path $context 'Containerfile'), "FROM $lokiImage`nCOPY monitoring-loki.yaml /prism-config.yaml`n")
            Invoke-Podman @('build', '--pull=never', '--network=none', '--tag', 'localhost/prism-monitoring-loki:3.7.11', $context) | Out-Null
        } finally {
            Remove-Item -LiteralPath (Join-Path $context 'Containerfile'), (Join-Path $context 'monitoring-loki.yaml') -ErrorAction SilentlyContinue
            Remove-Item -LiteralPath $context
        }
        Invoke-Podman @('create', '--pull=never', '--http-proxy=false', '--label', $label, '--name', $loki,
            '--network', $prefix, '--network-alias', 'prism-loki', '--publish', '127.0.0.1:3100:3100',
            '--volume', "${prefix}-logs:/loki:U", 'localhost/prism-monitoring-loki:3.7.11', '-config.file=/prism-config.yaml') | Out-Null
    }
    if ((Invoke-Podman @('inspect', '--format', '{{.State.Running}}', $loki)) -ne 'true') {
        Invoke-Podman @('start', $loki) | Out-Null
    }

        $files = @{
            'source.yaml' = @"
apiVersion: 1
datasources:
  - name: DishRating monitoring ($project)
    uid: $uid
    type: loki
    orgId: 1
    access: proxy
    url: http://prism-loki:3100
    editable: false
"@
            'provider.yaml' = @"
apiVersion: 1
providers:
  - name: $uid
    orgId: 1
    folder: Prism Monitoring
    type: file
    disableDeletion: true
    allowUiUpdates: false
    options:
      path: /var/lib/grafana/$uid
"@
            'dashboard.json' = (@{ uid=$uid; title='DishRating Monitoring'; tags=@('prism','dishrating'); schemaVersion=40; editable=$false;
                refresh='10s'; time=@{from='now-30m';to='now'}; panels=@(@{ id=1; type='logs'; title='DishRating demo errors';
                    gridPos=@{x=0;y=0;w=24;h=16}; datasource=@{uid=$uid;type='loki'}; targets=@(@{refId='A';expr=('{project="'+$project+'",app="dishrating",level="error"}');queryType='range'});
                    options=@{showTime=$true;sortOrder='Descending';wrapLogMessage=$true} }) } | ConvertTo-Json -Depth 12)
        }
        Invoke-Podman @('exec', $grafana, 'mkdir', '-p', "/var/lib/grafana/$uid") | Out-Null
        $destinations = @{ 'source.yaml'="/etc/grafana/provisioning/datasources/$uid.yaml";
            'provider.yaml'="/etc/grafana/provisioning/dashboards/$uid.yaml"; 'dashboard.json'="/var/lib/grafana/$uid/dashboard.json" }
        $changed = $false
        foreach ($key in $files.Keys) {
            $dest = $destinations[$key]
            $remoteText = & $PodmanPath @connection exec $grafana sh -c 'if test -f $1; then cat $1; fi' sh $dest
            if ($LASTEXITCODE -eq 0 -and ($remoteText -join "`n").Trim() -eq $files[$key].Replace("`r`n", "`n").Trim()) { continue }
            Write-GrafanaFile $dest $files[$key]
            $changed = $true
        }
        if ($changed) { Invoke-Podman @('restart', $grafana) | Out-Null }
    if (Test-OwnedResource 'container' $mcp) {
        $current = Invoke-Podman @('inspect', '--format', '{{json .Config.Labels}}', $mcp) | ConvertFrom-Json
        if ($current.'devprism.monitoring' -ne $project -or $current.'devprism.monitoring-config' -ne '2') {
            Invoke-Podman @('rm', '--force', $mcp) | Out-Null
        }
    }
}
if (Test-OwnedResource 'container' $mcp) {
    if ((Invoke-Podman @('inspect', '--format', '{{.State.Running}}', $mcp)) -ne 'true') { Invoke-Podman @('start', $mcp) | Out-Null }
} else {
    $toolOptions = @('--enabled-tools', 'search,dashboard', '--disable-query')
    $labels = @()
    if ($monitoring) {
        $labels = @('--label', "devprism.monitoring=$project", '--label', 'devprism.monitoring-config=2')
        # LogQL raw strings avoid Windows native argument handling of embedded double quotes.
        $toolOptions = @('--enabled-tools', 'search,dashboard,loki', '--disable-api', '--max-loki-log-limit', '10',
            '--loki-guardrail-max-range', '1h', '--loki-guardrail-mode', 'enforce', '--loki-guardrail-max-bytes', '5242880',
            '--loki-enforced-matchers', ('project=`'+$project+'`,app=`dishrating`'))
    }
    Invoke-Podman (@('run', '--detach', '--pull=never', '--http-proxy=false', '--label', $label, '--name', $mcp) + $labels + @(
        '--network', $prefix, '--publish', '127.0.0.1:8000:8000', '--env', 'GRAFANA_URL=http://grafana:3000', $mcpImage,
        '--transport', 'streamable-http', '--address', '0.0.0.0:8000', '--allowed-hosts', '127.0.0.1:8000,localhost:8000',
        '--require-user-credentials', '--disable-write', '--grafana-timeout', '5s', '--usage-stats=disabled') + $toolOptions) | Out-Null
}

$checks = @('http://127.0.0.1:3000/api/health', 'http://127.0.0.1:8000/healthz')
if ($monitoring) { $checks += 'http://127.0.0.1:3100/ready' }
foreach ($check in $checks) {
    $healthy = $false
    for ($attempt = 0; $attempt -lt 60 -and !$healthy; $attempt++) {
        try { $healthy = (Invoke-WebRequest $check -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200 }
        catch { Start-Sleep -Milliseconds 500 }
    }
    if (!$healthy) { throw "Health check did not pass: $check" }
}
Write-Host 'Grafana: http://127.0.0.1:3000/ | MCP: http://127.0.0.1:8000/mcp'
