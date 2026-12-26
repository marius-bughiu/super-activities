// Scheduled analytics rules for the table SuperSecurity_CL. Deploy them into the resource group of the workspace.
// The table comes from src/Super.Siem.Activities/tools/sentinel/main.bicep. See detections/README.md.

@description('Name of the workspace with Microsoft Sentinel and the table SuperSecurity_CL.')
param workspaceName string

@description('Turn the rules on. Leave this off for the first deployment, and turn on each rule after you have tried its query.')
param enabled bool = false

var rules = [
  {
    file: 'jobs_without_security_events'
    query: loadTextContent('jobs_without_security_events.kql')
    name: 'UiPath jobs without security events'
    description: 'A job ran on a robot, but the Security Event Forwarder sent no event for it. Check that the process starts with Super Initialize and that the forwarder is on.'
    severity: 'Medium'
    frequency: 'PT1H'
    period: 'P14D'
    tactics: []
    techniques: []
  }
  {
    file: 'silent_robot'
    query: loadTextContent('silent_robot.kql')
    name: 'UiPath robot stopped sending security events'
    description: 'A machine that sent security events before has sent none for a day, although jobs started there. Check the settings of the forwarder and the network of the machine.'
    severity: 'High'
    frequency: 'P1D'
    period: 'P14D'
    tactics: []
    techniques: []
  }
  {
    file: 'new_credential_for_process'
    query: loadTextContent('new_credential_for_process.kql')
    name: 'UiPath process read a credential for the first time'
    description: 'A process read a credential, an asset or a secret that it did not read in the last 14 days. Compare the read with the last release of the process.'
    severity: 'Medium'
    frequency: 'PT1H'
    period: 'P14D'
    tactics: ['CredentialAccess']
    techniques: ['T1555']
  }
  {
    file: 'new_web_host_for_process'
    query: loadTextContent('new_web_host_for_process.kql')
    name: 'UiPath process called a new web host'
    description: 'A process called a web host that it did not call in the last 14 days. Check whether the host belongs to the process.'
    severity: 'Low'
    frequency: 'PT1H'
    period: 'P14D'
    tactics: []
    techniques: []
  }
  {
    file: 'new_machine_for_process'
    query: loadTextContent('new_machine_for_process.kql')
    name: 'UiPath process ran on a new machine'
    description: 'A process started on a machine where it did not run in the last 14 days. Check who changed the folder, the machine template or the trigger.'
    severity: 'Low'
    frequency: 'PT1H'
    period: 'P14D'
    tactics: []
    techniques: []
  }
  {
    file: 'mass_deletion'
    query: loadTextContent('mass_deletion.kql')
    name: 'Many deletions in UiPath Orchestrator by one user'
    description: 'One user deleted at least ten objects of a tenant within ten minutes. Ask the user and restore the objects if the deletion was not planned.'
    severity: 'High'
    frequency: 'PT1H'
    // Azure Monitor changes the time only of events that arrive more than two days late.
    period: 'P3D'
    tactics: ['Impact']
    techniques: ['T1485']
  }
  {
    file: 'many_credentials_in_one_job'
    query: loadTextContent('many_credentials_in_one_job.kql')
    name: 'UiPath job read many different credentials'
    description: 'One job read at least ten different credentials, assets or secrets within one day. Compare the names with the purpose of the process.'
    severity: 'Medium'
    frequency: 'PT1H'
    period: 'P1D'
    tactics: ['CredentialAccess']
    techniques: ['T1555']
  }
  {
    file: 'repeated_credential_failures'
    query: loadTextContent('repeated_credential_failures.kql')
    name: 'UiPath process failed to read credentials repeatedly'
    description: 'Steps of one process on one machine failed at least five times within ten minutes to read a credential, an asset or a secret. Check the steps and the permissions of the robot account.'
    severity: 'Medium'
    frequency: 'PT1H'
    period: 'P1D'
    tactics: ['CredentialAccess']
    techniques: ['T1555']
  }
]

resource workspace 'Microsoft.OperationalInsights/workspaces@2023-09-01' existing = {
  name: workspaceName
}

// A second deployment finds the same rules by their names and sets them again.
resource alertRules 'Microsoft.SecurityInsights/alertRules@2024-03-01' = [for rule in rules: {
  scope: workspace
  name: guid(workspace.id, 'super-activities', rule.file)
  kind: 'Scheduled'
  properties: {
    displayName: rule.name
    description: rule.description
    enabled: enabled
    severity: rule.severity
    query: rule.query
    queryFrequency: rule.frequency
    queryPeriod: rule.period
    triggerOperator: 'GreaterThan'
    triggerThreshold: 0
    suppressionEnabled: false
    suppressionDuration: 'PT5H'
    tactics: rule.tactics
    techniques: rule.techniques
  }
}]
