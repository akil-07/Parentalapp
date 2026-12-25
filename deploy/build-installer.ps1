<#
.SYNOPSIS
    Builds a self-contained, zero-prerequisite installer folder for the child's Windows laptop.
    Output: dist\KidsLaptopInstaller\
#>
$ErrorActionPreference = "Stop"

$RootDir = Split-Path -Parent $PSScriptRoot
$OutDir = Join-Path $RootDir "dist\KidsLaptopInstaller"
$BinDir = Join-Path $OutDir "bin"

if (Test-Path $OutDir) { Remove-Item -Recurse -Force $OutDir }
New-Item -Path $BinDir -ItemType Directory -Force | Out-Null

Write-Host "Publishing self-contained win-x64 Agent.Service..."
dotnet publish "$RootDir\src\Agent.Service\Agent.Service.csproj" -c Release -r win-x64 --self-contained true -o $BinDir

Write-Host "Publishing self-contained win-x64 Agent.LockUI..."
dotnet publish "$RootDir\src\Agent.LockUI\Agent.LockUI.csproj" -c Release -r win-x64 --self-contained true -o $BinDir

Copy-Item "$PSScriptRoot\Install-KidsLaptop.ps1" "$OutDir\Install-KidsLaptop.ps1" -Force
Copy-Item "$PSScriptRoot\Install-KidsLaptop.bat" "$OutDir\Install-KidsLaptop.bat" -Force
Copy-Item "$PSScriptRoot\uninstall-child-laptop.ps1" "$OutDir\Uninstall-KidsLaptop.ps1" -Force
Copy-Item "$PSScriptRoot\Uninstall-KidsLaptop.bat" "$OutDir\Uninstall-KidsLaptop.bat" -Force
Copy-Item -Recurse "$RootDir\src\BrowserExtension" "$OutDir\BrowserExtension" -Force

Write-Host ""
Write-Host "SUCCESS! Installer package created at:"
Write-Host "  $OutDir"
Write-Host "Copy that folder to your child's laptop and right-click Install-KidsLaptop.ps1 -> Run with PowerShell (as Administrator)."
