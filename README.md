# File Watcher Service

A Windows Service that monitors a scanner output folder and automatically uploads new files to SharePoint.

## Overview

This service runs on a Windows file server and watches a specified folder (and optionally its subfolders) for new files. When a file is fully written (not just created or partially written), the service calls an existing SharePoint upload DLL to copy the file to SharePoint.

## Features

- **File System Monitoring**: Uses `FileSystemWatcher` to monitor file creation and changes
- **Write Completion Detection**: Waits for files to be fully written before processing (configurable delay)
- **SharePoint Integration**: Calls existing DLL for upload functionality
- **Windows Service**: Runs automatically on server boot
- **Comprehensive Logging**: Detailed logging to Windows Event Log
- **Error Handling**: Robust error handling with retry logic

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

This will create a self-contained executable in `FileWatcherService\bin\Release\net8.0\win-x64\publish\`

### 2. Configure the Service

Edit `appsettings.json` in the publish directory:

```json
{
  "FileWatcher": {
    "WatchPath": "C:\\ScannerOutput",
    "IncludeSubdirectories": true,
    "FileWriteDelayMs": 5000
  },
  "SharePoint": {
    "UploaderType": "DirectAPI",
    "TenantId": "your-tenant-id",
    "ClientId": "your-client-id",
    "ClientSecret": "your-client-secret",
    "SiteUrl": "https://yourtenant.sharepoint.com/sites/yoursite",
    "LibraryName": "Documents"
  }
}
```

- `WatchPath`: The folder to monitor for new files
- `IncludeSubdirectories`: Whether to monitor subfolders
- `FileWriteDelayMs`: How long to wait after last write before processing (prevents processing incomplete files)
- `UploaderType`: "DirectAPI" (default) or "ETCStorageHelper"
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
- Install the service with automatic startup
- Start the service
- Display service status

## Uploader Types

The service supports two uploader implementations:

### Direct API Uploader (Default)
- Uses direct REST API calls to SharePoint
- No external dependencies
- Lightweight and fast
- Set `"UploaderType": "DirectAPI"` in appsettings.json

### ETCStorageHelper Uploader
- Uses the ETCStorageHelper .NET library
- Provides additional features like caching and background uploads
- More robust error handling and retry logic
- Set `"UploaderType": "ETCStorageHelper"` in appsettings.json

## Configuration

### appsettings.json

| Setting | Description | Default |
|---------|-------------|---------|
| `FileWatcher:WatchPath` | Folder to monitor | C:\temp |
| `FileWatcher:IncludeSubdirectories` | Monitor subfolders | true |
| `FileWatcher:FileWriteDelayMs` | Delay before processing files (ms) | 5000 |
| `SharePoint:UploaderType` | Uploader implementation ("DirectAPI" or "ETCStorageHelper") | DirectAPI |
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

Log levels can be configured in `appsettings.json` under the `Logging` section.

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
4. **Upload**: The service calls the configured uploader's `UploadAsync` method
5. **Error Handling**: Failed uploads are logged; temporary failures may be retried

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
- Ensure watch directory exists (service will create it if missing)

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
