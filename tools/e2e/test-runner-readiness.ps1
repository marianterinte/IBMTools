#Requires -Version 7.4
# Contract: docs/livrare.md. Verify the isolated runner probe used before accepting implementation.
# Runs the production probe against the two already-installed runner images. No pulls, mounts, or provider requests.
param([string]$NodeImage)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$bootstrap = Get-Content -Raw -LiteralPath (Join-Path $root 'src/DevPrism.Api/Ai/DotNetReactBootstrap.cs')
$feature = Get-Content -Raw -LiteralPath (Join-Path $root 'src/DevPrism.Api/Ai/DishRatingFeature.cs')
$sdk = [regex]::Match($bootstrap, 'mcr\.microsoft\.com/dotnet/sdk@sha256:[a-f0-9]{64}').Value
$probe = [regex]::Match($feature, '(?s)const string probe = """\s*(.*?)\s*""";').Groups[1].Value.Replace("`r", '')
$block = [regex]::Match($bootstrap, '(?s)RunnerIsolation\s*=\s*\[(.*?)\];').Groups[1].Value
$isolation = @([regex]::Matches($block, '"([^"]+)"') | ForEach-Object { $_.Groups[1].Value })
if (!$NodeImage) {
    $settings = Join-Path $root '.local/starter.settings.json'
    $NodeImage = $env:Bootstrap__NodeImage
    if (!$NodeImage -and (Test-Path -LiteralPath $settings)) {
        $NodeImage = (Get-Content -LiteralPath $settings -Raw | ConvertFrom-Json).Bootstrap.NodeImage
    }
}
if (!$sdk -or !$probe -or $NodeImage -cnotmatch '\A[a-f0-9]{64}\z' -or $isolation -notcontains '--ulimit=nproc=256:256') {
    throw 'Expected the pinned .NET SDK, the configured Node image and the production isolation probe.'
}
$rootless = podman.exe --connection podman-machine-default info --format '{{.Host.Security.Rootless}}'
if ($LASTEXITCODE -ne 0 -or $rootless -cne 'true') { throw 'The wizard requires a working rootless Podman connection.' }
foreach ($image in $sdk, $NodeImage) {
    $output = podman.exe --connection podman-machine-default run --rm --pull=never @isolation --timeout=8 --entrypoint=sh $image -c $probe
    if ($LASTEXITCODE -ne 0 -or $output -cne 'Prism runner ready') { throw 'Installed image failed the production probe.' }
    # An artificially lower limit can prevent crun from starting at all on a busy shared UID.
    $negative = $probe.Replace('$3 == 256 && $4 == 256', '$3 == 255 && $4 == 255')
    if ($negative -ceq $probe) { throw 'The negative control did not change the probe expectation.' }
    podman.exe --connection podman-machine-default run --rm --pull=never @isolation --timeout=8 --entrypoint=sh $image -c $negative
    if ($LASTEXITCODE -ne 1) { throw 'Probe did not reject the wrong process limit.' }
}
Write-Host 'Production readiness probe passed on .NET and Node and rejected the wrong process limit on each image.'
