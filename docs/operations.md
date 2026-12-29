# File Watcher Service — install, upgrade, and Azure operations

This service runs on an on-prem Windows file server. It watches a scanner folder, uploads files to SharePoint through ETCStorageHelper (Microsoft Graph, app-only client secret), and reports health to Azure Application Insights so you do not need to VPN in to see whether uploads are working.

**Tonight on ETCROM-FILE2016:** merge the keys in [Two instances](#two-instances-on-etcrom-file2016), then [deploy into each existing folder](#deploy-into-an-existing-service-folder). Then [Application Insights](#create-application-insights-and-set-the-connection-string) and [per-instance alerts](#alert-queries).

## What changed (behavior)

- A durable **ledger** of files seen/uploaded/failed is stored on disk (`%ProgramData%\FileWatcherService\<instance>\ledger.json` by default). The last successful file, timestamps, and errors survive restarts. Each copy on the same server needs its own ledger and `InstanceName`.
- On **startup** and every **15 minutes** (configurable) the service reconciles the watch folder against the ledger and uploads anything missing or failed. Files already marked uploaded (same size and last-write time) are not re-uploaded.
- Uploads use **bounded concurrency** (default 2) with exponential backoff so a large backlog does not overwhelm Graph.
- Optional `SkipIfExistsInSharePoint` checks Graph before uploading.
- Logs, traces, and custom metrics go to Application Insights when a connection string is set. If it is empty, the service still runs.
- A **FileWatcherHeartbeat** event is logged every minute (backlog, last success, last error, **share health**).
- A Graph **health check** runs every 5 minutes and logs **SharePointAuthFailure** for expired secrets (`AADSTS7000222`).
- An unreachable UNC/DFS watch root **does not kill the process**. The service retries with backoff, reports `healthOk=False`, and re-creates the watcher when the share returns. It **never creates** a missing UNC/DFS root (local paths may still be created).
- The Windows service is **delayed-auto** and **restarts on failure**, including nonzero `SERVICE_STOPPED` when `sc.exe failureflag … 1` is set.

Do **not** use `SharePointUploader.cs` / `UploaderType: DirectAPI` for production. SharePoint rejects app-only client secrets on that REST path. Keep `UploaderType` as `ETCStorageHelper`.

Production on **ETCROM-FILE2016** runs **two copies** of this service. They share one Application Insights resource, so each copy **must** have its own `FileWatcher:InstanceName` and `FileWatcher:LedgerPath`. See [Two instances on ETCROM-FILE2016](#two-instances-on-etcrom-file2016).

---

## Two instances on ETCROM-FILE2016

| Windows service name | Folder | Watch path | Set `InstanceName` to |
|---|---|---|---|
| `FileWatcherService` | `C:\FileWatcher` | `\\etcrom-file2016\data\Scanned Documents` | `FileWatcherService` |
| `LabScannerSharepointExport` | `C:\migration\publish` | `\\etlrom-dc1\lab\Scans` | `LabScannerSharepointExport` |

Deploy **into those existing folders**. Do not run `install-service.ps1` against them — that script recreates a service and can change `binPath`. Use [Deploy into an existing service folder](#deploy-into-an-existing-service-folder). On ETC servers, **ThreatLocker** must allow `FileWatcherService.exe` **by path** for the service account **SVC-SchTsk**, or the service fails to start with **Access is denied**.

Each instance must have its own ledger, for example:

- `C:\ProgramData\FileWatcherService\FileWatcherService\ledger.json`
- `C:\ProgramData\FileWatcherService\LabScannerSharepointExport\ledger.json`

If `LedgerPath` is omitted, the service defaults to `%ProgramData%\FileWatcherService\<InstanceName>\ledger.json`. Still set it explicitly so the two copies cannot share a file.

### Keys to add to each existing `appsettings.json`

Merge these into the **existing** file (do not replace the whole file). Keep `WatchPath`, `UploaderType`, `SiteUrl`, and `LibraryName` as they already are. Production `appsettings.json` files may contain `//` comments; `.NET` configuration allows them, so leave them in place.

```json
"FileWatcher": {
  "InstanceName": "FileWatcherService",
  "LedgerPath": "C:\\ProgramData\\FileWatcherService\\FileWatcherService\\ledger.json"
},
"SharePoint": {
  "ClientSecret": "PASTE_NEW_GRAPH_CLIENT_SECRET_HERE",
  "ClientSecretExpiryUtc": "2027-12-13T00:00:00Z"
},
"ApplicationInsights": {
  "ConnectionString": "InstrumentationKey=...;IngestionEndpoint=https://..."
}
```

For the lab copy, use `"InstanceName": "LabScannerSharepointExport"` and `"LedgerPath": "C:\\ProgramData\\FileWatcherService\\LabScannerSharepointExport\\ledger.json"`. Keep existing `SharePoint:FolderPath` (`ETL`) — the service now prefixes it so uploads go to `ETL/Scans/...`. The **main** instance (`FileWatcherService`) must leave `FolderPath` empty or omit it so paths stay `Scanned Documents/...`.

### Where to paste the new client secret (old vs new keys)

Old installs store scanner settings in `appsettings.json` and Graph secrets in `FileWatcherService.dll.config` (App.config):

| What | Old location | New location this version reads first |
|---|---|---|
| Watch folder | `FileWatcher:WatchPath` in `appsettings.json` | same |
| Uploader | `UploaderType` / `SharePoint:UploaderType` in `appsettings.json` | `SharePoint:UploaderType` (`ETCStorageHelper`) |
| Site / library | `SiteUrl` / `LibraryName` in `appsettings.json` (sometimes under `SharePoint`) | `SharePoint:SiteUrl`, `SharePoint:LibraryName` |
| Library folder prefix | `FolderPath` in `appsettings.json` or `ETCStorage.Commercial.FolderPath` | `SharePoint:FolderPath` (lab: `ETL`; main: omit or empty) |
| Tenant | `ETCStorage.Commercial.TenantId` in `FileWatcherService.dll.config` | `SharePoint:TenantId` |
| App (client) ID | `ETCStorage.Commercial.ClientId` in `FileWatcherService.dll.config` | `SharePoint:ClientId` |
| **Client secret** | **`ETCStorage.Commercial.ClientSecret`** in **`FileWatcherService.dll.config`** | **`SharePoint:ClientSecret`** in **`appsettings.json`** |

Paste the **new** Graph client secret into **`appsettings.json` → `SharePoint:ClientSecret`**. That is the key this version uses for health checks and uploads.

This build also falls back to `ETCStorage.Commercial.ClientSecret` in `FileWatcherService.dll.config` if `SharePoint:ClientSecret` is missing, so an old config still starts. Prefer putting the new secret in `appsettings.json` (`SharePoint:ClientSecret`) so it is obvious on the next rotation. The deploy script **does not overwrite** `appsettings.json`, `ETCStorageHelper.dll`, or `*.dll.config`.

---

## Share outages and Windows service recovery

Production on 26 Dec 2026 (lab copy): the watch root `\\etlrom-dc1\lab\Scans` disappeared. The service logged `Watch directory does not exist … Creating it.`, `CreateDirectory` threw `The network path was not found.`, `BackgroundServiceExceptionBehavior` stopped the host, and the process stayed down for ~11.5 hours.

**Why SCM did not restart it:** on **.NET 10** (before .NET 11), a `BackgroundService` that throws with `StopHost` stops the host and `IHost.Run()` completes **successfully** (exit code 0). `WindowsServiceLifetime` reports a graceful `SERVICE_STOPPED`. Recovery actions do not run unless:

1. The Win32 service exit code is **nonzero** (`ServiceBase.ExitCode` / `Environment.ExitCode`), and
2. `sc.exe failureflag <name> 1` is set (recover on nonzero stop, not only process crash).

.NET 11 makes `Run()` throw (nonzero process exit) but still signals a graceful stop first, so (1) and (2) remain required. This build sets a nonzero exit code on **true** fatal failures and keeps share/network errors **non-fatal**.

After deploy, as Administrator:

```powershell
sc.exe qfailure FileWatcherService
sc.exe qfailureflag FileWatcherService
sc.exe qfailure LabScannerSharepointExport
sc.exe qfailureflag LabScannerSharepointExport
```

Expect restart actions at 60s and `FAILUREACTIONS_FLAG` / flag **TRUE (1)**. `deploy-to-existing.ps1` and `install-service.ps1` set `failure`, `failureflag`, and delayed-auto. They do not change logon or `binPath`.

Telemetry when the share is down or only partly listable:

| Event | When |
|---|---|
| `FileWatcherShareUnreachable` | Watch root cannot be enumerated / created watcher failed with a network error |
| `FileWatcherPartialScan` | Root listed, but some folders failed with a **network** error (not ACL) |
| `FileWatcherShareRecovered` | Share or watcher is healthy again; catch-up reconcile is requested |
| `FileWatcherWatcherError` | `FileSystemWatcher.Error`; watcher is disposed and re-created |
| `FileWatcherReconcileSummary` `outcome=Unreachable\|Partial\|Ok\|Empty\|Failed` | Every reconcile (Warning so Event Log shows it) |
| Heartbeat `healthOk=False shareReachable=… shareStatus=Unreachable\|Partial` | Every 60s while degraded |

Access-denied person folders stay `FileWatcherSkippedFolder` / `fw-new-inaccessible-folder`. They are **not** upload failures and **not** share-unreachable.

Alert KQL lives in [`alerts/`](../alerts/README.md) (repo only — do not apply from this change).

---

## Deploy into an existing service folder

Use this for the two production services. It stops the service, backs up the folder, copies the new self-contained publish output **without** overwriting `appsettings.json`, `ETCStorageHelper.dll`, or `*.dll.config`, applies restart-on-failure / delayed-auto, and starts the service. It does **not** change the logon account or `binPath`.

```powershell
.\build-and-publish.ps1
```

Then, as Administrator:

```powershell
.\deploy-to-existing.ps1 -ServiceName FileWatcherService -TargetDir C:\FileWatcher
.\deploy-to-existing.ps1 -ServiceName LabScannerSharepointExport -TargetDir C:\migration\publish
```

A backup is written next to the target, for example `C:\FileWatcher-backup-20261214-170000`. Merge the JSON keys above **before or after** the copy (the script will not touch `appsettings.json`). Restart if you edit config after start: `Restart-Service FileWatcherService`.

---

## Install or upgrade tonight

Run PowerShell **as Administrator** from the repo root.

### 0. Prerequisites

- Windows Server with the scanner share
- .NET 10 SDK (to build) or a publish folder already produced on a build machine
- Real `ETCStorageHelper.dll` next to the published exe (copy from `etc-virtual-drive-net10` publish output, same as today)
- A valid Graph app registration client secret in `appsettings.json` (`SharePoint:ClientSecret`)

### 1. Build

```powershell
.\build-and-publish.ps1
```

Output: `FileWatcherService\bin\Release\net10.0\win-x64\publish\`

Copy `ETCStorageHelper.dll` into that publish folder if it is not already there.

### 2. Configure (do this before starting)

Edit **the publish folder’s** `appsettings.json` (not only the source tree copy):

| Setting | What to set tonight |
|---|---|
| `FileWatcher:WatchPath` | Scanner output folder (existing value) |
| `SharePoint:UploaderType` | `ETCStorageHelper` |
| `SharePoint:TenantId` / `ClientId` / `SiteUrl` / `LibraryName` | Existing ETC values |
| `SharePoint:ClientSecret` | **New secret** if the previous one expired. Never commit this. |
| `SharePoint:ClientSecretExpiryUtc` | Optional, e.g. `2027-06-01T00:00:00Z` so the service can warn 30 days before expiry |
| `ApplicationInsights:ConnectionString` | From the App Insights resource (see below). Leave `""` if App Insights is not ready; the service still runs. |

New keys are optional; existing `appsettings.json` files keep working with defaults (15-minute catch-up, 2 concurrent uploads, ledger under ProgramData per instance). Two copies on one server must set `InstanceName` and `LedgerPath` explicitly.

### 3. First-time install

```powershell
.\install-service.ps1
```

This creates `FileWatcherService` with **delayed automatic** start, **restart on failure** (60 seconds, three times, fail count reset daily), and **`sc.exe failureflag … 1`**. Confirm with `sc.exe qfailure` and `sc.exe qfailureflag`.

### 4. Upgrade (service already installed)

For the two production copies on ETCROM-FILE2016, use `deploy-to-existing.ps1` ([above](#deploy-into-an-existing-service-folder)). Do not use `install-service.ps1` there; it can recreate the service and change `binPath`.

`.\install-service.ps1 -Upgrade` is only for a service whose `binPath` already points at this repo’s publish folder.

### 5. Confirm it is alive

```powershell
Get-Service FileWatcherService
Get-WinEvent -LogName Application -MaxEvents 30 | Where-Object { $_.ProviderName -match 'FileWatcher|File Watcher' }
```

You should see:

- `File watcher started`
- `Reconciliation scan found …`
- `FileWatcherHeartbeat backlog=…` about once a minute
- `SharePointHealthCheckOk` if Graph credentials work, or `SharePointAuthFailure` if the secret is still bad

Catch-up of files missed during the outage starts on the first reconcile (startup). Large backlogs upload a few at a time; watch `backlog=` on the heartbeat.

---

## Create Application Insights and set the connection string

1. Azure Portal → **Create a resource** → **Application Insights**.
2. Subscription / resource group: use the ETC operations group (create `rg-etc-filesync` if needed).
3. Name: `appi-etc-filewatcher`.
4. Region: close to you (for example `Canada Central` or `East US`).
5. Workspace mode: **Workspace-based** (required for the KQL alerts below). Create or pick a Log Analytics workspace.
6. Review + create.
7. Open the resource → **Overview** → copy **Connection string** (`InstrumentationKey=...;IngestionEndpoint=https://...`).
8. On the file server, paste it into publish `appsettings.json`:

```json
"ApplicationInsights": {
  "ConnectionString": "InstrumentationKey=00000000-0000-0000-0000-000000000000;IngestionEndpoint=https://<region>.in.applicationinsights.azure.com/;LiveEndpoint=https://<region>.livediagnostics.monitor.azure.com/"
}
```

Alternatively set a machine environment variable (takes effect at process start):

```powershell
[System.Environment]::SetEnvironmentVariable(
  "APPLICATIONINSIGHTS_CONNECTION_STRING",
  "<paste connection string>",
  "Machine")
```

9. Restart the service: `Restart-Service FileWatcherService`
10. In App Insights → **Logs**, wait 2–5 minutes, then run:

```kusto
traces
| where message startswith "FileWatcherHeartbeat"
| order by timestamp desc
| take 10
```

If no connection string is set, the service logs `Application Insights is not configured; the service will run without Azure telemetry.` and continues normally.

### Custom metrics (Metrics explorer / KQL `customMetrics`)

| Metric | Meaning |
|---|---|
| `filewatcher.files.uploaded` | Successful uploads |
| `filewatcher.files.upload_failures` | Failed uploads |
| `filewatcher.backlog.count` | Files not yet successfully uploaded |
| `filewatcher.upload.seconds_since_last_success` | Freshness of the last success |
| `filewatcher.reconcile.skipped_folders` | Folders skipped this reconcile because the service account cannot read them (tagged `instance`) |
| `filewatcher.share.reachable` | 1 when the watch root is reachable |
| `filewatcher.share.degraded` | 1 when unreachable, partial, or watcher error |

---

## Alert queries

Create an **Action group** first, then one **Log search alert** per query on the App Insights / Log Analytics workspace.

Queries are **per instance**. Two copies share this App Insights resource (`FileWatcherService` and `LabScannerSharepointExport`). `instance` is a custom dimension; OpenTelemetry also sets `cloud_RoleInstance` from `service.instance.id`. Rule names and KQL: [`alerts/`](../alerts/README.md).

### Action group that emails a group

1. Azure Portal → **Monitor** → **Action groups** → **Create**.
2. Resource group: same as App Insights.
3. Action group name: `ag-etc-filewatcher`.
4. Display name: `ETC FileWatcher`.
5. **Notifications** tab → Notification type **Email/SMS message/Push/Voice** → Email → `etc-ops@yourdomain` (or a distribution list).
6. Review + create.

When creating each alert rule: scope = Application Insights **`filewatcher-insights`** in **`rg-intranet-dev`** / subscription **`etc-sub`**, condition = custom log search, action group = **`ag-etc-filewatcher`** (email + SMS), severity as noted.

Canonical KQL and rule names: [`alerts/`](../alerts/README.md). Evaluation: **Frequency 5 minutes**, **Period 10 minutes**, unless noted. Heartbeat stays **60 seconds**.

Helper used in the queries (instance from the log, then cloud role instance):

```kusto
extend instance = coalesce(
    tostring(customDimensions.instance),
    tostring(customDimensions.Instance),
    extract(@"instance=([^\s]+)", 1, message),
    cloud_RoleInstance,
    "unknown")
```

### 1. No heartbeat for 10 minutes (Severity 1) — per expected instance

Each copy emits `FileWatcherHeartbeat` every 60 seconds. This alert fires when **any listed instance** sends no heartbeat for 10 minutes (one copy down, the other still healthy).

A missing-heartbeat query **cannot** detect an instance that **never** reported (wrong `InstanceName`, no connection string, or never started). Keep the `expected` list in sync with production. On ETCROM-FILE2016 that is:

```kusto
let expected = datatable(instance:string) [
    "FileWatcherService",
    "LabScannerSharepointExport"
];
expected
| join kind=leftouter (
    traces
    | where timestamp > ago(10m)
    | where message startswith "FileWatcherHeartbeat"
       or customDimensions.EventName == "FileWatcherHeartbeat"
    | extend instance = coalesce(
        tostring(customDimensions.instance),
        tostring(customDimensions.Instance),
        extract(@"instance=([^\s]+)", 1, message),
        cloud_RoleInstance,
        "unknown")
    | summarize Heartbeats = count() by instance
) on instance
| extend Heartbeats = coalesce(Heartbeats, 0)
| where Heartbeats == 0
| project instance, Heartbeats
```

Alert logic: **Number of results greater than 0** (one row per silent expected instance). Frequency 5 minutes, period 10 minutes.

After deploy, confirm both names appear:

```kusto
traces
| where timestamp > ago(30m)
| where message startswith "FileWatcherHeartbeat"
| extend instance = coalesce(tostring(customDimensions.instance), cloud_RoleInstance, "unknown")
| summarize Heartbeats = count() by instance
```

### 2. Auth failures / expired secret (Severity 0) — per instance

```kusto
traces
| where timestamp > ago(15m)
| where message startswith "SharePointAuthFailure"
   or customDimensions.EventName == "SharePointAuthFailure"
   or message has "AADSTS7000222"
| extend instance = coalesce(
    tostring(customDimensions.instance),
    tostring(customDimensions.Instance),
    extract(@"instance=([^\s]+)", 1, message),
    cloud_RoleInstance,
    "unknown")
| project timestamp, instance, message, severityLevel, customDimensions
```

Alert when **Number of results greater than 0**.  
`AADSTS7000222` means the **client secret is expired** on that instance. Rotate it ([Secret rotation](#secret-rotation)) and restart **that** service.

### 3. Upload failures (`fw-upload-failures`, Severity 2) — per instance

Fires on a **single** `FileWatcherUploadFailure`. Inaccessible (ACL) folders are `FileWatcherSkippedFolder` and are excluded.

```kusto
traces
| where timestamp > ago(15m)
| where message startswith "FileWatcherUploadFailure"
   or customDimensions.EventName == "FileWatcherUploadFailure"
| extend instance = coalesce(
    tostring(customDimensions.instance),
    tostring(customDimensions.Instance),
    extract(@"instance=([^\s]+)", 1, message),
    cloud_RoleInstance,
    "unknown")
| summarize Failures = count() by instance
| where Failures > 0
```

Alert when **Number of results greater than 0**. Period 15 minutes.

Equivalent metric: `filewatcher.files.upload_failures` split by dimension `instance`.

### 4. Backlog not decreasing (Severity 2) — per instance

```kusto
traces
| where timestamp > ago(45m)
| where message startswith "FileWatcherHeartbeat"
| extend instance = coalesce(
    tostring(customDimensions.instance),
    tostring(customDimensions.Instance),
    extract(@"instance=([^\s]+)", 1, message),
    cloud_RoleInstance,
    "unknown")
| extend Backlog = toint(extract(@"backlog=([0-9]+)", 1, message))
| summarize
    MinBacklog = min(Backlog),
    MaxBacklog = max(Backlog),
    LastBacklog = arg_max(timestamp, Backlog).Backlog
    by instance
| where LastBacklog > 20 and LastBacklog >= MinBacklog
```

Alert when **Number of results greater than 0**. Period **45 minutes**, frequency **15 minutes**.  
Interpretation: that instance still has more than 20 pending files, and its backlog did not drop (auth, Graph throttling, or locked files).

You can also chart `filewatcher.backlog.count` split by `instance`.

### 5. Share unreachable or partial scan (`fw-share-unreachable`, Severity 1)

See [`alerts/kql/fw-share-unreachable.kql`](../alerts/kql/fw-share-unreachable.kql). Period **15 minutes**.

### 6. No reconcile (`fw-reconcile-missing`, Severity 1)

No `FileWatcherReconcileSummary` / `FileWatcherPartialScan` / `FileWatcherShareUnreachable` from an expected instance for **40 minutes** (two missed 15-minute cycles). Query: [`alerts/kql/fw-reconcile-missing.kql`](../alerts/kql/fw-reconcile-missing.kql).

### Skipped folders (inaccessible subfolders)

Reconcile skips folders the service account cannot read (for example `...\Chris\Ice storm damage`) and continues the rest of the tree. The first time a folder is skipped in this process, a **Warning** is logged; if it becomes readable later, an **Information** log is emitted. Each run also logs `FileWatcherReconcileSkippedFolders` and updates `filewatcher.reconcile.skipped_folders`.

List skipped folders per instance:

```kusto
traces
| where timestamp > ago(24h)
| where message has "Skipping folder that the service account cannot read"
   or customDimensions.EventName == "FileWatcherSkippedFolder"
| extend instance = coalesce(
    tostring(customDimensions.instance),
    tostring(customDimensions.Instance),
    extract(@"instance=([^\s]+)", 1, message),
    cloud_RoleInstance,
    "unknown")
| extend Folder = extract(@"cannot read: (.+)$", 1, message)
| summarize LastSeen=max(timestamp), Hits=count() by instance, Folder
| order by instance, LastSeen desc
```

Chart the gauge:

```kusto
customMetrics
| where timestamp > ago(24h)
| where name == "filewatcher.reconcile.skipped_folders"
| summarize AvgSkipped=avg(value), MaxSkipped=max(value)
    by bin(timestamp, 15m), instance=tostring(customDimensions["instance"])
```

---

## Optional: onboard the server to Azure Arc

Azure Arc lets you run **Run Command** and collect the Windows Event Log without a VPN.

1. In Azure Portal create **Azure Arc** → **Add machines** → **Add a single server** → Generate installation script (Windows).
2. Copy the script to the file server and run it **as Administrator**. It installs the Connected Machine agent and registers the server in your subscription.
3. Confirm the machine shows as **Connected**.
4. **Run Command:** open the Arc machine → **Run command** → `RunPowerShellScript`, for example:

```powershell
Get-Service FileWatcherService | Format-List *
Get-Content "$env:ProgramData\FileWatcherService\ledger.json" -TotalCount 40
Get-WinEvent -LogName Application -MaxEvents 50 |
  Where-Object { $_.Message -match 'FileWatcher|SharePoint' } |
  Select-Object TimeCreated, Id, Message
```

5. **Event log collection:** install **Azure Monitor Agent** on the Arc machine, create a **Data Collection Rule** that sends Application log to the same Log Analytics workspace as App Insights. Then you can query Event Log even if the process cannot export OpenTelemetry.
6. Lock down Arc with a dedicated resource group, Azure RBAC (least privilege), and private link if required by policy.

Arc is optional. Heartbeats plus App Insights alerts are enough for “is it uploading?” without RDP/VPN.

---

## Secret rotation

The December outage happened because the Graph **client secret expired** and uploads failed without a durable retry. Treat secrets as expiring certificates.

### Rotate now (expired or about to expire)

1. Azure Portal → **Microsoft Entra ID** → **App registrations** → the ETC FileWatcher / Graph app (`ClientId` in appsettings).
2. **Certificates & secrets** → **New client secret**. Description: `filewatcher-YYYY-MM`. Copy the **Value** immediately. Set expiry (12 or 24 months).
3. On the file server, stop **that** instance (`Stop-Service FileWatcherService` or `Stop-Service LabScannerSharepointExport`).
4. Edit that instance’s `appsettings.json` → `SharePoint:ClientSecret`. Set `SharePoint:ClientSecretExpiryUtc` to the secret’s expiry (`2027-12-13T00:00:00Z` style). Do not rely only on `ETCStorage.Commercial.ClientSecret` in `FileWatcherService.dll.config`.
5. Start that service again.
6. Confirm `SharePointHealthCheckOk` in Event Log / App Insights and that `FileWatcherHeartbeat` shows a shrinking backlog for that `instance`.
7. After uploads succeed, **delete the old secret** in Entra ID so it cannot be reused.

Do not put the secret in git, email, or this repo’s `App.config` (keep `YOUR_CLIENT_SECRET_HERE`).

### Alert before the next expiry (recommended)

Pick at least one:

1. **Service-side (already in this build):** set `SharePoint:ClientSecretExpiryUtc`. Within 30 days the service logs `SharePointSecretExpiring`. Alert:

```kusto
traces
| where timestamp > ago(1h)
| where message startswith "SharePointSecretExpiring"
   or customDimensions.EventName == "SharePointSecretExpiring"
```

2. **Entra / Azure Advisor:** enable **App registration credential expiry** recommendations, or a Logic App / scheduled workbook on `application` credentials via Microsoft Graph `appCredential` expiry.
3. **Calendar:** when you create a secret, add a reminder 30 days before expiry to the same email group used in the action group.

Rotate **before** expiry. After `AADSTS7000222`, catch-up will retry failed files automatically once a valid secret is in place — that is what the ledger is for.

---

## Configuration reference (new keys)

All keys are optional except the ones you already use. Defaults apply when omitted.

| Key | Default | Purpose |
|---|---|---|
| `FileWatcher:InstanceName` | Windows service name, else `default` | App Insights `cloud_RoleInstance` / `instance` |
| `FileWatcher:LedgerPath` | `%ProgramData%\FileWatcherService\<instance>\ledger.json` | Durable tracking file (**unique per copy**) |
| `FileWatcher:ReconcileIntervalMinutes` | `15` | Catch-up scan |
| `FileWatcher:MaxConcurrentUploads` | `2` | Backlog throttle |
| `FileWatcher:MaxRetryAttempts` | `10` | Live lock retries before catch-up takes over |
| `FileWatcher:SkipIfExistsInSharePoint` | `false` | Graph exists check before upload |
| `FileWatcher:HealthCheckIntervalMinutes` | `5` | Graph credential/site probe |
| `FileWatcher:HeartbeatIntervalSeconds` | `60` | Heartbeat |
| `FileWatcher:UploadTimeoutMinutes` | `5` | Per-file upload wait |
| `FileWatcher:MaxBackoffSeconds` | `900` | Cap on failed-file retry delay |
| `FileWatcher:ShareRetryInitialSeconds` | `5` | First retry delay when the watch share is down |
| `FileWatcher:ShareRetryMaxSeconds` | `60` | Cap on watch-share retry backoff |
| `SharePoint:FolderPath` | _(empty)_ | Prefix in front of `{watch folder}/{relative}`. Lab uses `ETL` → `ETL/Scans/...`. Main instance must stay empty. |
| `SharePoint:ClientSecretExpiryUtc` | _(empty)_ | Enables `SharePointSecretExpiring` |
| `ApplicationInsights:ConnectionString` | _(empty)_ | Azure Monitor export; empty = local only |

---

## Troubleshooting without VPN (once App Insights is wired)

| Symptom | Where to look |
|---|---|
| Service dead | `fw-heartbeat-missing`; Arc Run Command `Get-Service`; `sc.exe qfailure` / `qfailureflag` |
| Share / DFS down | `fw-share-unreachable`; heartbeat `healthOk=False shareStatus=Unreachable`; Event `FileWatcherShareUnreachable` |
| Partial scan (some DFS folders gone) | `FileWatcherPartialScan` / reconcile `outcome=Partial` — not `FileWatcherSkippedFolder` |
| Expired secret | Alert 2 `SharePointAuthFailure` / `AADSTS7000222` |
| Files piling up | Alert 4 backlog; metric `filewatcher.backlog.count` |
| Intermittent Graph errors | Alert 3 upload failures; traces `FileWatcherUploadFailure` |
| Last file that made it | Heartbeat `lastSuccessFile=` or ledger `lastSuccessfulFile` |
| Service will not start, **Access is denied** | ThreatLocker on ETC servers must allow `FileWatcherService.exe` **by path** for **SVC-SchTsk** (the service logon). Path-based allow, not hash-only — the binary changes on each publish. |
| Unreadable subfolder | Warning `FileWatcherSkippedFolder` / `Skipping folder that the service account cannot read`; metric `filewatcher.reconcile.skipped_folders` |
| Reconcile found 0 files | Warning `FileWatcherReconcileSummary` (`discovered=0`). Event Log only shows Warning/Error — this line is Warning so it is visible. Reconcile does **not** filter by file age; it should MarkSeen every file under the watch path. |
