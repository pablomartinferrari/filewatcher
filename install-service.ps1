# PowerShell script to install the File Watcher Service
# Run this script as Administrator

param(
    [string]$ServiceName = "FileWatcherService",
    [string]$DisplayName = "File Watcher Service",
    [string]$Description = "Watches scanner output folder and uploads files to SharePoint"
)

# Check if running as administrator
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "Please run this script as Administrator" -ForegroundColor Red
    exit 1
}

# Get the current directory
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$serviceExePath = Join-Path $scriptDir "FileWatcherService\bin\Release\net10.0\win-x64\publish\FileWatcherService.exe"

# Check if the service executable exists
if (-not (Test-Path $serviceExePath)) {
    Write-Host "Service executable not found. Please build and publish the service first." -ForegroundColor Red
    Write-Host "Run: dotnet publish -c Release -r win-x64 --self-contained" -ForegroundColor Yellow
    exit 1
}

# Check if service already exists
$existingService = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($existingService) {
    Write-Host "Service '$ServiceName' already exists. Removing it first..." -ForegroundColor Yellow
    Stop-Service -Name $ServiceName -ErrorAction SilentlyContinue
    sc.exe delete $ServiceName
    Start-Sleep -Seconds 5
}

# Install the service
Write-Host "Installing service '$DisplayName'..." -ForegroundColor Green
$installResult = sc.exe create $ServiceName binPath= "$serviceExePath" DisplayName= "$DisplayName" start= auto

if ($LASTEXITCODE -eq 0) {
    Write-Host "Service installed successfully!" -ForegroundColor Green

    # Set service description
    sc.exe description $ServiceName "$Description"

    # Start the service
    Write-Host "Starting service..." -ForegroundColor Green
    Start-Service -Name $ServiceName

    # Verify service is running
    Start-Sleep -Seconds 2
    $service = Get-Service -Name $ServiceName
    if ($service.Status -eq "Running") {
        Write-Host "Service is running successfully!" -ForegroundColor Green
    } else {
        Write-Host "Service failed to start. Check the event logs for details." -ForegroundColor Red
    }
} else {
    Write-Host "Failed to install service. Error code: $LASTEXITCODE" -ForegroundColor Red
    exit 1
}

Write-Host ""
Write-Host "Service Details:" -ForegroundColor Cyan
Write-Host "  Name: $ServiceName"
Write-Host "  Display Name: $DisplayName"
Write-Host "  Executable: $serviceExePath"
Write-Host ""
Write-Host "To manage the service:" -ForegroundColor Cyan
Write-Host "  Start:  Start-Service -Name $ServiceName"
Write-Host "  Stop:   Stop-Service -Name $ServiceName"
Write-Host "  Status: Get-Service -Name $ServiceName"
Write-Host "  Logs:   Check Windows Event Viewer -> Windows Logs -> Application"




