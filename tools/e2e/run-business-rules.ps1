# Runs integration tests using a disposable source copy, PostgreSQL and synthetic providers.
#Requires -Version 7.4
[CmdletBinding()]
param([switch]$ManagedDelivery, [switch]$TrackerOnly, [switch]$PenpotJourney, [string]$PostgresBin = 'C:/Program Files/PostgreSQL/17/bin',
    [ValidateRange(1024, 65535)][int]$ManagedAppPort = 5082, [ValidateRange(1024, 65535)][int]$ManagedDbPort = 55440)
$ErrorActionPreference = 'Stop'
if ($PenpotJourney -and $TrackerOnly) { throw '-PenpotJourney cannot run with -TrackerOnly.' }
if ($PenpotJourney) { $ManagedDelivery = $true }
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
Set-Location $root
function Portable($path, $name) {
    foreach ($base in '.tools', '.local/toolchains') {
        $file = Join-Path $root $base $path
        if (Test-Path -LiteralPath $file -PathType Leaf) { return $file }
    }
    (Get-Command $name -CommandType Application | Select-Object -First 1).Source
}
function Checked { if ($LASTEXITCODE -ne 0) { throw "Fixture command failed: $LASTEXITCODE" } }
function Replace-Text($file, $find, $replacement) {
    $text = [IO.File]::ReadAllText($file)
    if (!$text.Contains($find)) { throw "Fixture anchor not found: $file" }
    [IO.File]::WriteAllText($file, $text.Replace($find, $replacement))
}
$sdk = (Get-Content global.json -Raw | ConvertFrom-Json).sdk.version
$version = (Get-Content .node-version -Raw).Trim()
$dotnet = Portable "dotnet-$sdk/dotnet.exe" 'dotnet.exe'
$node = Portable "node-v$version-win-x64/node.exe" 'node.exe'
$env:DOTNET_ROOT = Split-Path -Parent $dotnet
$env:Path = "$(Split-Path -Parent $node);$env:DOTNET_ROOT;$env:Path"
Remove-Item Env:NODE_TLS_REJECT_UNAUTHORIZED -ErrorAction SilentlyContinue
$env:NODE_USE_SYSTEM_CA = '1'
$mode = if ($TrackerOnly) { 'tracker-sync' } elseif ($ManagedDelivery) { 'managed-delivery' } else { 'business-rules' }
$scope = Join-Path $root ('.local/' + $mode + '-' + [guid]::NewGuid().ToString('N').Substring(0, 9))
$source = Join-Path $scope 'source'
$package = Join-Path $scope 'package'
$podman = if (!$TrackerOnly) { (Get-Command podman.exe -CommandType Application).Source }
$dbPort = if ($TrackerOnly) { 55448 } elseif ($ManagedDelivery) { $ManagedDbPort } else { 55440 }
$appPort = if ($ManagedDelivery -and !$TrackerOnly) { $ManagedAppPort } else { 5082 }
$env:PRISM_MANAGED_ORIGIN = "https://localhost:$appPort"
$container = Split-Path -Leaf $scope
$connection = @('--connection', 'podman-machine-default')
$image = 'docker.io/library/postgres:17.9'
$app = $null
$started = $false
$nativeDb = $false
$data = Join-Path $scope 'postgres'
try {
    if (Get-NetTCPConnection -State Listen -LocalPort $appPort,$dbPort -ErrorAction SilentlyContinue) { throw "Ports $appPort and $dbPort must be free." }
    if (!$TrackerOnly) {
        if ((& $podman @connection info --format '{{.Host.Security.Rootless}}') -ne 'true') { throw 'Start the rootless Podman machine first.' }
        & $podman @connection image exists $image; Checked
    }
    & $node web/node_modules/typescript/bin/tsc -b web/tsconfig.json
    Checked
    & $node web/node_modules/vite/bin/vite.js build web --config web/vite.config.ts
    Checked
    New-Item -ItemType Directory -Force -Path $source | Out-Null
    robocopy (Join-Path $root 'src') (Join-Path $source 'src') /E /XD bin obj /NFL /NDL /NJH /NJS /NP
    if ($LASTEXITCODE -ge 8) { throw 'Could not copy the disposable source.' }
    Copy-Item global.json,Directory.Build.props $source
    $web = Join-Path $source 'web/dist'
    New-Item -ItemType Directory -Path $web -Force | Out-Null
    Copy-Item 'web/dist/*' $web -Recurse
    Get-ChildItem (Join-Path $web 'assets') -Filter 'index-*.js' | ForEach-Object {
        Replace-Text $_.FullName 'https://localhost:5081' $env:PRISM_MANAGED_ORIGIN
    }
    $api = Join-Path $source 'src/DevPrism.Api'
    if ($PenpotJourney) {
        Replace-Text (Join-Path $api 'Mcp/PenpotLocalSession.cs') 'Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)' 'Environment.GetEnvironmentVariable("PRISM_RULE_STORAGE")!'
        $env:PRISM_MANAGED_PENPOT = '1'
    }
    Copy-Item 'tools/e2e/fixtures/CumulativeModel.cs' $api
    Replace-Text (Join-Path $api 'Local/LocalWorkspace.cs') '5081' $appPort
    Replace-Text (Join-Path $api 'Program.cs') 'builder.Services.AddSingleton<IbmProfiles>();' 'builder.Services.AddSingleton(_ => CumulativeModel.Profile(Environment.GetEnvironmentVariable("PRISM_RULE_STORAGE")!));'
    if ($ManagedDelivery -or $TrackerOnly) {
        Copy-Item 'tools/e2e/fixtures/ManagedDeliveryModel.cs','tools/e2e/fixtures/ManagedDeliveryProvider.cs' $api
        Replace-Text (Join-Path $api 'Program.cs') 'builder.Services.AddSingleton<OpenCodeModelProbe>();' 'builder.Services.AddSingleton(_ => new OpenCodeModelProbe(new ManagedDeliveryModel()));'
        Replace-Text (Join-Path $api 'Program.cs') 'builder.Services.AddSingleton<GitHubSessionStore>();' 'builder.Services.AddSingleton(_ => new GitHubSessionStore(Environment.GetEnvironmentVariable("PRISM_MANAGED_STORAGE")!));'
        foreach ($file in 'GitHubRepositoryProvisioning.cs','GitHubBoardProvisioning.cs') {
            Replace-Text (Join-Path $api "Mcp/$file") 'new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false }' 'new ManagedDeliveryProvider()'
        }
        Replace-Text (Join-Path $api 'Mcp/GitHubAuthorization.cs') 'new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false }' 'new ManagedDeliveryProvider()'
        $fixtureBoard = Join-Path $api 'Mcp/GitHubProjectsRemote.cs'
        Replace-Text $fixtureBoard 'using var handler = new McpEndpointHandler(Endpoint);' 'return await Task.FromResult(ManagedDeliveryProvider.ReadBoard(token, project)); /*'
        Replace-Text $fixtureBoard 'return await ReadWithClient(http, Endpoint, () => handler.Failure, project, logger, ct);' '*/'
        Replace-Text (Join-Path $api 'Mcp/GitHubProjectsSync.cs') 'new McpEndpointHandler(WriteEndpoint)' 'new ManagedDeliveryProvider()'
        Replace-Text (Join-Path $api 'Mcp/GitHubProjectsSync.cs') '() => handler.Failure' '() => null'
        Replace-Text (Join-Path $api 'Ai/ManagedDeliveryWorkspace.cs') '$"https://github.com/{access.Target.Repository}.git"' 'ManagedDeliveryProvider.Remote(access.Target.Repository)'
        Replace-Text (Join-Path $api 'Mcp/GitHubRepoReader.cs') '$"https://github.com/{target}.git"' '(token is not null ? ManagedDeliveryProvider.Remote(target) : "file:///nonexistent-prism-fixture")'
        Replace-Text (Join-Path $api 'Mcp/GitHubRepoReader.cs') '"protocol.https.allow=always"' '"protocol.file.allow=always"'
        Replace-Text (Join-Path $api 'Ai/RatingCodingPilot.cs') '"protocol.https.allow=always"' '"protocol.file.allow=always"'
        foreach ($file in 'BootstrapDelivery.cs','BootstrapTrackerIssue.cs','DishRatingIssueRead.cs','DishRatingPullRequests.cs') {
            $file = Join-Path $api "Ai/$file"
            if ((Get-Content -LiteralPath $file -Raw).Contains('new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }')) {
                Replace-Text $file 'new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }' 'new ManagedDeliveryProvider()'
            }
        }
        $env:PRISM_MANAGED_STORAGE = $scope
        $env:PRISM_MANAGED_DISPOSABLE = '1'
        $env:PRISM_MANAGED_GIT = (Get-Command git.exe -CommandType Application | Select-Object -First 1).Source
        $env:DeliveryWorkspace__Root = Join-Path $scope 'workspaces'
        $env:Mcp__GitHub__ClientId = 'managed-fixture-client'
        $env:Mcp__GitHub__ClientSecret = 'managed-fixture-secret'
        $env:Bootstrap__GitPath = $env:PRISM_MANAGED_GIT
        $env:Bootstrap__ProjectId = ''
        $env:AppPreview__ProjectId = ''
        if (!$TrackerOnly) {
            $env:AppPreview__PodmanPath = $podman
            $images = (Get-Content .local/starter.settings.json -Raw | ConvertFrom-Json).AppPreview
            $env:AppPreview__DotNetImage = $images.DotNetImage
            $env:AppPreview__NodeImage = $images.NodeImage
            foreach ($id in $env:AppPreview__DotNetImage, $env:AppPreview__NodeImage) {
                if ($id -cnotmatch '^[a-f0-9]{64}$') { throw 'The starter profile must supply the pinned API and React images.' }
                & $podman @connection image exists $id; Checked
            }
        }
    } else {
        Copy-Item 'tools/e2e/fixtures/BusinessRuleModel.cs' $api
        Replace-Text (Join-Path $api 'Program.cs') 'builder.Services.AddSingleton<OpenCodeModelProbe>();' 'builder.Services.AddSingleton(_ => new OpenCodeModelProbe(new BusinessRuleModel()));'
    }
    $env:PRISM_RULE_STORAGE = $scope
    $env:PRISM_RULE_DISPOSABLE = '1'
    $env:PRISM_RULE_PROJECT = [guid]::NewGuid().ToString('D')
    $env:PRISM_RULE_MANAGER = [guid]::NewGuid().ToString('N')
    $env:PRISM_RULE_DEVELOPER = [guid]::NewGuid().ToString('N')
    $password = [guid]::NewGuid().ToString('N')
    if ($TrackerOnly) {
        $pwfile = Join-Path $scope 'db-password'
        Set-Content -LiteralPath $pwfile -Value $password
        try { & "$PostgresBin/initdb.exe" -D $data -A scram-sha-256 -U prism_fixture "--pwfile=$pwfile" --no-locale --encoding=UTF8 | Out-Null; Checked }
        finally { Remove-Item -LiteralPath $pwfile }
        $dbProcess = Start-Process "$PostgresBin/postgres.exe" -ArgumentList "-D `"$data`" -h 127.0.0.1 -p $dbPort" -PassThru -NoNewWindow `
            -RedirectStandardOutput (Join-Path $scope 'db.stdout') -RedirectStandardError (Join-Path $scope 'db.stderr')
        $nativeDb = $true
        for ($i = 0; $i -lt 30; $i++) {
            & "$PostgresBin/pg_isready.exe" -h 127.0.0.1 -p $dbPort -U prism_fixture -d postgres *> $null
            if ($LASTEXITCODE -eq 0) { break }
            Start-Sleep -Milliseconds 400
        }
        Checked
    } else {
        & $podman @connection run -d --rm --pull=never --name $container -p "127.0.0.1:${dbPort}:5432" `
            -e POSTGRES_USER=prism_fixture -e POSTGRES_DB=prism_rules -e "POSTGRES_PASSWORD=$password" $image | Out-Null
        Checked
        $started = $true
        for ($i = 0; $i -lt 30; $i++) {
            & $podman @connection exec $container pg_isready -U prism_fixture -d prism_rules -h 127.0.0.1 *> $null
            if ($LASTEXITCODE -eq 0) { break }
            Start-Sleep -Milliseconds 400
        }
        Checked
    }
    $database = if ($TrackerOnly) { 'postgres' } else { 'prism_rules' }
    $env:ConnectionStrings__DevPrism = "Host=127.0.0.1;Port=$dbPort;Database=$database;Username=prism_fixture;Password=$password"
    $env:Database__ApplyMigrationsOnStartup = 'false'
    $env:DOTNET_ENVIRONMENT = 'Production'
    $env:ASPNETCORE_ENVIRONMENT = 'Production'
    $env:AppPreview__StartOnStartup = 'false'
    $env:Logging__LogLevel__Microsoft__EntityFrameworkCore = 'Warning'
    $env:DemoAuth__ProjectId = $env:PRISM_RULE_PROJECT
    $env:DemoAuth__CreateProject = 'true'
    $env:DemoAuth__SimplePasswords = 'false'
    $env:DemoAuth__ManagerPassword = $env:PRISM_RULE_MANAGER
    $env:DemoAuth__DeveloperPassword = $env:PRISM_RULE_DEVELOPER
    & $dotnet publish (Join-Path $api 'DevPrism.Api.csproj') -c Release -o $package -p:RestoreLockedMode=true; Checked
    & $dotnet tool run dotnet-ef database update --no-build --configuration Release --project (Join-Path $source 'src/DevPrism.Infrastructure') --startup-project $api
    Checked
    Push-Location $package
    try { & $dotnet DevPrism.Api.dll --seed-demo; Checked } finally { Pop-Location }
    $app = Start-Process $dotnet -ArgumentList 'DevPrism.Api.dll' -WorkingDirectory $package -PassThru -NoNewWindow `
        -RedirectStandardOutput (Join-Path $scope 'app.stdout') -RedirectStandardError (Join-Path $scope 'app.stderr')
    $ready = $false
    for ($attempt = 0; $attempt -lt 30 -and !$app.HasExited; $attempt++) {
        try { $ready = (Invoke-RestMethod "$env:PRISM_MANAGED_ORIGIN/api/v1/health" -TimeoutSec 2 -NoProxy).database -eq 'ready' } catch { }
        if ($ready) { break }
        Start-Sleep -Milliseconds 350
    }
    if (!$ready -or $app.HasExited) { throw "Fixture Prism failed to start. Logs: $scope" }
    $env:PRISM_CORE_PROJECT = $env:PRISM_RULE_PROJECT
    $env:PRISM_CORE_DISPOSABLE = '1'
    $env:PRISM_CORE_MANAGER = $env:PRISM_RULE_MANAGER
    $env:PRISM_CORE_DEVELOPER = $env:PRISM_RULE_DEVELOPER
    if ($TrackerOnly) { & $node --test tools/e2e/tracker-sync.test.mjs; Checked }
    elseif ($ManagedDelivery) {
        & $node --test tools/e2e/managed-delivery.test.mjs; Checked
        if (!$PenpotJourney) { & $node --test tools/e2e/managed-adjustment.test.mjs; Checked }
    }
    else { & $node --test --test-concurrency=1 tools/e2e/team-v3.test.mjs tools/e2e/business-rules.test.mjs; Checked }
} finally {
    if ($app -and !$app.HasExited) { Stop-Process -Id $app.Id }
    if ($started) { & $podman @connection stop --time 5 $container | Out-Null }
    if ($nativeDb -and !$dbProcess.HasExited) { & "$PostgresBin/pg_ctl.exe" -D $data -m fast -w stop | Out-Null }
    if (Test-Path -LiteralPath $scope) { Write-Host "Disposable test artifacts: $scope" }
}
