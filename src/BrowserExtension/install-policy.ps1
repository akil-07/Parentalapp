<#
.SYNOPSIS
    Configures Windows Registry Policies to force-install the Family Safety extension
    in Chrome and Edge (and enable Incognito monitoring) on the child's laptop.
.NOTES
    Run as Administrator on the child's laptop after packaging the extension (.crx + update.xml).
#>
param(
    [Parameter(Mandatory = $true)]
    [string]$ExtensionId,

    [Parameter(Mandatory = $true)]
    [string]$UpdateManifestUrl
)

$entry = "$ExtensionId;$UpdateManifestUrl"

$policyPaths = @(
    "HKLM:\SOFTWARE\Policies\Google\Chrome",
    "HKLM:\SOFTWARE\Policies\Microsoft\Edge"
)

foreach ($basePath in $policyPaths) {
    $forceListPath = Join-Path $basePath "ExtensionInstallForcelist"
    New-Item -Path $forceListPath -Force | Out-Null
    Set-ItemProperty -Path $forceListPath -Name "1" -Value $entry

    # Ensure Incognito/InPrivate is either monitored or disabled for safety
    New-Item -Path $basePath -Force | Out-Null
    Set-ItemProperty -Path $basePath -Name "IncognitoModeAvailability" -Value 1 -Type DWord
}

Write-Host "Extension force-install policy applied for Chrome and Edge."
