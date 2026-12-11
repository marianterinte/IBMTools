# Rulează DEV PRISM AI local pe Windows

**Prism (frontend React + backend .NET):** [https://localhost:5081](https://localhost:5081). Backendul servește și frontendul compilat, deci pentru aplicația completă nu ai nevoie de două procese sau de Vite.

Comenzile sunt pentru **PowerShell 7**. În VS Code, deschide un terminal PowerShell 7. Dacă terminalul este Command Prompt, tastează `pwsh` înainte să copiezi blocurile. Folosește același terminal pentru toate blocurile din secțiunea de rebuild.

## 1. Pornește sau repornește pachetul deja construit

```powershell
cd 'D:\WORK\IBM TOOLS\IBMTools'
$env:DOTNET_ENVIRONMENT = 'Production'
Remove-Item Env:NODE_TLS_REJECT_UNAUTHORIZED -ErrorAction SilentlyContinue
& .\.local\Start-NeonPreview-AutoUpgrade.ps1 -RestartPreview
```

Lansatorul folosește credențialul Neon deja salvat și protejat pe acest cont Windows. Pornește pachetul din `.local\publish-startup-migrations`, iar dacă portul 5081 este ocupat, repornește doar instanța Prism pe care o recunoaște. Nu copia parola Neon în comenzi și nu publica fișierele din `.local`. Dacă lansatorul sau credențialul lipsesc pe alt PC, configurează întâi accesul privat la baza dedicată, conform [instrucțiunilor proiectului](../README.md#build-and-run-on-windows).

După câteva secunde, verifică API-ul și deschide aplicația:

```powershell
Invoke-RestMethod 'https://localhost:5081/api/v1/health'
Start-Process 'https://localhost:5081'
```

Răspunsul așteptat este `database: ready`. Lansatorul verifică schema la pornire și aplică doar migrările EF aditive lipsă, dacă sunt eligibile. Nu rulează Reset demo.

## 2. Rebuild din codul curent după modificări

**Pregătire — din rădăcina proiectului.** Versiunile cerute sunt .NET SDK 10.0.404 și Node.js 24.22.3. Pe acest PC există și copii portabile; dacă nu există, comenzile folosesc executabilele instalate în PATH.

```powershell
cd 'D:\WORK\IBM TOOLS\IBMTools'
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = (Get-Location).Path
$dotnetDir = Join-Path $repo '.tools\win-smoke-d524d714\dotnet'
$nodeDir = Join-Path $repo '.tools\win-smoke-d524d714\node-v24.22.3-win-x64'
if (Test-Path (Join-Path $dotnetDir 'dotnet.exe')) {
    $env:DOTNET_ROOT = $dotnetDir
    $env:Path = "$dotnetDir;$env:Path"
}
if (Test-Path (Join-Path $nodeDir 'node.exe')) {
    $env:Path = "$nodeDir;$env:Path"
}
Remove-Item Env:NODE_TLS_REJECT_UNAUTHORIZED -ErrorAction SilentlyContinue
dotnet --version
node --version
```

Dacă certificatul local HTTPS nu este încă instalat sau de încredere, rulează o dată:

```powershell
dotnet dev-certs https --trust
```

**FE — intră în directorul `web`, instalează dependențele și construiește frontendul:**

```powershell
cd "$repo\web"
npm.cmd ci --no-audit --no-fund --strict-ssl=true
npm.cmd run lint
npm.cmd run build
```

**BE — construiește soluția, apoi intră în `src\DevPrism.Api` și publică backendul împreună cu frontendul:**

```powershell
cd $repo
dotnet restore DevPrism.slnx --locked-mode
dotnet build DevPrism.slnx -c Release --no-restore

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss-fff'
$stage = Join-Path $repo ".local\publish-next-$stamp"
cd "$repo\src\DevPrism.Api"
dotnet publish DevPrism.Api.csproj -c Release --no-build --no-restore -o $stage
cd $repo
```

**Activează pachetul nou.** Blocul următor păstrează setările locale (inclusiv profilul de preview DishRating), oprește doar instanța Prism din pachetul așteptat și mută pachetul vechi într-un director de rezervă. Nu oprește Vite sau DishRating. Rulează-l numai dacă buildul anterior a trecut.

```powershell
cd $repo
$active = Join-Path $repo '.local\publish-startup-migrations'
$backup = Join-Path $repo ".local\publish-before-$stamp"
$launcher = Join-Path $repo '.local\Start-NeonPreview-AutoUpgrade.ps1'
$dll = Join-Path $active 'DevPrism.Api.dll'
if (-not (Test-Path (Join-Path $stage 'DevPrism.Api.dll') -PathType Leaf) -or
    -not (Test-Path (Join-Path $stage 'wwwroot\index.html') -PathType Leaf) -or
    -not (Test-Path $launcher -PathType Leaf) -or
    -not (Test-Path (Join-Path $repo '.local\neon-preview-credential.dpapi') -PathType Leaf)) {
    throw 'Pachetul nou, lansatorul sau credențialul local lipsește.'
}
if (Test-Path $backup) { throw 'Directorul de rezervă există deja.' }
$config = Join-Path $active 'appsettings.Production.json'
if (Test-Path $config -PathType Leaf) {
    [IO.File]::Copy($config, (Join-Path $stage 'appsettings.Production.json'), $false)
}

function Get-PrismListenerId {
    netstat.exe -ano -p tcp | ForEach-Object {
        if ($_ -match '^\s*TCP\s+\S+:5081\s+\S+\s+LISTENING\s+(\d+)\s*$') {
            [int]$Matches[1]
        }
    } | Sort-Object -Unique
}
$listeners = @(Get-PrismListenerId)
if ($listeners.Count -gt 1) { throw 'Portul 5081 are mai mulți ascultători; nu a fost oprit nimic.' }
if ($listeners.Count -eq 1) {
    $listenerId = $listeners[0]
    $instance = Get-CimInstance Win32_Process -Filter "ProcessId=$listenerId"
    $expectedArgs = [regex]::Escape('"' + $dll + '" --environment=Production ') +
        '(?:--Bootstrap:FeatureRepositoryPath= )?--Database:ApplyMigrationsOnStartup=true '
    if ($null -eq $instance -or $instance.Name -ine 'dotnet.exe' -or
        ([string]$instance.CommandLine).Replace('/', '\') -notmatch $expectedArgs) {
        throw 'Portul 5081 nu aparține pachetului Prism așteptat; nu a fost oprit nimic.'
    }
    $process = Get-Process -Id $listenerId
    if ([Math]::Abs(($process.StartTime - [DateTime]$instance.CreationDate).TotalSeconds) -ge 1) {
        throw 'Procesul s-a schimbat; nu a fost oprit nimic.'
    }
    $process.Kill()
    if (-not $process.WaitForExit(5000)) { throw 'Prism nu s-a oprit la timp.' }
}
if (@(Get-PrismListenerId).Count) { throw 'Portul 5081 nu s-a eliberat.' }

$hadPackage = Test-Path $active -PathType Container
if ($hadPackage) { [IO.Directory]::Move($active, $backup) }
try {
    [IO.Directory]::Move($stage, $active)
} catch {
    if ($hadPackage) { [IO.Directory]::Move($backup, $active) }
    throw
}
if ($hadPackage) { Write-Host "Pachetul anterior: $backup" }
$env:DOTNET_ENVIRONMENT = 'Production'
& $launcher -RestartPreview
```

Verifică din nou starea API-ului de la pasul 1. Dacă pornirea eșuează, lansatorul afișează directorul local de loguri pentru procesul pornit; păstrează pachetul anterior până când noul build răspunde cu `ready`.

Pentru **Feature delivery wizard**, pachetul local poate avea un profil privat `Bootstrap` în `appsettings.Production.json`. Acesta fixează proiectul și repository-ul aprobate, clona locală dedicată, executabilele Git și Podman și ID-ul imaginii Node. Lansatorul actual nu mai suprascrie calea clonei cu una goală. Wizardul verifică setările proiectului, boardul GitHub Projects activ, profilul OpenCode salvat și imaginile offline în Podman rootless. Pornirea aplicației nu aprobă nicio implementare sau publicare; joburile rămase în coadă de la instanța anterioară cer reluare explicită.

## 3. Opțional: Vite pentru dezvoltare frontend

Deschide un al doilea terminal PowerShell după ce backendul de la 5081 este pornit. Dacă ai folosit Node portabil la pasul 2, adaugă-l și aici în PATH.

```powershell
cd 'D:\WORK\IBM TOOLS\IBMTools\web'
$nodeDir = Join-Path (Split-Path -Parent (Get-Location).Path) '.tools\win-smoke-d524d714\node-v24.22.3-win-x64'
if (Test-Path (Join-Path $nodeDir 'node.exe')) { $env:Path = "$nodeDir;$env:Path" }
Remove-Item Env:NODE_TLS_REJECT_UNAUTHORIZED -ErrorAction SilentlyContinue
$env:NODE_USE_SYSTEM_CA = '1'
npm.cmd run dev
```

Vite ascultă la [http://127.0.0.1:5173](http://127.0.0.1:5173) și trimite mai departe doar verificarea de stare a bazei. Pentru workspace, chat și operațiuni pe proiecte, folosește [Prism pe 5081](https://localhost:5081). Demo-ul DishRating din Podman este separat, la [http://127.0.0.1:5181](http://127.0.0.1:5181) atunci când a fost pornit din Prism.
