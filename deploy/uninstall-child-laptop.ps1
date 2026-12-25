<#
.SYNOPSIS
    Stops and removes ParentalControlAgent Windows Service (Administrator only).
#>
$ServiceName = "ParentalControlAgent"
$InstallDir = "C:\Program Files\ParentalControlAgent"

Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
sc.exe delete $ServiceName | Out-Null

if (Test-Path $InstallDir) {
    Remove-Item -Recurse -Force $InstallDir
}

Write-Host "ParentalControlAgent service removed."
