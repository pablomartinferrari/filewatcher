# Deploy a new self-contained build into an EXISTING service folder.
# Does not change the service logon account or binPath.
# Run as Administrator after .\build-and-publish.ps1
#
# Examples (ETCROM-FILE2016):
#   .\deploy-to-existing.ps1 -ServiceName FileWatcherService -TargetDir C:\FileWatcher
#   .\deploy-to-existing.ps1 -ServiceName LabScannerSharepointExport -TargetDir C:\migration\publish

param(
    [Parameter(Mandatory = $true)]
    [string]$ServiceName,

    [Parameter(Mandatory = $true)]
    [string]$TargetDir,

    [string]$PublishDir = ""
)

$ErrorActionPreference = "Stop"

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "Please run this script as Administrator" -ForegroundColor Red
    exit 1
}

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
if ([string]::IsNullOrWhiteSpace($PublishDir)) {
    $PublishDir = Join-Path $scriptDir "FileWatcherService\bin\Release\net10.0\win-x64\publish"
}

if (-not (Test-Path $PublishDir)) {
    Write-Host "Publish folder not found: $PublishDir" -ForegroundColor Red
    Write-Host "Run: .\build-and-publish.ps1" -ForegroundColor Yellow
    exit 1
}

if (-not (Test-Path $TargetDir)) {
    Write-Host "Target directory does not exist: $TargetDir" -ForegroundColor Red
    exit 1
}

$service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if (-not $service) {
    Write-Host "Windows service '$ServiceName' was not found." -ForegroundColor Red
    exit 1
}

$cim = Get-CimInstance Win32_Service -Filter "Name='$ServiceName'"
$binPath = ($cim.PathName -replace '^"', '' -replace '"$', '')
$binDir = Split-Path -Parent $binPath
$targetFull = (Resolve-Path $TargetDir).Path
if ($binDir -and ((Resolve-Path $binDir).Path -ne $targetFull)) {
    Write-Host "Warning: service binPath directory is '$binDir', TargetDir is '$targetFull'." -ForegroundColor Yellow
    Write-Host "This script will copy into TargetDir and will not change binPath or the logon account." -ForegroundColor Yellow
}

Write-Host "Stopping '$ServiceName'..." -ForegroundColor Yellow
if ($service.Status -ne "Stopped") {
    Stop-Service -Name $ServiceName -Force
    $service.WaitForStatus("Stopped", [TimeSpan]::FromSeconds(60))
}

$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
$backupDir = "$targetFull-backup-$stamp"
Write-Host "Backing up $targetFull -> $backupDir" -ForegroundColor Green
Copy-Item -Path $targetFull -Destination $backupDir -Recurse -Force

Write-Host "Copying publish output into $targetFull" -ForegroundColor Green
Write-Host "  Preserving: appsettings.json, ETCStorageHelper.dll, *.dll.config" -ForegroundColor Cyan
Write-Host "  Skipping:   deploy-to-existing.ps1 (if staged in PublishDir)" -ForegroundColor Cyan

Get-ChildItem -Path $PublishDir -Force | ForEach-Object {
    $name = $_.Name
    if ($name -eq "appsettings.json") { return }
    if ($name -eq "ETCStorageHelper.dll") { return }
    if ($name -like "*.dll.config") { return }
    if ($name -eq "deploy-to-existing.ps1") { return }

    $dest = Join-Path $targetFull $name
    if ($_.PSIsContainer) {
        Copy-Item -Path $_.FullName -Destination $dest -Recurse -Force
    }
    else {
        Copy-Item -Path $_.FullName -Destination $dest -Force
    }
}

Write-Host "Applying delayed-auto start and restart-on-failure (logon/binPath unchanged)..." -ForegroundColor Green
sc.exe config $ServiceName start= delayed-auto
sc.exe failure $ServiceName reset= 86400 actions= restart/60000/restart/60000/restart/60000
# failureflag 1 = recovery also runs when the service stops with a nonzero Win32 exit code.
sc.exe failureflag $ServiceName 1
Write-Host ""
Write-Host "Verify recovery with: sc.exe qfailure $ServiceName ; sc.exe qfailureflag $ServiceName" -ForegroundColor Cyan
sc.exe qfailure $ServiceName
sc.exe qfailureflag $ServiceName

Write-Host "Starting '$ServiceName'..." -ForegroundColor Green
Start-Service -Name $ServiceName
Start-Sleep -Seconds 3
$service = Get-Service -Name $ServiceName
$cim = Get-CimInstance Win32_Service -Filter "Name='$ServiceName'"

Write-Host ""
Write-Host "Deploy finished." -ForegroundColor Cyan
Write-Host "  Service:    $ServiceName"
Write-Host "  Status:     $($service.Status)"
Write-Host "  Start:      $($cim.StartMode)"
Write-Host "  Logon:      $($cim.StartName)"
Write-Host "  BinPath:    $($cim.PathName)"
Write-Host "  TargetDir:  $targetFull"
Write-Host "  Backup:     $backupDir"
Write-Host ""
if ($service.Status -ne "Running") {
    Write-Host "Service is not running. Check Event Viewer -> Application." -ForegroundColor Red
    Write-Host "If the error is Access is denied, allow FileWatcherService.exe by path in ThreatLocker for SVC-SchTsk." -ForegroundColor Yellow
    exit 1
}

Write-Host "Merge these keys into the EXISTING appsettings.json if they are not already there:" -ForegroundColor Yellow
Write-Host '  FileWatcher:InstanceName, FileWatcher:LedgerPath, ApplicationInsights:ConnectionString, SharePoint:ClientSecretExpiryUtc, SharePoint:ClientSecret'
Write-Host "See docs/operations.md (two instances on ETCROM-FILE2016)."
