# Runs a disposable build with local Git transport and synthetic model replies. -PenpotLive uses the local Penpot editor.
[CmdletBinding()]
param([string]$PostgresBin = 'C:/Program Files/PostgreSQL/17/bin', [switch]$RegressionOnly, [switch]$PenpotLive)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
Set-Location $root
$tool = Get-Content global.json -Raw | ConvertFrom-Json
$dotnet = (Resolve-Path ".tools/dotnet-$($tool.sdk.version)/dotnet.exe").Path
$nodeVersion = (Get-Content .node-version -Raw).Trim()
$env:DOTNET_ROOT = Split-Path -Parent $dotnet
$env:Path = "$(Join-Path $root ".tools/node-v$nodeVersion-win-x64");$env:DOTNET_ROOT;$env:Path"
$env:NODE_USE_SYSTEM_CA = '1'
$scope = Join-Path $root ('.local/cumulative-' + [guid]::NewGuid().ToString('N').Substring(0, 9))
$source = Join-Path $scope 'source'
$data = Join-Path $scope 'db'
$pkg = Join-Path $scope 'package'
$clone = Join-Path $scope 'catalog'
$designClone = Join-Path $scope 'auto-parts'
$fixtureProject = [guid]::NewGuid().ToString()
$seed = [guid]::NewGuid().ToString()
$manager = [guid]::NewGuid().ToString('N')
$developer = [guid]::NewGuid().ToString('N')
$password = [guid]::NewGuid().ToString('N')
$pgPort = 55439
$app = $db = $null

function Checked { if ($LASTEXITCODE -ne 0) { throw 'A fixture command failed.' } }
function Replace-Text([string]$Path, [string]$Find, [string]$Replacement) {
    $text = [IO.File]::ReadAllText($Path)
    if (!$text.Contains($Find)) { throw "Cannot apply test fixture to $(Split-Path $Path -Leaf)." }
    [IO.File]::WriteAllText($Path, $text.Replace($Find, $Replacement))
}

try {
    if (Get-NetTCPConnection -State Listen -LocalPort 5082,5182,$pgPort -ErrorAction SilentlyContinue) { throw 'Ports 5082, 5182 and 55439 must be free.' }
    $profile = (Get-Content '.local/starter.settings.json' -Raw | ConvertFrom-Json).AppPreview
    $podman = $profile.PodmanPath
    if ((& $podman --connection podman-machine-default info --format '{{.Host.Security.Rootless}}') -ne 'true') { throw 'The rootless Podman machine must be running.' }
    foreach ($image in @($profile.DotNetImage, $profile.NodeImage)) { & $podman --connection podman-machine-default image exists $image; Checked }
    New-Item -ItemType Directory -Path $scope,$source,$clone | Out-Null
    node web/node_modules/typescript/bin/tsc -b web/tsconfig.json
    Checked
    node web/node_modules/vite/bin/vite.js build web --config web/vite.config.ts
    Checked
    robocopy (Join-Path $root 'src') (Join-Path $source 'src') /E /XD bin obj /NFL /NDL /NJH /NJS /NP
    if ($LASTEXITCODE -ge 8) { throw 'Could not copy the source fixture.' }
    Copy-Item global.json,Directory.Build.props $source
    $outWeb = Join-Path $source 'web/dist'
    New-Item -ItemType Directory -Path $outWeb | Out-Null
    Copy-Item 'web/dist/*' $outWeb -Recurse
    Get-ChildItem (Join-Path $outWeb 'assets') -Filter 'index-*.js' | ForEach-Object {
        Replace-Text $_.FullName 'https://localhost:5081' 'https://localhost:5082'
    }
    $api = Join-Path $source 'src/DevPrism.Api'
    Copy-Item 'tools/e2e/fixtures/CumulativeModel.cs','tools/e2e/fixtures/RepositoryEvidenceFixture.cs' $api
    Replace-Text (Join-Path $api 'Local/LocalWorkspace.cs') '5081' '5082'
    Replace-Text (Join-Path $api 'Program.cs') 'builder.Services.AddSingleton<IbmProfiles>();' 'builder.Services.AddSingleton(_ => CumulativeModel.Profile(Environment.GetEnvironmentVariable("PRISM_CHAIN_STORAGE")!));'
    Replace-Text (Join-Path $api 'Program.cs') 'builder.Services.AddSingleton<OpenCodeModelProbe>();' 'builder.Services.AddSingleton(_ => new OpenCodeModelProbe(new CumulativeModel()));'
    if ($PenpotLive) {
        # Do not read or replace the operator's workstation PAT, even when the test signs into a disposable account.
        Replace-Text (Join-Path $api 'Mcp/PenpotLocalSession.cs') 'Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)' 'Environment.GetEnvironmentVariable("PRISM_CHAIN_STORAGE")!'
    }
    Replace-Text (Join-Path $api 'Program.cs') 'new TeamGitHub(services.GetRequiredService<IConfiguration>(), services.GetRequiredService<TimeProvider>())' 'new TeamGitHub(services.GetRequiredService<IConfiguration>(), services.GetRequiredService<TimeProvider>(), new HttpClient(new RepositoryEvidenceFixture()))'
    # Only the disposable adapter reads the local Git repo; the shipped reader still permits only HTTPS.
    $reader = Join-Path $api 'Mcp/GitHubRepoReader.cs'
    Replace-Text $reader 'var remote = $"https://github.com/{target}.git";' 'var remote = target switch { "fixture/catalog" => Environment.GetEnvironmentVariable("PRISM_CHAIN_REMOTE")!, "fixture/auto-parts" => Environment.GetEnvironmentVariable("PRISM_DESIGN_REMOTE")!, _ => throw new InvalidOperationException("Unexpected fixture repository.") };'
    Replace-Text $reader '"-c", "http.followRedirects=false",' '"-c", "http.followRedirects=false", "-c", "protocol.file.allow=always",'

    $scaffold = Join-Path $root 'src/DevPrism.Api/Scaffold/DotNetReact'
    Copy-Item (Join-Path $scaffold '*') $clone -Recurse
    Move-Item -LiteralPath (Join-Path $clone 'api/Main.txt') -Destination (Join-Path $clone 'api/Program.cs')
    git -C $clone init -b main --quiet
    Checked
    git -C $clone config uploadpack.allowFilter true
    Checked
    git -C $clone add --all
    Checked
    git -C $clone -c user.name=Fixture -c user.email=fixture@localhost -c commit.gpgsign=false -c core.hooksPath=/dev/null commit -qm 'Catalog fixture baseline'
    Checked
    git -C $clone remote add origin https://github.com/fixture/catalog.git
    Checked
    git -C $clone remote set-url --push origin DISABLED
    Checked

    New-Item -ItemType Directory -Path "$designClone/web", "$designClone/api", "$designClone/db/migrations" | Out-Null
    Set-Content "$designClone/web/Home.jsx" 'export const Home = () => <main><h1>Piese auto</h1></main>;'
    Set-Content "$designClone/web/theme.css" ':root { --auto-accent: #ee4400; }'
    Set-Content "$designClone/api/Program.cs" 'app.MapGet("/api/parts", () => parts);'
    Set-Content "$designClone/db/schema.sql" 'CREATE TABLE parts (part_number text NOT NULL);'
    Set-Content "$designClone/db/migrations/parts.sql" "INSERT INTO parts VALUES ('synthetic-seed-row');"
    git -C $designClone init -b main --quiet
    Checked
    git -C $designClone config uploadpack.allowFilter true
    Checked
    git -C $designClone add --all
    Checked
    git -C $designClone -c user.name=Fixture -c user.email=fixture@localhost -c commit.gpgsign=false -c core.hooksPath=/dev/null commit -qm 'Auto parts design fixture'
    Checked

    $pwfile = Join-Path $scope 'db-password'
    Set-Content -LiteralPath $pwfile -Value $password
    try { & "$PostgresBin/initdb.exe" -D $data -A scram-sha-256 -U prism_fixture "--pwfile=$pwfile" --no-locale --encoding=UTF8 | Out-Null; Checked }
    finally { Remove-Item -LiteralPath $pwfile }
    $db = Start-Process "$PostgresBin/postgres.exe" -ArgumentList "-D `"$data`" -h 127.0.0.1 -p $pgPort" -PassThru -NoNewWindow `
        -RedirectStandardOutput (Join-Path $scope 'db.stdout') -RedirectStandardError (Join-Path $scope 'db.stderr')
    $env:ConnectionStrings__DevPrism = "Host=127.0.0.1;Port=$pgPort;Database=postgres;Username=prism_fixture;Password=$password"
    $env:Database__ApplyMigrationsOnStartup = 'false'
    $env:DOTNET_ENVIRONMENT = 'Production'
    $env:ASPNETCORE_ENVIRONMENT = 'Production'
    $env:Logging__LogLevel__Microsoft__EntityFrameworkCore = 'Warning'
    $env:DemoAuth__ProjectId = $seed
    $env:DemoAuth__CreateProject = 'true'
    $env:DemoAuth__ManagerPassword = $manager
    $env:DemoAuth__DeveloperPassword = $developer
    $env:Bootstrap__ProjectId = $fixtureProject
    $env:Bootstrap__Repository = 'fixture/catalog'
    $env:Bootstrap__FeatureRepositoryPath = $clone
    $env:Bootstrap__GitPath = (Get-Command git.exe | Select-Object -First 1).Source
    $env:GitHubRead__GitPath = $env:Bootstrap__GitPath
    $env:Bootstrap__PodmanPath = $podman
    $env:Bootstrap__NodeImage = $profile.NodeImage
    $env:AppPreview__ProjectId = $fixtureProject
    $env:AppPreview__Checkout = $clone
    $env:AppPreview__PodmanPath = $podman
    $env:AppPreview__DotNetImage = $profile.DotNetImage
    $env:AppPreview__NodeImage = $profile.NodeImage
    $env:AppPreview__StartOnStartup = 'false'
    $env:PRISM_CHAIN_STORAGE = $scope
    $env:PRISM_CHAIN_REMOTE = ([uri]($clone + [IO.Path]::DirectorySeparatorChar)).AbsoluteUri
    $env:PRISM_DESIGN_REMOTE = ([uri]($designClone + [IO.Path]::DirectorySeparatorChar)).AbsoluteUri
    $env:PRISM_CHAIN_DISPOSABLE = '1'
    $env:PRISM_CHAIN_MANAGER = $manager
    $env:PRISM_CHAIN_PROJECT = $fixtureProject
    $env:PRISM_CHAIN_CLONE = $clone
    & $dotnet publish (Join-Path $api 'DevPrism.Api.csproj') -c Release -o $pkg -p:RestoreLockedMode=true -p:NuGetAudit=false
    Checked
    & $dotnet tool run dotnet-ef database update --no-build --configuration Release --project (Join-Path $source 'src/DevPrism.Infrastructure') --startup-project $api
    Checked
    Push-Location $pkg
    try { & $dotnet DevPrism.Api.dll --seed-demo; Checked } finally { Pop-Location }
    $app = Start-Process $dotnet -ArgumentList 'DevPrism.Api.dll' -WorkingDirectory $pkg -PassThru -NoNewWindow `
        -RedirectStandardOutput (Join-Path $scope 'app.stdout') -RedirectStandardError (Join-Path $scope 'app.stderr')
    $ready = $false
    for ($attempt = 0; $attempt -lt 30 -and !$app.HasExited; $attempt++) {
        try { $ready = (Invoke-RestMethod 'https://localhost:5082/api/v1/health' -TimeoutSec 2).database -eq 'ready' } catch { }
        if ($ready) { break }
        Start-Sleep -Milliseconds 350
    }
    if (!$ready) { throw "Fixture Prism failed to start. Logs: $scope" }
    $env:PRISM_CORE_PROJECT = $seed
    $env:PRISM_CORE_MANAGER = $manager
    $env:PRISM_CORE_DEVELOPER = $developer
    $env:PRISM_CORE_DISPOSABLE = '1'
    $env:PRISM_CORE_LIVE = '0'
    $env:PRISM_CORE_DEMO_ONLY = '0'
    $env:PRISM_E2E_DISPOSABLE = '1'
    $env:PRISM_E2E_PROJECT_ID = $seed
    $env:PRISM_E2E_MANAGER_PASSWORD = $manager
    $env:PRISM_E2E_DEVELOPER_PASSWORD = $developer
    $tests = @('tools/e2e/ask-prism.test.mjs', 'tools/e2e/core-features.test.mjs', 'tools/e2e/team-auth.test.mjs', 'tools/e2e/team-v3.test.mjs', 'tools/e2e/desktop-responsiveness.test.mjs', 'tools/e2e/feature-design-context.test.mjs')
    if (!$RegressionOnly) { $tests += 'tools/e2e/cumulative-delivery.test.mjs' }
    if ($PenpotLive) {
        $env:PRISM_PENPOT_LIVE = '1'
        $tests = @('tools/e2e/penpot-live.test.mjs')
    }
    node --test --test-concurrency=1 @tests
    Checked
} finally {
    if ($app -and !$app.HasExited) { Stop-Process -Id $app.Id }
    if ($db -and !$db.HasExited) { & "$PostgresBin/pg_ctl.exe" -D $data -m fast -w stop | Out-Null }
    if (Test-Path -LiteralPath $scope) { Write-Host "Disposable test artifacts: $scope" }
}
