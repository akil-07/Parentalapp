<#
.SYNOPSIS
    One-step Administrator installer for the child's laptop.
    - Installs ParentalControlAgent as an unkillable LocalSystem Windows Service
    - Locks down ProgramData ACLs so a Standard User child cannot tamper with logs or config
    - Disables Chrome/Edge Incognito & InPrivate modes via Windows Policy
    - Optionally creates a Standard User account for the child
#>
param(
    [string]$DeviceId = "KID-LAPTOP",
    [string]$DeviceName = "Kids Laptop",
    [int]$DailyLimitMinutes = 240
)

$ErrorActionPreference = "Stop"

# Ensure running as Administrator
$isAdmin = ([Security.Principal.WindowsPrincipal] [Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Host "Restarting installer as Administrator..."
    Start-Process powershell -Verb RunAs -ArgumentList "-ExecutionPolicy Bypass -File `"$PSCommandPath`""
    exit
}

Write-Host "=== Guardian Family Control — Kid's Laptop Installer ===" -ForegroundColor Cyan

$FirebasePassword = Read-Host "Enter your Firebase parent password (for akilsudhagar7@gmail.com)"
$OfflinePin = Read-Host "Set a Parent Offline Emergency PIN (e.g. 4829)"
$CreateKidUser = Read-Host "Create a Standard (non-admin) Windows account named 'Kid'? (y/n)"

$InstallDir = "C:\Program Files\ParentalControlAgent"
$DataDir = "C:\ProgramData\ParentalControlAgent"
$ServiceName = "ParentalControlAgent"
$SourceBin = Join-Path $PSScriptRoot "bin"

if (-not (Test-Path $SourceBin)) {
    throw "Missing 'bin' folder. Run deploy\build-installer.ps1 first."
}

# 1. Stop existing service if present
$existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($existing) {
    Write-Host "Stopping existing service..."
    Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
    sc.exe delete $ServiceName | Out-Null
    Start-Sleep -Seconds 2
}

# 2. Copy binaries to Program Files (protected from Standard Users)
Write-Host "Installing binaries to $InstallDir..."
New-Item -Path $InstallDir -ItemType Directory -Force | Out-Null
Copy-Item "$SourceBin\*" $InstallDir -Recurse -Force

# 3. Create locked-down ProgramData directory and write appsettings.json
New-Item -Path $DataDir -ItemType Directory -Force | Out-Null
$configObj = @{
    Logging = @{
        LogLevel = @{
            Default = "Information"
            "Microsoft.Hosting.Lifetime" = "Warning"
        }
    }
    Agent = @{
        DeviceId = $DeviceId
        DeviceName = $DeviceName
        FirebaseDatabaseUrl = "https://my-kids-208c7-default-rtdb.asia-southeast1.firebasedatabase.app"
        FirebaseEmail = "akilsudhagar7@gmail.com"
        FirebaseApiKey = "AIzaSyB72nXahsyGCXuJWMMpC6H_W1qVGtZL7Iw"
        FirebasePassword = $FirebasePassword
        DailyLimitMinutes = $DailyLimitMinutes
    }
}
$configObj | ConvertTo-Json -Depth 4 | Set-Content -Path "$DataDir\appsettings.json" -Encoding UTF8

# Set Offline PIN in SQLite buffer
& "$InstallDir\Agent.Service.exe" --prod --set-pin $OfflinePin

# Lock down ProgramData ACLs: SYSTEM and Administrators ONLY
icacls $DataDir /inheritance:r | Out-Null
icacls $DataDir /grant:r "SYSTEM:(OI)(CI)F" "Administrators:(OI)(CI)F" | Out-Null

# 4. Disable Chrome & Edge Incognito/InPrivate modes via Windows Policy
$policyPaths = @(
    "HKLM:\SOFTWARE\Policies\Google\Chrome",
    "HKLM:\SOFTWARE\Policies\Microsoft\Edge"
)
foreach ($p in $policyPaths) {
    New-Item -Path $p -Force | Out-Null
    Set-ItemProperty -Path $p -Name "IncognitoModeAvailability" -Value 1 -Type DWord
}

# 5. Install and start LocalSystem Windows Service with auto-restart
$binPath = "`"$InstallDir\Agent.Service.exe`" --prod"
New-Service -Name $ServiceName -BinaryPathName $binPath -DisplayName "Parental Control Agent" -StartupType Automatic -Description "Family safety monitoring and remote lock service." | Out-Null
sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/5000/restart/5000 | Out-Null
Start-Service -Name $ServiceName

# 6. Optional: Create Standard User account for the child
if ($CreateKidUser -match "^[yY]") {
    $kidPass = Read-Host "Enter Windows login password for 'Kid' account (leave blank for no password)"
    $existingUser = Get-LocalUser -Name "Kid" -ErrorAction SilentlyContinue
    if (-not $existingUser) {
        if ([string]::IsNullOrEmpty($kidPass)) {
            New-LocalUser -Name "Kid" -NoPassword -FullName "Kid" -Description "Child Standard Account" | Out-Null
        } else {
            $secPass = ConvertTo-SecureString $kidPass -AsPlainText -Force
            New-LocalUser -Name "Kid" -Password $secPass -FullName "Kid" -Description "Child Standard Account" | Out-Null
        }
        Add-LocalGroupMember -Group "Users" -Member "Kid" -ErrorAction SilentlyContinue
        Write-Host "Created Standard User account 'Kid'." -ForegroundColor Green
    } else {
        Write-Host "User 'Kid' already exists."
    }
}

Write-Host ""
Write-Host "INSTALLATION COMPLETE!" -ForegroundColor Green
Write-Host "Service '$ServiceName' is running as SYSTEM and will auto-start on every boot."
Write-Host "Make sure your child logs into a Standard User account (not your Administrator account)."
Read-Host "Press Enter to close"
