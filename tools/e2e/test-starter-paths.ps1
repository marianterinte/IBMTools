#Requires -Version 7.4
# Tests path and batch dispatch in a temporary tree without starting Prism or touching the user's PATH.
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
. (Join-Path $repo 'infra/starter-paths.ps1')

function Assert-Equal($Expected, $Actual, [string]$Label) {
    if ($Expected -cne $Actual) { throw "$Label`: expected '$Expected', got '$Actual'." }
}

$temp = [IO.Directory]::CreateTempSubdirectory('prism-starter-test-')
Push-Location -LiteralPath $temp.FullName
try {
    $root = Join-Path $temp.FullName 'Prism checkout with spaces'
    $preview = Join-Path $root '.local\DishRatingStarterDemo'
    $sibling = Join-Path $temp.FullName 'DishRatingCODE'
    foreach ($dir in $preview, $sibling) {
        New-Item -ItemType Directory -Path (Join-Path $dir 'api'), (Join-Path $dir 'web') | Out-Null
        New-Item -ItemType File -Path (Join-Path $dir 'api/DishRating.Api.csproj'), (Join-Path $dir 'web/package.json') | Out-Null
        if ($dir -eq $preview) { Assert-Equal $preview (Find-StarterPreviewCheckout $root) 'Single demo checkout' }
    }
    Assert-Equal $null (Find-StarterPreviewCheckout $root) 'Ambiguous auto-discovery'
    Assert-Equal $sibling (Find-StarterPreviewCheckout $root '../DishRatingCODE') 'Explicit relative checkout'
    Assert-Equal $preview (Find-StarterPreviewCheckout $root (Join-Path $temp.FullName 'old/DishRatingStarterDemo')) 'Moved checkout'
    Assert-Equal $null (Find-StarterPreviewCheckout $root '.local/Missing') 'Do not replace an explicit missing relative checkout'
    Assert-Equal $null (Find-StarterPreviewCheckout $root (Join-Path $temp.FullName 'old/OtherRepo')) 'Do not guess a different preview checkout'
    Assert-Equal $null (Get-StarterLocalPath $root 'D:work') 'Drive-relative path'

    $environment = @{ AppPreview__Checkout = '.local/DishRatingStarterDemo'; Bootstrap__FeatureRepositoryPath = '.local/DedicatedRunner' }
    $profile = @{ AppPreview = @{ Checkout = '../DishRatingCODE' } }
    Set-StarterProcessPaths $root $profile $environment
    Assert-Equal $preview $environment.AppPreview__Checkout 'Explicit child environment takes precedence'
    Assert-Equal (Join-Path $root '.local\DedicatedRunner') $environment.Bootstrap__FeatureRepositoryPath 'Only resolve configured runner checkout'
    Assert-Equal $null $environment.Bootstrap__RepositoryPath 'No automatic runner selection'
    if (Get-Command git.exe -ErrorAction SilentlyContinue) {
        Assert-Equal (Get-Command git.exe -CommandType Application | Select-Object -First 1).Source `
            (Find-StarterTool $root 'git.exe' 'missing/git.exe') 'PATH fallback for relocated tool'
    }

    New-Item -ItemType Directory -Path (Join-Path $root 'infra') | Out-Null
    Copy-Item -LiteralPath (Join-Path $repo 'starter.bat') -Destination $root
    Copy-Item -LiteralPath (Join-Path $repo 'stopper.bat') -Destination $root
    @'
param([switch]$Stop)
if ($args.Count -ne 0) { exit 98 }
if ((Get-Location).Path -cne (Split-Path -Parent $PSScriptRoot)) { exit 99 }
if ($Stop) { exit 28 }
exit 27
'@ | Set-Content -LiteralPath (Join-Path $root 'infra/start-demo.ps1')
    & (Join-Path $root 'starter.bat')
    Assert-Equal 27 $LASTEXITCODE 'Batch runs without arguments from outside the checkout and preserves exit code'
    & (Join-Path $root 'stopper.bat')
    Assert-Equal 28 $LASTEXITCODE 'Stopper reaches the same checkout and requests shutdown'
    Write-Host 'Starter path and batch dispatch tests passed.'
} finally {
    Pop-Location
    $temp.Delete($true)
}
