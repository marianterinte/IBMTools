# Spec: Documentation V2.0/09-demo-echipa.md. Provision the shared demo project without starting Prism.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][guid] $ProjectId,
    [string] $PublishDirectory = '.local/publish',
    [switch] $CreateProject,
    [switch] $SimplePasswords
)

$ErrorActionPreference = 'Stop'
if ($ProjectId -eq [guid]::Empty -or [string]::IsNullOrWhiteSpace($env:ConnectionStrings__DevPrism)) {
    throw 'Select the dedicated demo project and supply the private Prism connection string first.'
}
$package = (Resolve-Path -LiteralPath $PublishDirectory).Path
if (-not (Test-Path -LiteralPath (Join-Path $package 'DevPrism.Api.dll') -PathType Leaf)) {
    throw 'The Prism publish directory does not contain DevPrism.Api.dll.'
}
if ($SimplePasswords -and $CreateProject) { throw 'Simple passwords require an existing dedicated demo project.' }
$previousId = $env:DemoAuth__ProjectId
$previousCreate = $env:DemoAuth__CreateProject
$previousSimple = $env:DemoAuth__SimplePasswords
Push-Location -LiteralPath $package
try {
    $env:DemoAuth__ProjectId = $ProjectId.ToString('D')
    $env:DemoAuth__CreateProject = $CreateProject.IsPresent.ToString()
    $env:DemoAuth__SimplePasswords = $SimplePasswords.IsPresent.ToString()
    dotnet DevPrism.Api.dll --seed-demo
    if ($LASTEXITCODE -ne 0) { throw 'Prism demo provisioning failed.' }
} finally {
    $env:DemoAuth__ProjectId = $previousId
    $env:DemoAuth__CreateProject = $previousCreate
    $env:DemoAuth__SimplePasswords = $previousSimple
    Pop-Location
}
