// Creates what Microsoft Sentinel needs for the events of M.Super.Siem.Activities: a table, the rule that receives
// events, the permission to send them and functions for queries. docs/sentinel.md explains each step.
targetScope = 'resourceGroup'

@description('Name of the Log Analytics workspace in this resource group.')
param workspaceName string

@description('Creates the workspace and turns on Microsoft Sentinel for it. Leave this off for a workspace that exists.')
param createWorkspace bool = false

@description('Region of the workspace. The rule must be in the same one.')
param location string = resourceGroup().location

@description('Object IDs of the managed identities or service principals that may send events. For an application use the object ID of its service principal.')
param senderObjectIds array = []

@description('Name of the data collection rule.')
param ruleName string = 'super-security-events'

// Azure sets the default when a deployment leaves these out, so an update needs the same values again. There is no @minValue,
// because it would have to be -1, and Bicep warns about a minimum below the 4 of the table.
@description('Days for which queries and alerts can use the events, from 4 to 730. -1 takes the value of the workspace.')
param retentionInDays int = -1

@description('Days until Azure removes the events, from 4 to 4383 and not less than retentionInDays. -1 takes the same value as retentionInDays.')
param totalRetentionInDays int = -1

@description('Adds a data collection endpoint without access from public networks. Connect it to your Azure Monitor Private Link Scope.')
param privateLink bool = false

// The sink of the same package version reads this list too.
var columns = loadJsonContent('columns.json')
var table = 'SuperSecurity_CL'
var stream = 'Custom-${table}'
// Monitoring Metrics Publisher. The ID is the same in every tenant.
var publisher = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '3913510d-42f4-4e42-8a64-420c390055eb')
var timeParameters = 'starttime:datetime=datetime(null), endtime:datetime=datetime(null)'
var auditParameters = 'starttime:datetime=datetime(null), endtime:datetime=datetime(null), srcipaddr_has_any_prefix:dynamic=dynamic([]), actorusername_has_any:dynamic=dynamic([]), operation_has_any:dynamic=dynamic([]), eventtype_in:dynamic=dynamic([]), eventresult:string="*", object_has_any:dynamic=dynamic([]), newvalue_has_any:dynamic=dynamic([]), disabled:bool=false, pack:bool=false'
var agentParameters = 'starttime:datetime=datetime(null), endtime:datetime=datetime(null), agentid_has_any:dynamic=dynamic([]), agentname_has_any:dynamic=dynamic([]), username_has_any:dynamic=dynamic([]), disabled:bool=false, pack:bool=false'
var functions = [
  { name: 'SuperSecurity', parameters: timeParameters, query: loadTextContent('parsers/SuperSecurity.kql') }
  { name: 'vimAuditEventSuperActivities', parameters: auditParameters, query: loadTextContent('parsers/vimAuditEventSuperActivities.kql') }
  { name: 'ASimAuditEventSuperActivities', parameters: 'disabled:bool=false, pack:bool=false', query: 'vimAuditEventSuperActivities(disabled=disabled, pack=pack)' }
  { name: 'vimAgentEventSuperActivities', parameters: agentParameters, query: loadTextContent('parsers/vimAgentEventSuperActivities.kql') }
  { name: 'ASimAgentEventSuperActivities', parameters: 'disabled:bool=false, pack:bool=false', query: 'vimAgentEventSuperActivities(disabled=disabled, pack=pack)' }
]

resource newWorkspace 'Microsoft.OperationalInsights/workspaces@2023-09-01' = if (createWorkspace) {
  name: workspaceName
  location: location
  properties: {
    sku: {
      name: 'PerGB2018'
    }
  }
}

resource sentinel 'Microsoft.SecurityInsights/onboardingStates@2024-03-01' = if (createWorkspace) {
  scope: newWorkspace
  name: 'default'
  properties: {}
}

resource workspace 'Microsoft.OperationalInsights/workspaces@2023-09-01' existing = {
  name: workspaceName
}

resource events 'Microsoft.OperationalInsights/workspaces/tables@2023-09-01' = {
  parent: workspace
  name: table
  properties: {
    retentionInDays: retentionInDays
    totalRetentionInDays: totalRetentionInDays
    schema: {
      name: table
      columns: concat([{ name: 'TimeGenerated', type: 'dateTime' }], map(columns, column => {
        name: column.name
        type: column.type == 'datetime' ? 'dateTime' : column.type
      }))
    }
  }
  dependsOn: [
    newWorkspace
  ]
}

resource collectionEndpoint 'Microsoft.Insights/dataCollectionEndpoints@2023-03-11' = if (privateLink) {
  name: ruleName
  location: location
  properties: {
    networkAcls: {
      publicNetworkAccess: 'Disabled'
    }
  }
}

// This kind has an endpoint of its own.
resource rule 'Microsoft.Insights/dataCollectionRules@2023-03-11' = {
  name: ruleName
  location: location
  kind: 'Direct'
  properties: {
    dataCollectionEndpointId: privateLink ? collectionEndpoint!.id : null
    streamDeclarations: {
      '${stream}': {
        columns: map(columns, column => {
          name: column.name
          type: column.type
        })
      }
    }
    destinations: {
      logAnalytics: [
        {
          workspaceResourceId: workspace.id
          name: 'workspace'
        }
      ]
    }
    dataFlows: [
      {
        streams: [
          stream
        ]
        destinations: [
          'workspace'
        ]
        // Azure Monitor replaces a TimeGenerated of more than two days ago. EventTime always keeps the time of the event.
        transformKql: 'source | extend TimeGenerated = EventTime'
        outputStream: stream
      }
    ]
  }
  dependsOn: [
    events
  ]
}

resource senders 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for id in senderObjectIds: {
  scope: rule
  name: guid(rule.id, id, publisher)
  properties: {
    roleDefinitionId: publisher
    principalId: id
    // Without the type, the assignment can fail for an identity that was created a moment ago.
    principalType: 'ServicePrincipal'
  }
}]

// One after the other, because a function needs the ones that it calls.
@batchSize(1)
resource parsers 'Microsoft.OperationalInsights/workspaces/savedSearches@2020-08-01' = [for item in functions: {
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
    events
  ]
}]

@description('Value of SUPER_SIEM_SENTINEL_ENDPOINT.')
output endpoint string = privateLink ? collectionEndpoint!.properties.logsIngestion.endpoint : rule.properties.endpoints.logsIngestion

@description('Value of SUPER_SIEM_SENTINEL_RULE_ID.')
output ruleId string = rule.properties.immutableId

@description('Value of SUPER_SIEM_SENTINEL_STREAM. The package uses the same name if you leave the setting out.')
output streamName string = stream
