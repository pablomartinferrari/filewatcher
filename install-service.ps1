# PowerShell script to install or upgrade the File Watcher Service
# Run this script as Administrator

param(
    [string]$ServiceName = "FileWatcherService",
    [string]$DisplayName = "File Watcher Service",
    [string]$Description = "Watches scanner output folder and uploads files to SharePoint",
    [switch]$Upgrade
)

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "Please run this script as Administrator" -ForegroundColor Red
    exit 1
}

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$serviceExePath = Join-Path $scriptDir "FileWatcherService\bin\Release\net10.0\win-x64\publish\FileWatcherService.exe"

if (-not (Test-Path $serviceExePath)) {
    Write-Host "Service executable not found. Please build and publish the service first." -ForegroundColor Red
    Write-Host "Run: .\build-and-publish.ps1" -ForegroundColor Yellow
    exit 1
}

function Set-ServiceRecovery {
    param([string]$Name)

    Write-Host "Configuring delayed automatic start..." -ForegroundColor Green
    sc.exe config $Name start= delayed-auto

    Write-Host "Configuring service recovery (restart on failure, including nonzero SERVICE_STOPPED)..." -ForegroundColor Green
    # Reset fail count after 1 day. Restart after 60s, then 60s, then 60s.
    sc.exe failure $Name reset= 86400 actions= restart/60000/restart/60000/restart/60000
    # failureflag 1 = also run recovery when the service exits with a nonzero Win32 code
    # (not only when the process crashes). Required so .NET StopHost is restarted.
    sc.exe failureflag $Name 1
    Show-ServiceRecovery -Name $Name
}

function Show-ServiceRecovery {
    param([string]$Name)

    Write-Host ""
    Write-Host "Verify recovery with:" -ForegroundColor Cyan
    Write-Host "  sc.exe qfailure $Name"
    Write-Host "  sc.exe qfailureflag $Name"
    Write-Host ""
    Write-Host "Current qfailure:" -ForegroundColor Cyan
    sc.exe qfailure $Name
    Write-Host "Current qfailureflag (expect FAILUREACTIONS_FLAG: TRUE / 1):" -ForegroundColor Cyan
    sc.exe qfailureflag $Name
}

$existingService = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue

if ($existingService -and $Upgrade) {
    Write-Host "Upgrading existing service '$ServiceName'..." -ForegroundColor Green
    if ($existingService.Status -ne "Stopped") {
        Write-Host "Stopping service..." -ForegroundColor Yellow
        Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 3
    }

    Set-ServiceRecovery -Name $ServiceName

    Write-Host "Starting service..." -ForegroundColor Green
    Start-Service -Name $ServiceName
}
else {
    if ($existingService) {
        Write-Host "Service '$ServiceName' already exists. Removing it first..." -ForegroundColor Yellow
        Stop-Service -Name $ServiceName -ErrorAction SilentlyContinue
        sc.exe delete $ServiceName | Out-Null
        Start-Sleep -Seconds 5
    }

    Write-Host "Installing service '$DisplayName'..." -ForegroundColor Green
    sc.exe create $ServiceName binPath= "`"$serviceExePath`"" DisplayName= "$DisplayName" start= delayed-auto | Out-Null

    if ($LASTEXITCODE -ne 0) {
        Write-Host "Failed to install service. Error code: $LASTEXITCODE" -ForegroundColor Red
        exit 1
    }

    sc.exe description $ServiceName "$Description" | Out-Null
    Set-ServiceRecovery -Name $ServiceName

    Write-Host "Starting service..." -ForegroundColor Green
    Start-Service -Name $ServiceName
}

Start-Sleep -Seconds 2
$service = Get-Service -Name $ServiceName
if ($service.Status -eq "Running") {
    Write-Host "Service is running successfully!" -ForegroundColor Green
} else {
    Write-Host "Service failed to start. Check the event logs for details." -ForegroundColor Red
}

$startType = (Get-CimInstance Win32_Service -Filter "Name='$ServiceName'").StartMode
Write-Host ""
Write-Host "Service Details:" -ForegroundColor Cyan
Write-Host "  Name: $ServiceName"
Write-Host "  Display Name: $DisplayName"
Write-Host "  Executable: $serviceExePath"
Write-Host "  Start type: $startType (expected: Auto / delayed-auto)"
Write-Host "  Recovery: restart after 60s on failure; failureflag=1 (nonzero SERVICE_STOPPED too)"
Write-Host "  Check:    sc.exe qfailure $ServiceName ; sc.exe qfailureflag $ServiceName"
Write-Host ""
Write-Host "To manage the service:" -ForegroundColor Cyan
Write-Host "  Start:  Start-Service -Name $ServiceName"
Write-Host "  Stop:   Stop-Service -Name $ServiceName"
Write-Host "  Status: Get-Service -Name $ServiceName"
Write-Host "  Logs:   Check Windows Event Viewer -> Windows Logs -> Application"
Write-Host "  Upgrade: .\install-service.ps1 -Upgrade"
Write-Host ""
Write-Host "Do not overwrite appsettings.json when copying a new publish folder." -ForegroundColor Yellow
Write-Host "The upload ledger lives in %ProgramData%\FileWatcherService\ledger.json and must be preserved." -ForegroundColor Yellow
