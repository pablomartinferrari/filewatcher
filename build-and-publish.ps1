# PowerShell script to build and publish the File Watcher Service

param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64"
)

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$projectPath = Join-Path $scriptDir "FileWatcherService\FileWatcherService.csproj"
$publishPath = Join-Path $scriptDir "FileWatcherService\bin\$Configuration\net10.0\$Runtime\publish"

Write-Host "Building and publishing File Watcher Service..." -ForegroundColor Green
Write-Host "Configuration: $Configuration" -ForegroundColor Cyan
Write-Host "Runtime: $Runtime" -ForegroundColor Cyan
Write-Host "Output path: $publishPath" -ForegroundColor Cyan
Write-Host ""

# Clean previous build
Write-Host "Cleaning previous build..." -ForegroundColor Gray
dotnet clean $projectPath

# Restore packages
Write-Host "Restoring packages..." -ForegroundColor Gray
dotnet restore $projectPath

# Build
Write-Host "Building project..." -ForegroundColor Gray
$buildResult = dotnet build $projectPath -c $Configuration --no-restore

if ($LASTEXITCODE -ne 0) {
    Write-Host "Build failed!" -ForegroundColor Red
    exit 1
}

# Publish
Write-Host "Publishing project..." -ForegroundColor Gray
$publishResult = dotnet publish $projectPath -c $Configuration -r $Runtime --self-contained -p:PublishSingleFile=true --no-build

if ($LASTEXITCODE -ne 0) {
    Write-Host "Publish failed!" -ForegroundColor Red
    exit 1
}

# Verify the output
if (Test-Path $publishPath) {
    $exePath = Join-Path $publishPath "FileWatcherService.exe"
    if (Test-Path $exePath) {
        $fileInfo = Get-Item $exePath
        Write-Host ""
        Write-Host "Publish successful!" -ForegroundColor Green
        Write-Host "Executable: $exePath" -ForegroundColor Cyan
        Write-Host "Size: $([math]::Round($fileInfo.Length / 1MB, 2)) MB" -ForegroundColor Cyan
        Write-Host ""
        Write-Host "Next steps:" -ForegroundColor Yellow
        Write-Host "1. Update appsettings.json if needed (in publish directory)"
        Write-Host "2. Run install-service.ps1 as Administrator to install and start the service"
    } else {
        Write-Host "Publish completed but executable not found at expected location!" -ForegroundColor Red
        exit 1
    }
} else {
    Write-Host "Publish completed but output directory not found!" -ForegroundColor Red
    exit 1
}
