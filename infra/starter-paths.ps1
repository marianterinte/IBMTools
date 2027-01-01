# Local path discovery for the launcher. The checkout root, not the terminal or package directory, is the base.
function Get-StarterLocalPath([string]$Root, [string]$Value) {
    if ([string]::IsNullOrWhiteSpace($Value)) { return }
    # Reject drive-relative (C:dir) and root-relative (\dir) values: they depend on the caller's location.
    if ([IO.Path]::IsPathRooted($Value) -and ![IO.Path]::IsPathFullyQualified($Value)) { return }
    try { return [IO.Path]::GetFullPath($Value, $Root) }
    catch [ArgumentException] { return }
    catch [IO.IOException] { return }
}

function Find-StarterTool([string]$Root, [string]$Name, [string]$Configured) {
    $path = Get-StarterLocalPath $Root $Configured
    if ($path -and (Test-Path -LiteralPath $path -PathType Leaf)) { return $path }
    return (Get-Command $Name -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
}

# Only probe the explicitly configured local endpoint, not whichever process happens to hold a port.
function Test-StarterPostgresEndpoint($Settings) {
    if ($Settings.PostgresHost -notin '127.0.0.1', 'localhost', '::1') { return $false }
    $port = 0
    if (![int]::TryParse([string]$Settings.PostgresPort, [ref]$port) -or $port -lt 1 -or $port -gt 65535) { return $false }
    $probe = $Settings.PostgresReadyPath
    if (!$probe) { $probe = (Get-Command pg_isready.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source }
    if (!$probe -or ![IO.Path]::IsPathFullyQualified($probe) -or !(Test-Path -LiteralPath $probe -PathType Leaf)) { return $false }
    $PSNativeCommandUseErrorActionPreference = $false
    & $probe -q -h $Settings.PostgresHost -p $port -t 3
    return $LASTEXITCODE -eq 0
}

# A PID alone can belong to another process after a restart.
function Get-StarterRecordedProcess([string]$Receipt) {
    if (!(Test-Path -LiteralPath $Receipt -PathType Leaf)) { return }
    $record = Get-Content -LiteralPath $Receipt -Raw | ConvertFrom-Json
    $process = Get-Process -Id ([int]$record.ProcessId) -ErrorAction SilentlyContinue
    if ($process -and $process.StartTime.ToUniversalTime() -eq ([datetimeoffset]$record.Started).UtcDateTime) { return $process }
}

function Find-StarterPreviewCheckout([string]$Root, [string]$Configured) {
    $path = Get-StarterLocalPath $Root $Configured
    if ($path -and (Test-Path -LiteralPath $path -PathType Container)) { return $path }
    if ($Configured -and ![IO.Path]::IsPathFullyQualified($Configured)) { return }

    # Look only at the dedicated local demo and the documented sibling clone. No disk scan or cloning.
    $candidates = @(
        foreach ($relative in '.local/DishRatingStarterDemo', '../DishRatingCODE') {
            $candidate = Get-StarterLocalPath $Root $relative
            if ($Configured -and (!$path -or (Split-Path -Leaf $candidate) -ne (Split-Path -Leaf $path))) { continue }
            if ((Test-Path -LiteralPath (Join-Path $candidate 'api/DishRating.Api.csproj') -PathType Leaf) -and
                (Test-Path -LiteralPath (Join-Path $candidate 'web/package.json') -PathType Leaf)) { $candidate }
        }
    )
    if ($candidates.Count -eq 1) { return $candidates[0] }
}

function Set-StarterProcessPaths([string]$Root, $Profile, [hashtable]$Environment) {
    $settings = @(
        @{ Section = 'AppPreview'; Key = 'Checkout'; Preview = $true }
        @{ Section = 'AppPreview'; Key = 'PodmanPath'; Tool = 'podman.exe' }
        @{ Section = 'Bootstrap'; Key = 'PodmanPath'; Tool = 'podman.exe' }
        @{ Section = 'Bootstrap'; Key = 'GitPath'; Tool = 'git.exe' }
        @{ Section = 'Bootstrap'; Key = 'RepositoryPath' }
        @{ Section = 'Bootstrap'; Key = 'FeatureRepositoryPath' }
    )
    foreach ($setting in $settings) {
        $section = $setting.Section
        $key = $setting.Key
        $name = "${section}__$key"
        $configured = if ($Environment.ContainsKey($name)) { $Environment[$name] }
            else { [Environment]::GetEnvironmentVariable($name) ?? $Profile.$section.$key }
        $path = if ($setting.Tool) { Find-StarterTool $Root $setting.Tool $configured }
            elseif ($setting.Preview) { Find-StarterPreviewCheckout $Root $configured }
            else { Get-StarterLocalPath $Root $configured }
        if ($path) { $Environment[$name] = $path }
    }
}
