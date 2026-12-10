// Kill switch: a Logic App that stops every PostgreSQL flexible server and Container App in the
// target resource group, and disables the database's office-hours start schedule (schedule.bicep) so
// nothing starts again by itself. A budget alert at 100% of actual spend triggers it through an action group.
param location string
param alertEmail string
param targetResourceGroupId string
param tags object

var arm = environment().resourceManager  // ends with '/'
// The start schedule lives next to this Logic App (schedule.bicep).
var startScheduleId = '${resourceGroup().id}/providers/Microsoft.Logic/workflows/la-newdayerp-dev-pg-start'
var msi = { type: 'ManagedServiceIdentity', audience: environment().resourceManager }

resource stopper 'Microsoft.Logic/workflows@2019-05-01' = {
  name: 'la-newdayerp-dev-stop'
  location: location
  tags: tags
  identity: { type: 'SystemAssigned' }
  properties: {
    state: 'Enabled'
    definition: {
      '$schema': 'https://schema.management.azure.com/providers/Microsoft.Logic/schemas/2016-06-01/workflowdefinition.json#'
      contentVersion: '1.0.0.0'
      triggers: {
        budget_alert: { type: 'Request', kind: 'Http', inputs: { schema: {} } }
      }
      actions: {
        list_postgres: {
          type: 'Http'
          runAfter: {}
          inputs: {
            method: 'GET'
            uri: '${arm}${substring(targetResourceGroupId, 1)}/providers/Microsoft.DBforPostgreSQL/flexibleServers?api-version=2024-08-01'
            authentication: msi
          }
        }
        stop_postgres: {
          type: 'Foreach'
          foreach: '@body(\'list_postgres\')?[\'value\']'
          runAfter: { list_postgres: [ 'Succeeded' ] }
          actions: {
            stop_server: {
              type: 'Http'
              inputs: {
                method: 'POST'
                uri: '${arm}@{substring(items(\'stop_postgres\')?[\'id\'], 1)}/stop?api-version=2024-08-01'
                authentication: msi
              }
            }
          }
        }
        list_container_apps: {
          type: 'Http'
          runAfter: { stop_postgres: [ 'Succeeded', 'Failed', 'Skipped', 'TimedOut' ] }
          inputs: {
            method: 'GET'
            uri: '${arm}${substring(targetResourceGroupId, 1)}/providers/Microsoft.App/containerApps?api-version=2024-03-01'
            authentication: msi
          }
        }
        stop_container_apps: {
          type: 'Foreach'
          foreach: '@body(\'list_container_apps\')?[\'value\']'
          runAfter: { list_container_apps: [ 'Succeeded' ] }
          actions: {
            stop_app: {
              type: 'Http'
              inputs: {
                method: 'POST'
                uri: '${arm}@{substring(items(\'stop_container_apps\')?[\'id\'], 1)}/stop?api-version=2024-03-01'
                authentication: msi
              }
            }
          }
        }
        disable_start_schedule: {
          type: 'Http'
          runAfter: { stop_container_apps: [ 'Succeeded', 'Failed', 'Skipped', 'TimedOut' ] }
          inputs: {
            method: 'POST'
            uri: '${arm}${substring(startScheduleId, 1)}/disable?api-version=2019-05-01'
            authentication: msi
          }
        }
      }
    }
  }
}

resource actionGroup 'Microsoft.Insights/actionGroups@2023-01-01' = {
  name: 'ag-newdayerp-dev-budget'
  location: 'global'
  tags: tags
  properties: {
    groupShortName: 'ndbudget'
    enabled: true
    emailReceivers: [
      { name: 'owner', emailAddress: alertEmail, useCommonAlertSchema: true }
    ]
    logicAppReceivers: [
      {
        name: 'stop-dev-compute'
        resourceId: stopper.id
        callbackUrl: stopper.listCallbackUrl().value
        useCommonAlertSchema: true
      }
    ]
  }
}

output principalId string = stopper.identity.principalId
output actionGroupId string = actionGroup.id
output logicAppName string = stopper.name
