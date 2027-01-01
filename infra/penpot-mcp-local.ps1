# Spec: Documentation V2.0/10-design-feature-mcp-propunere.md. Local-only Penpot MCP/plugin for reviewed canvas work.
[CmdletBinding()]
param([switch]$PrepareOnly)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$previousPath = $env:Path
$portableNode = Join-Path $root '.tools/node-v24.22.3-win-x64'
$env:Path = if (Test-Path (Join-Path $portableNode 'node.exe')) { "$portableNode;$env:Path" } else { $env:Path }
$cache = Join-Path $root '.local'
$null = New-Item $cache -ItemType Directory -Force
$install = Join-Path $cache 'penpot-mcp/2.20.0'
$settings = @{
    PENPOT_MCP_SERVER_HOST = 'localhost'; PENPOT_MCP_PLUGIN_SERVER_HOST = 'localhost'; PENPOT_MCP_SERVER_PORT = '4401';
    PENPOT_MCP_WEBSOCKET_PORT = '4402'; PENPOT_MCP_ALLOWED_HOSTS = 'localhost,127.0.0.1,[::1]'; WS_URI = 'http://localhost:4402';
    PENPOT_MCP_REMOTE_MODE = 'true'; PENPOT_MCP_REPL_ENABLE = 'false'; PENPOT_MCP_DEVENV = 'false'; PENPOT_MCP_LOG_LEVEL = 'info'; XDG_CACHE_HOME = $cache
}
$previous = @{}
try {
    foreach ($entry in $settings.GetEnumerator()) {
        $previous[$entry.Key] = [Environment]::GetEnvironmentVariable($entry.Key, 'Process')
        [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value, 'Process')
    }
    if (-not (Test-Path (Join-Path $install 'pnpm-lock.yaml'))) {
        $archive = Join-Path $cache 'penpot-mcp-2.20.0.tgz'
        npm.cmd pack @penpot/mcp@2.20.0 --pack-destination $cache --silent
        if ($LASTEXITCODE -ne 0) { throw 'Could not download the pinned Penpot MCP package.' }
        $staging = Join-Path $cache ('.penpot-mcp-' + [guid]::NewGuid().ToString('N'))
        $null = New-Item $staging -ItemType Directory
        tar.exe -xf $archive -C $staging
        if ($LASTEXITCODE -ne 0) { throw 'Could not extract the Penpot MCP package.' }
        $package = Join-Path $staging 'package'
        Copy-Item (Join-Path $package 'pnpm-lock.dist.yaml') (Join-Path $package 'pnpm-lock.yaml')
        $null = New-Item (Split-Path -Parent $install) -ItemType Directory -Force
        if (Test-Path $install) { throw 'The MCP install folder already exists without a lockfile. Inspect it before replacing it.' }
        Move-Item $package $install
    }
    Push-Location $install
    try {
        if ($PrepareOnly) {
            if (!(Test-Path 'packages/server/dist/index.js') -or !(Test-Path 'packages/plugin/dist/manifest.json') -or
                !(Test-Path 'packages/plugin/node_modules/vite/bin/vite.js') -or !(Test-Path 'packages/server/node_modules/ws')) {
                npm.cmd exec --yes --package=pnpm@12.21.0 -- pnpm -r install --frozen-lockfile
                if ($LASTEXITCODE -ne 0) { throw 'Could not install Penpot MCP dependencies.' }
                npm.cmd exec --yes --package=pnpm@12.21.0 -- pnpm run build
                if ($LASTEXITCODE -ne 0) { throw 'Could not build Penpot MCP.' }
            }
            return
        }
        # Invoke pnpm through npm explicitly to avoid the upstream npx command parsing issue on Windows.
        npm.cmd exec --yes --package=pnpm@12.21.0 -- pnpm run bootstrap
        if ($LASTEXITCODE -ne 0) { throw 'Penpot MCP exited before startup or encountered a runtime error.' }
    } finally { Pop-Location }
} finally {
    foreach ($entry in $previous.GetEnumerator()) { [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value, 'Process') }
    $env:Path = $previousPath
}
