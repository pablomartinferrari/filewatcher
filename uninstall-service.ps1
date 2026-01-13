# PowerShell script to uninstall the File Watcher Service
# Run this script as Administrator

param(
    [string]$ServiceName = "FileWatcherService"
)

# Check if running as administrator
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "Please run this script as Administrator" -ForegroundColor Red
    exit 1
}

# Check if service exists
$service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if (-not $service) {
    Write-Host "Service '$ServiceName' does not exist." -ForegroundColor Yellow
    exit 0
}

# Stop the service if it's running
if ($service.Status -ne "Stopped") {
    Write-Host "Stopping service '$ServiceName'..." -ForegroundColor Yellow
    Stop-Service -Name $ServiceName -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
}

# Delete the service
Write-Host "Uninstalling service '$ServiceName'..." -ForegroundColor Green
$result = sc.exe delete $ServiceName

if ($LASTEXITCODE -eq 0) {
    Write-Host "Service uninstalled successfully!" -ForegroundColor Green
} else {
    Write-Host "Failed to uninstall service. You may need to restart and try again." -ForegroundColor Red
    exit 1
}




