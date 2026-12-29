# File Watcher Service

A Windows Service that monitors a scanner output folder and automatically uploads new files to SharePoint through ETCStorageHelper (Microsoft Graph).

**Installing or upgrading tonight?** See **[docs/operations.md](docs/operations.md)** for install/upgrade, deploying into an existing service folder (`deploy-to-existing.ps1`), two instances on ETCROM-FILE2016, Application Insights, KQL alerts, Azure Arc, and secret rotation.

## Overview

This service runs on a Windows file server and watches a specified folder (and optionally its subfolders) for new files. When a file is fully written (not just created or partially written), the service uploads it to SharePoint. A durable on-disk ledger plus periodic catch-up means files that arrived during an outage are uploaded after restart. Heartbeats and metrics go to Azure Application Insights so the service can be watched without a VPN.

## Features

- **File System Monitoring**: Uses `FileSystemWatcher` to monitor file creation and changes
- **Write Completion Detection**: Waits for files to be fully written before processing (configurable delay)
- **Durable ledger**: Files seen, uploaded, and failed are persisted on disk with status, time, and error
- **Self-healing catch-up**: Startup and periodic reconcile (default 15 minutes) uploads missing/failed files without re-uploading successes
- **SharePoint Integration**: ETCStorageHelper / Microsoft Graph (app-only client secret). Do not use the DirectAPI REST uploader for production.
- **Windows Service**: Delayed automatic start, restart-on-failure, and `failureflag` so a nonzero stop is recovered
- **Share outages**: Unreachable UNC/DFS roots are retried (never created); `FileSystemWatcher` errors re-create the watcher and catch up
- **Azure observability**: OpenTelemetry → Application Insights (logs, traces, custom metrics, 1-minute heartbeat)
- **Credential health check**: Distinct `SharePointAuthFailure` log for expired secrets (`AADSTS7000222`)
- **Error Handling**: Bounded concurrency, exponential backoff, retries that survive process restart

## Prerequisites

- Windows Server (2008 R2 or later recommended)
- .NET Framework 4.6+
- ETCStorageHelper.dll (SharePoint upload library)

## Installation

### 1. Build the Service

Run the build script as Administrator:

```powershell
.\build-and-publish.ps1
```

This will create a self-contained executable in `FileWatcherService\bin\Release\net10.0\win-x64\publish\`

### 2. Configure the Service

Edit `appsettings.json` in the publish directory. **`.NET` allows `//` comments** in this file; existing production files may already have them.

```json
{
  "FileWatcher": {
    "WatchPath": "C:\\ScannerOutput",
    "IncludeSubdirectories": true,
    "FileWriteDelayMs": 5000
  },
  "SharePoint": {
    "UploaderType": "ETCStorageHelper",
    "TenantId": "your-tenant-id",
    "ClientId": "your-client-id",
    "ClientSecret": "YOUR_CLIENT_SECRET_HERE",
    "SiteUrl": "https://yourtenant.sharepoint.com/sites/yoursite",
    "LibraryName": "Documents"
  },
  "ApplicationInsights": {
    "ConnectionString": ""
  }
}
```

- `WatchPath`: The folder to monitor for new files
- `IncludeSubdirectories`: Whether to monitor subfolders
- `FileWriteDelayMs`: How long to wait after last write before processing (prevents processing incomplete files)
- `UploaderType`: `"ETCStorageHelper"` (required for app-only Graph). `"DirectAPI"` is leftover and is rejected by SharePoint for client-secret auth.
- `TenantId`: Azure AD tenant ID for SharePoint access
- `ClientId`: Azure AD app registration client ID
- `ClientSecret`: Azure AD app registration client secret
- `SiteUrl`: SharePoint site URL
- `LibraryName`: Document library name (default: "Documents")

### 3. Copy SharePoint DLL

Copy your SharePoint upload DLL to the publish directory.

### 4. Install the Service

Run the installation script as Administrator:

```powershell
.\install-service.ps1
```

This will:
- Install the service with **delayed automatic** startup
- Configure **restart on failure**
- Start the service
- Display service status

Upgrade an existing install with `.\install-service.ps1 -Upgrade` after copying new binaries (keep `appsettings.json` and the ledger). Full steps: [docs/operations.md](docs/operations.md).

## Uploader Types

Production must use **ETCStorageHelper** (Microsoft Graph, app-only). The DirectAPI / `SharePointUploader.cs` REST path is not used for new work: SharePoint rejects app-only client secrets on that route.

## Configuration

### appsettings.json

| Setting | Description | Default |
|---------|-------------|---------|
| `FileWatcher:WatchPath` | Folder to monitor | C:\temp |
| `FileWatcher:IncludeSubdirectories` | Monitor subfolders | true |
| `FileWatcher:FileWriteDelayMs` | Delay before processing files (ms) | 5000 |
| `FileWatcher:LedgerPath` | Durable tracking file | `%ProgramData%\FileWatcherService\ledger.json` |
| `FileWatcher:ReconcileIntervalMinutes` | Catch-up scan interval | 15 |
| `FileWatcher:MaxConcurrentUploads` | Backlog throttle | 2 |
| `FileWatcher:SkipIfExistsInSharePoint` | Skip upload when Graph says the file exists | false |
| `SharePoint:UploaderType` | Uploader implementation (use `ETCStorageHelper`) | ETCStorageHelper |
| `ApplicationInsights:ConnectionString` | Azure Monitor connection string (optional) | |
| `SharePoint:TenantId` | Azure AD tenant ID | |
| `SharePoint:ClientId` | Azure AD app registration client ID | |
| `SharePoint:ClientSecret` | Azure AD app registration client secret | |
| `SharePoint:SiteUrl` | SharePoint site URL | |
| `SharePoint:LibraryName` | Document library name | Documents |
| `SharePoint:UserId` | User ID for SharePoint operations | FileWatcherService |
| `SharePoint:UserName` | User name for SharePoint operations | File Watcher Service |
| `SharePoint:ApplicationName` | Application name for logging | File Watcher Service |

### App.config

The service reads SharePoint configuration from `App.config`:

```xml
<appSettings>
  <add key="ETCStorage.Commercial.TenantId" value="your-tenant-id"/>
  <add key="ETCStorage.Commercial.ClientId" value="your-client-id"/>
  <add key="ETCStorage.Commercial.ClientSecret" value="your-client-secret"/>
  <add key="ETCStorage.Commercial.SiteUrl" value="https://yourtenant.sharepoint.com/"/>
  <add key="ETCStorage.Commercial.LibraryName" value="Documents"/>
</appSettings>
```

### Logging

The service logs to:
- Windows Event Log (Application)
- Console (when run interactively)
- Azure Application Insights (when `ApplicationInsights:ConnectionString` or `APPLICATIONINSIGHTS_CONNECTION_STRING` is set)

Log levels can be configured in `appsettings.json` under the `Logging` section. Alert KQL and heartbeat details: [docs/operations.md](docs/operations.md).

## Service Management

### Check Status
```powershell
Get-Service -Name FileWatcherService
```

### Start Service
```powershell
Start-Service -Name FileWatcherService
```

### Stop Service
```powershell
Stop-Service -Name FileWatcherService
```

### Uninstall Service
```powershell
.\uninstall-service.ps1
```

## How It Works

1. **File Detection**: The service monitors the specified folder using `FileSystemWatcher`
2. **Write Completion**: When a file is created/changed, it's added to a pending queue
3. **Processing Delay**: After the configured delay with no further changes, the file is considered complete
4. **Ledger**: The file is recorded on disk (pending / uploaded / failed)
5. **Upload**: ETCStorageHelper uploads via Microsoft Graph; success is not assumed until the library callback succeeds
6. **Catch-up**: Startup and periodic reconcile upload anything the watcher missed or that previously failed
7. **Error Handling**: Failures are persisted and retried with backoff; auth errors are logged as `SharePointAuthFailure`

## DLL Requirements

Your SharePoint DLL must expose a class with a method matching this signature:

```csharp
public async Task UploadAsync(string localFilePath)
```

The DLL should handle:
- SharePoint authentication
- File upload logic
- Error handling and retries
- Logging (optional, as the service also logs)

## Troubleshooting

### Service Won't Start
- Check Windows Event Log for error details
- Verify DLL path is correct
- Ensure watch directory exists. **Local** paths may be created if missing; **UNC/DFS** roots are never created — the service waits and retries
- Confirm recovery: `sc.exe qfailure FileWatcherService` and `sc.exe qfailureflag FileWatcherService` (expect flag 1)
- On ETC servers, **ThreatLocker** must allow `FileWatcherService.exe` **by path** for the service account **SVC-SchTsk**. Otherwise start fails with **Access is denied**.

### Files Not Uploading
- Check service logs in Event Viewer
- Verify SharePoint DLL is working correctly
- Test DLL independently with a sample file

### Performance Issues
- Adjust `FileWriteDelayMs` (longer = fewer false positives, slower processing)
- Monitor system resources
- Consider excluding busy directories

## Development

### Project Structure
```
FileWatcherService/
├── FileWatcherService.csproj
├── Program.cs                 # Service entry point
├── FileWatcher.cs             # Main file watching logic
├── SharePointUploadService.cs # DLL wrapper
├── ISharePointUploader.cs     # DLL interface
└── appsettings.json           # Configuration
```

### Building from Source
```bash
cd FileWatcherService
dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true
```

## License

This project is provided as-is for educational and operational use.
