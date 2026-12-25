<#
.SYNOPSIS
    Installs ParentalControlAgent as a tamper-resistant Windows Service on the child's laptop.
    Run this script in an Administrator PowerShell prompt.
#>
$ErrorActionPreference = "Stop"

$InstallDir = "C:\Program Files\ParentalControlAgent"
$DataDir = "C:\ProgramData\ParentalControlAgent"
$ServiceName = "ParentalControlAgent"
$RootDir = Split-Path -Parent $PSScriptRoot

Write-Host "Publishing Agent.Service and Agent.LockUI (Release)..."
dotnet publish "$RootDir\src\Agent.Service\Agent.Service.csproj" -c Release -o $InstallDir --no-self-contained
dotnet publish "$RootDir\src\Agent.LockUI\Agent.LockUI.csproj" -c Release -o $InstallDir --no-self-contained

New-Item -Path $DataDir -ItemType Directory -Force | Out-Null

# Lock down ProgramData folder so a Standard User child cannot edit/delete SQLite or config
icacls $DataDir /inheritance:r | Out-Null
icacls $DataDir /grant:r "SYSTEM:(OI)(CI)F" "Administrators:(OI)(CI)F" | Out-Null

# Stop and remove existing service if upgrading
$existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($existing) {
    Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
    sc.exe delete $ServiceName | Out-Null
    Start-Sleep -Seconds 2
}

$binPath = "`"$InstallDir\Agent.Service.exe`" --prod"
New-Service -Name $ServiceName -BinaryPathName $binPath -DisplayName "Parental Control Agent" -StartupType Automatic -Description "Family safety monitoring and remote lock service." | Out-Null

# Auto-restart if terminated
sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/5000/restart/5000 | Out-Null

Start-Service -Name $ServiceName

Write-Host "ParentalControlAgent installed and started!"
Write-Host "IMPORTANT: Make sure your child uses a Standard Windows Account (not Administrator) so they cannot stop or uninstall this service."
