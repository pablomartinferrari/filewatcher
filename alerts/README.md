# Azure Monitor alert definitions (repo only)

These match the production Application Insights resource used by ETC:

| | |
|---|---|
| Subscription | `etc-sub` |
| Resource group | `rg-intranet-dev` |
| Application Insights | `filewatcher-insights` |
| Action group | `ag-etc-filewatcher` (email + SMS) |
| Instances | `FileWatcherService`, `LabScannerSharepointExport` |

**Do not apply these from this change.** They are source-of-truth copies of the KQL and rule names. Changing live Azure is a separate ops step after deploy.

Heartbeat interval is **60 seconds**. Do not lower it.

## Existing rules (keep)

| Rule | Severity | Window | Condition |
|---|---|---|---|
| `fw-heartbeat-missing` | 1 | 10 min | No `FileWatcherHeartbeat` from an expected instance |
| `fw-sharepoint-auth-failure` | 0 | 15 min | `SharePointAuthFailure` / `AADSTS7000222` |
| `fw-upload-failures` | 2 | 15 min | Any `FileWatcherUploadFailure` (inaccessible folders are **not** this event) |
| `fw-backlog-stuck` | 2 | 45 min | Backlog stuck above 20 |
| `fw-secret-expiring` | 2 | 1 h | `SharePointSecretExpiring` |
| `fw-new-inaccessible-folder` | 2 | 15 min | `FileWatcherSkippedFolder` (ACL / access-denied only) |

`fw-heartbeat-missing` is **split by instance**: one row per silent expected name so a lab outage still alerts while the main copy is healthy.

## New / extended rules

| Rule | Severity | Window | Condition |
|---|---|---|---|
| `fw-share-unreachable` | 1 | 15 min | `FileWatcherShareUnreachable` or `FileWatcherPartialScan`, or heartbeat `shareStatus=Unreachable\|Partial` |
| `fw-reconcile-missing` | 1 | 40 min | No reconcile outcome (`FileWatcherReconcileSummary` / partial / unreachable) from an expected instance |

Queries: [kql/](kql/). Optional Bicep (not deployed here): [filewatcher-alerts.bicep](filewatcher-alerts.bicep).
