# Registers starter.bat for this Windows user, including in Windows PowerShell 5.1.
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$starter = Join-Path $repo 'starter.bat'
$bin = Join-Path $env:LOCALAPPDATA 'DevPrismAi\bin'
$shortcut = Join-Path $bin 'starter.bat'
$signature = 'rem DevPrismAi starter shim'

if (!(Test-Path -LiteralPath $starter -PathType Leaf)) { throw 'Prism starter.bat was not found in this checkout.' }
New-Item -ItemType Directory -Path $bin -Force | Out-Null
if ((Test-Path -LiteralPath $shortcut) -and ((Get-Content -LiteralPath $shortcut -TotalCount 2)[1] -ne $signature)) {
    throw "An unrelated starter.bat already uses $shortcut."
}

$target = $starter.Replace('%', '%%')
@('@echo off', $signature, ('"' + $target + '" %*')) | Set-Content -LiteralPath $shortcut -Encoding Oem

# Append only the shim directory. Leave the built-in PowerShell `start` alias alone.
$userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
if ($userPath -split ';' -notcontains $bin) {
    $updated = ((@($userPath, $bin) | Where-Object { $_ }) -join ';')
    [Environment]::SetEnvironmentVariable('Path', $updated, 'User')
}
if ($env:Path -split ';' -notcontains $bin) { $env:Path = "$env:Path;$bin" }
Write-Host 'Prism command installed: starter.bat (optional: -Restart). Open a new terminal to use it from any directory.'
