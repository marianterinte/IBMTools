# Loaded by the registered Windows user's PowerShell profile.
function global:Invoke-DevPrismStart {
    if ($args.Count -eq 0) {
        $location = Get-Location
        $launcher = [Environment]::GetEnvironmentVariable('DEVPRISM_STARTER_BAT', 'User')
        if ($launcher -and $location.Provider.Name -eq 'FileSystem') {
            $checkout = Split-Path -Parent $launcher
            $parent = Split-Path -Parent $checkout
            if ($location.ProviderPath -eq $checkout -or $location.ProviderPath -eq $parent) {
                if (!(Test-Path -LiteralPath $launcher -PathType Leaf)) {
                    Write-Error 'The registered Prism checkout was moved. Register the launcher from the new checkout.'
                    return
                }
                & $launcher
                return
            }
        }
    }
    # Preserve ordinary PowerShell `start` calls outside the demo or with arguments.
    Microsoft.PowerShell.Management\Start-Process @args
}

Set-Alias -Name start -Value Invoke-DevPrismStart -Scope Global -Option AllScope -Force
