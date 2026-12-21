# Runs business-rule integration tests using a disposable source copy, PostgreSQL and synthetic model.
#Requires -Version 7.4
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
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
$scope = Join-Path $root ('.local/business-rules-' + [guid]::NewGuid().ToString('N').Substring(0, 9))
$source = Join-Path $scope 'source'
$package = Join-Path $scope 'package'
$podman = (Get-Command podman.exe -CommandType Application).Source
$dbPort = 55440
$container = Split-Path -Leaf $scope
$connection = @('--connection', 'podman-machine-default')
$image = 'docker.io/library/postgres:17.9'
$app = $null
$started = $false
try {
    if (Get-NetTCPConnection -State Listen -LocalPort 5082,$dbPort -ErrorAction SilentlyContinue) { throw 'Ports 5082 and 55440 must be free.' }
    if ((& $podman @connection info --format '{{.Host.Security.Rootless}}') -ne 'true') { throw 'Start the rootless Podman machine first.' }
    & $podman @connection image exists $image; Checked
    npm.cmd --prefix web run build; Checked
    New-Item -ItemType Directory -Force -Path $source | Out-Null
    robocopy (Join-Path $root 'src') (Join-Path $source 'src') /E /XD bin obj /NFL /NDL /NJH /NJS /NP
    if ($LASTEXITCODE -ge 8) { throw 'Could not copy the disposable source.' }
    Copy-Item global.json,Directory.Build.props $source
    $web = Join-Path $source 'web/dist'
    New-Item -ItemType Directory -Path $web -Force | Out-Null
    Copy-Item 'web/dist/*' $web -Recurse
    Get-ChildItem (Join-Path $web 'assets') -Filter 'index-*.js' | ForEach-Object {
        Replace-Text $_.FullName 'https://localhost:5081' 'https://localhost:5082'
    }
    $api = Join-Path $source 'src/DevPrism.Api'
    Copy-Item 'tools/e2e/fixtures/BusinessRuleModel.cs','tools/e2e/fixtures/CumulativeModel.cs' $api
    Replace-Text (Join-Path $api 'Local/LocalWorkspace.cs') '5081' '5082'
    Replace-Text (Join-Path $api 'Program.cs') 'builder.Services.AddSingleton<IbmProfiles>();' 'builder.Services.AddSingleton(_ => CumulativeModel.Profile(Environment.GetEnvironmentVariable("PRISM_RULE_STORAGE")!));'
    Replace-Text (Join-Path $api 'Program.cs') 'builder.Services.AddSingleton<OpenCodeModelProbe>();' 'builder.Services.AddSingleton(_ => new OpenCodeModelProbe(new BusinessRuleModel()));'
    $env:PRISM_RULE_STORAGE = $scope
    $env:PRISM_RULE_DISPOSABLE = '1'
    $env:PRISM_RULE_PROJECT = [guid]::NewGuid().ToString('D')
    $env:PRISM_RULE_MANAGER = [guid]::NewGuid().ToString('N')
    $env:PRISM_RULE_DEVELOPER = [guid]::NewGuid().ToString('N')
    $password = [guid]::NewGuid().ToString('N')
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
    $env:ConnectionStrings__DevPrism = "Host=127.0.0.1;Port=$dbPort;Database=prism_rules;Username=prism_fixture;Password=$password"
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
    [Environment]::SetEnvironmentVariable("ProjectIntelligence__SemanticProjects__$env:PRISM_RULE_PROJECT", 'true', 'Process')
    & $dotnet publish (Join-Path $api 'DevPrism.Api.csproj') -c Release -o $package -p:RestoreLockedMode=true; Checked
    & $dotnet tool run dotnet-ef database update --no-build --configuration Release --project (Join-Path $source 'src/DevPrism.Infrastructure') --startup-project $api
    Checked
    Push-Location $package
    try { & $dotnet DevPrism.Api.dll --seed-demo; Checked } finally { Pop-Location }
    $app = Start-Process $dotnet -ArgumentList 'DevPrism.Api.dll' -WorkingDirectory $package -PassThru `
        -RedirectStandardOutput (Join-Path $scope 'app.stdout') -RedirectStandardError (Join-Path $scope 'app.stderr')
    $ready = $false
    for ($attempt = 0; $attempt -lt 30 -and !$app.HasExited; $attempt++) {
        try { $ready = (Invoke-RestMethod 'https://localhost:5082/api/v1/health' -TimeoutSec 2 -NoProxy).database -eq 'ready' } catch { }
        if ($ready) { break }
        Start-Sleep -Milliseconds 350
    }
    if (!$ready) { throw "Fixture Prism failed to start. Logs: $scope" }
    $env:PRISM_CORE_PROJECT = $env:PRISM_RULE_PROJECT
    $env:PRISM_CORE_DISPOSABLE = '1'
    $env:PRISM_CORE_MANAGER = $env:PRISM_RULE_MANAGER
    $env:PRISM_CORE_DEVELOPER = $env:PRISM_RULE_DEVELOPER
    & $node --test --test-concurrency=1 tools/e2e/team-v3.test.mjs tools/e2e/business-rules.test.mjs; Checked
} finally {
    if ($app -and !$app.HasExited) { Stop-Process -Id $app.Id }
    if ($started) { & $podman @connection stop --time 5 $container | Out-Null }
    if (Test-Path -LiteralPath $scope) { Write-Host "Disposable test artifacts: $scope" }
}
