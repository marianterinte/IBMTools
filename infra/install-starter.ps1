# Registers the checkout containing this installer, regardless of the current directory.
param([switch]$PowerShellStart)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$starter = Join-Path $repo 'starter.bat'
$bin = Join-Path $env:LOCALAPPDATA 'DevPrismAi\bin'

if (!(Test-Path -LiteralPath $starter -PathType Leaf)) { throw 'Prism starter.bat was not found in this checkout.' }
New-Item -ItemType Directory -Path $bin -Force | Out-Null
foreach ($command in 'starter', 'stopper') {
    $shortcut = Join-Path $bin "$command.bat"
    $signature = "rem DevPrismAi $command shim"
    if ((Test-Path -LiteralPath $shortcut) -and ((Get-Content -LiteralPath $shortcut -TotalCount 2)[1] -ne $signature)) {
        throw "An unrelated $command.bat already uses $shortcut."
    }
}

# Keep the shim ASCII. Windows stores the selected checkout as Unicode in the user's environment.
[Environment]::SetEnvironmentVariable('DEVPRISM_STARTER_BAT', $starter, 'User')
$env:DEVPRISM_STARTER_BAT = $starter
foreach ($command in 'starter', 'stopper') {
    $arguments = if ($command -eq 'stopper') { '-Stop %*' } else { '%*' }
    @('@echo off', "rem DevPrismAi $command shim", 'setlocal DisableDelayedExpansion',
        'for /f "tokens=2,*" %%A in (''%SystemRoot%\System32\reg.exe query HKCU\Environment /v DEVPRISM_STARTER_BAT 2^>nul'') do if "%%A"=="REG_SZ" set "DEVPRISM_STARTER_BAT=%%B"',
        'if not exist "%DEVPRISM_STARTER_BAT%" (',
        '    echo Prism checkout not found. Run the starter installer from the current checkout.',
        '    exit /b 1', ')', ('"%DEVPRISM_STARTER_BAT%" ' + $arguments)) |
        Set-Content -LiteralPath (Join-Path $bin "$command.bat") -Encoding Ascii
}

# Append only the shim directory. The workspace-specific `start` shortcut is opt-in.
$userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
if ($userPath -split ';' -notcontains $bin) {
    $updated = ((@($userPath, $bin) | Where-Object { $_ }) -join ';')
    [Environment]::SetEnvironmentVariable('Path', $updated, 'User')
}
if ($env:Path -split ';' -notcontains $bin) { $env:Path = "$env:Path;$bin" }
if ($PowerShellStart) {
    $loader = Join-Path $bin 'starter-shell.ps1'
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'starter-shell.ps1') -Destination $loader -Force
    $profilePath = $PROFILE.CurrentUserAllHosts
    $marker = '# DevPrismAi workspace start shortcut'
    $profileExists = Test-Path -LiteralPath $profilePath -PathType Leaf
    if (!$profileExists -or !(Select-String -LiteralPath $profilePath -SimpleMatch $marker -Quiet)) {
        New-Item -ItemType Directory -Path (Split-Path -Parent $profilePath) -Force | Out-Null
        Add-Content -LiteralPath $profilePath -Value @('', $marker,
            '$devPrismShell = Join-Path $env:LOCALAPPDATA ''DevPrismAi\bin\starter-shell.ps1''',
            'if (Test-Path -LiteralPath $devPrismShell -PathType Leaf) { . $devPrismShell }',
            'Remove-Variable devPrismShell')
    }
    . $loader
    Write-Host 'PowerShell start registered for the Prism checkout and its parent folder.'
} else {
    Write-Host 'Prism commands registered for this checkout: starter and stopper. Restart the editor if the command directory was just added to PATH.'
}
