// Source-of-truth scheduled query rules for filewatcher-insights.
// Do not deploy from the share-outage PR. Apply later with:
//   az deployment group create -g rg-intranet-dev -f alerts/filewatcher-alerts.bicep
// after reviewing parameters.

param appInsightsName string = 'filewatcher-insights'
param actionGroupName string = 'ag-etc-filewatcher'
param location string = resourceGroup().location

resource appInsights 'Microsoft.Insights/components@2020-02-02' existing = {
  name: appInsightsName
}

resource actionGroup 'Microsoft.Insights/actionGroups@2023-01-01' existing = {
  name: actionGroupName
}

var scope = appInsights.id
var ag = [
  {
    actionGroupId: actionGroup.id
    webhookProperties: {}
  }
]

var heartbeatQuery = loadTextContent('kql/fw-heartbeat-missing.kql')
var shareQuery = loadTextContent('kql/fw-share-unreachable.kql')
var reconcileQuery = loadTextContent('kql/fw-reconcile-missing.kql')
var authQuery = loadTextContent('kql/fw-sharepoint-auth-failure.kql')
var uploadQuery = loadTextContent('kql/fw-upload-failures.kql')
var backlogQuery = loadTextContent('kql/fw-backlog-stuck.kql')
var secretQuery = loadTextContent('kql/fw-secret-expiring.kql')
var skippedQuery = loadTextContent('kql/fw-new-inaccessible-folder.kql')

resource heartbeat 'Microsoft.Insights/scheduledQueryRules@2023-03-15-preview' = {
  name: 'fw-heartbeat-missing'
  location: location
  properties: {
    displayName: 'fw-heartbeat-missing'
    description: 'No FileWatcherHeartbeat from an expected instance for 10 minutes (split by instance).'
    severity: 1
    enabled: true
    scopes: [
      scope
    ]
    evaluationFrequency: 'PT5M'
    windowSize: 'PT10M'
    criteria: {
      allOf: [
        {
          query: heartbeatQuery
          timeAggregation: 'Count'
          operator: 'GreaterThan'
          threshold: 0
          failingPeriods: {
            numberOfEvaluationPeriods: 1
            minFailingPeriodsToAlert: 1
          }
        }
      ]
    }
    actions: {
      actionGroups: ag
    }
  }
}

resource shareUnreachable 'Microsoft.Insights/scheduledQueryRules@2023-03-15-preview' = {
  name: 'fw-share-unreachable'
  location: location
  properties: {
    displayName: 'fw-share-unreachable'
    description: 'Watch share unreachable or partial reconcile scan.'
    severity: 1
    enabled: true
    scopes: [
      scope
    ]
    evaluationFrequency: 'PT5M'
    windowSize: 'PT15M'
    criteria: {
      allOf: [
        {
          query: shareQuery
          timeAggregation: 'Count'
          operator: 'GreaterThan'
          threshold: 0
          failingPeriods: {
            numberOfEvaluationPeriods: 1
            minFailingPeriodsToAlert: 1
          }
        }
      ]
    }
    actions: {
      actionGroups: ag
    }
  }
}

resource reconcileMissing 'Microsoft.Insights/scheduledQueryRules@2023-03-15-preview' = {
  name: 'fw-reconcile-missing'
  location: location
  properties: {
    displayName: 'fw-reconcile-missing'
    description: 'No reconcile outcome from an expected instance in 40 minutes.'
    severity: 1
    enabled: true
    scopes: [
      scope
    ]
    evaluationFrequency: 'PT10M'
    windowSize: 'PT40M'
    criteria: {
      allOf: [
        {
          query: reconcileQuery
          timeAggregation: 'Count'
          operator: 'GreaterThan'
          threshold: 0
          failingPeriods: {
            numberOfEvaluationPeriods: 1
            minFailingPeriodsToAlert: 1
          }
        }
      ]
    }
    actions: {
      actionGroups: ag
    }
  }
}

resource authFailure 'Microsoft.Insights/scheduledQueryRules@2023-03-15-preview' = {
  name: 'fw-sharepoint-auth-failure'
  location: location
  properties: {
    displayName: 'fw-sharepoint-auth-failure'
    description: 'Graph / SharePoint auth failure (including expired client secret).'
    severity: 0
    enabled: true
    scopes: [
      scope
    ]
    evaluationFrequency: 'PT5M'
    windowSize: 'PT15M'
    criteria: {
      allOf: [
        {
          query: authQuery
          timeAggregation: 'Count'
          operator: 'GreaterThan'
          threshold: 0
          failingPeriods: {
            numberOfEvaluationPeriods: 1
            minFailingPeriodsToAlert: 1
          }
        }
      ]
    }
    actions: {
      actionGroups: ag
    }
  }
}

resource uploadFailures 'Microsoft.Insights/scheduledQueryRules@2023-03-15-preview' = {
  name: 'fw-upload-failures'
  location: location
  properties: {
    displayName: 'fw-upload-failures'
    description: 'Any FileWatcherUploadFailure. Inaccessible folders are not this event.'
    severity: 2
    enabled: true
    scopes: [
      scope
    ]
    evaluationFrequency: 'PT5M'
    windowSize: 'PT15M'
    criteria: {
      allOf: [
        {
          query: uploadQuery
          timeAggregation: 'Count'
          operator: 'GreaterThan'
          threshold: 0
          failingPeriods: {
            numberOfEvaluationPeriods: 1
            minFailingPeriodsToAlert: 1
          }
        }
      ]
    }
    actions: {
      actionGroups: ag
    }
  }
}

resource backlogStuck 'Microsoft.Insights/scheduledQueryRules@2023-03-15-preview' = {
  name: 'fw-backlog-stuck'
  location: location
  properties: {
    displayName: 'fw-backlog-stuck'
    description: 'Per-instance backlog stuck above 20 for 45 minutes.'
    severity: 2
    enabled: true
    scopes: [
      scope
    ]
    evaluationFrequency: 'PT15M'
    windowSize: 'PT45M'
    criteria: {
      allOf: [
        {
          query: backlogQuery
          timeAggregation: 'Count'
          operator: 'GreaterThan'
          threshold: 0
          failingPeriods: {
            numberOfEvaluationPeriods: 1
            minFailingPeriodsToAlert: 1
          }
        }
      ]
    }
    actions: {
      actionGroups: ag
    }
  }
}

resource secretExpiring 'Microsoft.Insights/scheduledQueryRules@2023-03-15-preview' = {
  name: 'fw-secret-expiring'
  location: location
  properties: {
    displayName: 'fw-secret-expiring'
    description: 'Graph client secret expires within 30 days.'
    severity: 2
    enabled: true
    scopes: [
      scope
    ]
    evaluationFrequency: 'PT1H'
    windowSize: 'PT1H'
    criteria: {
      allOf: [
        {
          query: secretQuery
          timeAggregation: 'Count'
          operator: 'GreaterThan'
          threshold: 0
          failingPeriods: {
            numberOfEvaluationPeriods: 1
            minFailingPeriodsToAlert: 1
          }
        }
      ]
    }
    actions: {
      actionGroups: ag
    }
  }
}

resource newInaccessible 'Microsoft.Insights/scheduledQueryRules@2023-03-15-preview' = {
  name: 'fw-new-inaccessible-folder'
  location: location
  properties: {
    displayName: 'fw-new-inaccessible-folder'
    description: 'New ACL / access-denied folder skipped during reconcile (not a network outage).'
    severity: 2
    enabled: true
    scopes: [
      scope
    ]
    evaluationFrequency: 'PT5M'
    windowSize: 'PT15M'
    criteria: {
      allOf: [
        {
          query: skippedQuery
          timeAggregation: 'Count'
          operator: 'GreaterThan'
          threshold: 0
          failingPeriods: {
            numberOfEvaluationPeriods: 1
            minFailingPeriodsToAlert: 1
          }
        }
      ]
    }
    actions: {
      actionGroups: ag
    }
  }
}
