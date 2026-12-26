// Creates query functions, a workbook and alert rules for the telemetry of M.Super.AppInsights.Activities in a Log Analytics
// workspace. docs/app-insights-workbook.md explains each parameter and the cost.
targetScope = 'resourceGroup'

@description('Name of the Log Analytics workspace in this resource group that holds the data of the Application Insights resource.')
param workspaceName string

@description('Name of the Application Insights resource. The workbook and the alert rules read its data only.')
param appInsightsName string

@description('Region of the workspace.')
param location string = resourceGroup().location

@description('Creates the workspace and the Application Insights resource. Leave this off if they exist, because it sets their properties.')
param createResources bool = false

@description('Only with createResources. Accepts telemetry with a Microsoft Entra identity only. The connection string alone is then not enough.')
param disableLocalAuth bool = true

@description('Only with createResources. Object IDs of the managed identities or service principals that may send telemetry. For an application use the object ID of its service principal.')
param senderObjectIds array = []

@description('Only with createResources. Data in GB after which the workspace stops the collection for the rest of the day.')
@minValue(1)
param dailyCapInGb int = 1

@description('Only with createResources. Days until Azure removes the data. The first 90 days of the Application Insights tables are free.')
@minValue(30)
@maxValue(730)
param retentionInDays int = 90

@description('Turns the alert rules on. Azure bills each rule that is on.')
param enableAlerts bool = false

@description('Resource IDs of the action groups that the alerts notify. Without one an alert is only visible in the portal.')
param actionGroupIds array = []

@description('Failed jobs of one process in one hour that raise an alert.')
@minValue(1)
param failedJobs int = 3

@description('Names of the processes that must end a job in every period of silenceInHours. The rule for silent processes stays off without a name.')
param expectedProcesses array = []

@description('Hours without the end of a job after which a process counts as silent. A log alert rule cannot read more than 48 hours.')
@minValue(1)
@maxValue(47)
param silenceInHours int = 26

// Monitoring Metrics Publisher. The ID is the same in every tenant.
var publisher = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '3913510d-42f4-4e42-8a64-420c390055eb')
// A function comes after the ones that it calls.
var functions = [
  { name: 'SuperRuns', parameters: 'component:string=""', query: loadTextContent('functions/SuperRuns.kql') }
  { name: 'SuperJobs', parameters: 'component:string=""', query: loadTextContent('functions/SuperJobs.kql') }
  { name: 'SuperActivities', parameters: 'component:string=""', query: loadTextContent('functions/SuperActivities.kql') }
  { name: 'SuperFaults', parameters: 'component:string=""', query: loadTextContent('functions/SuperFaults.kql') }
  { name: 'SuperQueueItems', parameters: 'component:string=""', query: loadTextContent('functions/SuperQueueItems.kql') }
  { name: 'SuperFailedJobs', parameters: 'component:string=""', query: loadTextContent('functions/SuperFailedJobs.kql') }
  { name: 'SuperJobTimeline', parameters: 'job:string, component:string=""', query: loadTextContent('functions/SuperJobTimeline.kql') }
  { name: 'SuperActivityDurations', parameters: 'component:string=""', query: loadTextContent('functions/SuperActivityDurations.kql') }
  { name: 'SuperErrorRate', parameters: 'component:string=""', query: loadTextContent('functions/SuperErrorRate.kql') }
  { name: 'SuperSilentProcesses', parameters: 'processes:dynamic, since:datetime, component:string=""', query: loadTextContent('functions/SuperSilentProcesses.kql') }
  { name: 'SuperLegacyActivities', parameters: 'eventname:string="Activity", component:string=""', query: loadTextContent('functions/SuperLegacyActivities.kql') }
]
var rules = [
  {
    name: 'super-failed-jobs'
    title: 'Super: failed jobs'
    description: 'At least ${failedJobs} jobs of one process failed in the last hour.'
    severity: 2
    enabled: enableAlerts
    query: loadTextContent('alerts/FailedJobs.kql')
    threshold: failedJobs
    byProcess: true
  }
  {
    name: 'super-silent-processes'
    title: 'Super: silent process'
    description: 'No job of a process ended in the last ${silenceInHours} hours.'
    severity: 1
    enabled: enableAlerts && !empty(expectedProcesses)
    query: loadTextContent('alerts/SilentProcesses.kql')
    threshold: 1
    byProcess: true
  }
  {
    name: 'super-daily-cap'
    title: 'Super: daily cap reached'
    description: 'The workspace stopped collecting data until the next reset. The other alert rules see no new data.'
    severity: 1
    enabled: enableAlerts
    query: loadTextContent('alerts/DailyCap.kql')
    threshold: 1
    byProcess: false
  }
]

resource newWorkspace 'Microsoft.OperationalInsights/workspaces@2023-09-01' = if (createResources) {
  name: workspaceName
  location: location
  properties: {
    sku: {
      name: 'PerGB2018'
    }
    retentionInDays: retentionInDays
    workspaceCapping: {
      dailyQuotaGb: dailyCapInGb
    }
  }
}

resource workspace 'Microsoft.OperationalInsights/workspaces@2023-09-01' existing = {
  name: workspaceName
}

resource appInsights 'Microsoft.Insights/components@2020-02-02' = if (createResources) {
  name: appInsightsName
  location: location
  kind: 'other'
  properties: {
    Application_Type: 'other'
    WorkspaceResourceId: workspace.id
    DisableLocalAuth: disableLocalAuth
  }
  dependsOn: [
    newWorkspace
  ]
}

resource senders 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for id in senderObjectIds: if (createResources) {
  scope: appInsights
  name: guid(resourceGroup().id, appInsightsName, id, publisher)
  properties: {
    roleDefinitionId: publisher
    principalId: id
    // Without the type, the assignment can fail for an identity that was created a moment ago.
    principalType: 'ServicePrincipal'
  }
}]

// One after the other, because a function needs the ones that it calls.
@batchSize(1)
resource queries 'Microsoft.OperationalInsights/workspaces/savedSearches@2020-08-01' = [for item in functions: {
  parent: workspace
  name: item.name
  etag: '*'
  properties: {
    category: 'Super Activities'
    displayName: item.name
    functionAlias: item.name
    functionParameters: item.parameters
    query: item.query
    version: 2
  }
  dependsOn: [
    newWorkspace
  ]
}]

resource workbook 'Microsoft.Insights/workbooks@2022-04-01' = {
  name: guid(resourceGroup().id, workspaceName, appInsightsName, 'super-activities')
  location: location
  kind: 'shared'
  properties: {
    displayName: 'Super Activities: ${appInsightsName}'
    category: 'workbook'
    version: 'Notebook/1.0'
    sourceId: workspace.id
    serializedData: replace(replace(loadTextContent('workbook.json'), '__WORKSPACE__', workspace.id), '__COMPONENT__', appInsightsName)
  }
  dependsOn: [
    queries
  ]
}

resource alerts 'Microsoft.Insights/scheduledQueryRules@2022-06-15' = [for item in rules: {
  name: '${item.name}-${appInsightsName}'
  location: location
  kind: 'LogAlert'
  properties: {
    displayName: '${item.title} (${appInsightsName})'
    description: item.description
    severity: item.severity
    enabled: item.enabled
    scopes: [
      workspace.id
    ]
    evaluationFrequency: 'PT15M'
    windowSize: 'PT1H'
    // The start of a job is its time in the table. A job that ends now can have started long ago.
    overrideQueryTimeRange: 'P2D'
    criteria: {
      allOf: [
        {
          query: replace(replace(replace(item.query, '__COMPONENT__', appInsightsName), '__PROCESSES__', string(expectedProcesses)), '__HOURS__', string(silenceInHours))
          metricMeasureColumn: 'Items'
          timeAggregation: 'Total'
          operator: 'GreaterThanOrEqual'
          threshold: item.threshold
          dimensions: item.byProcess ? [
            {
              name: 'Process'
              operator: 'Include'
              values: [
                '*'
              ]
            }
          ] : []
          failingPeriods: {
            numberOfEvaluationPeriods: 1
            minFailingPeriodsToAlert: 1
          }
        }
      ]
    }
    autoMitigate: true
    // In a new workspace the functions and the tables can still be unknown for some minutes.
    skipQueryValidation: true
    actions: {
      actionGroups: actionGroupIds
    }
  }
  dependsOn: [
    queries
  ]
}]
