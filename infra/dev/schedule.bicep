// Office hours for the dev database: start it at 07:00 on weekdays and stop it at 20:00 every day
// (Europe/Tallinn), so it runs about 65 of 168 hours a week. Lives in rg-newdayerp-guard with the kill
// switch. The kill switch disables the start schedule, so a stopped environment stays stopped.
param location string
param tags object
@description('The dev database: a PostgreSQL flexible server or (fallback) the postgres container app.')
param postgresResourceId string
param postgresApiVersion string

@description('Principal id of the kill switch, which disables the start schedule.')
param guardPrincipalId string

var arm = environment().resourceManager  // ends with '/'
var msi = { type: 'ManagedServiceIdentity', audience: environment().resourceManager }
var schema = 'https://schema.management.azure.com/providers/Microsoft.Logic/schemas/2016-06-01/workflowdefinition.json#'
var databaseUri = '${arm}${substring(postgresResourceId, 1)}'

resource start 'Microsoft.Logic/workflows@2019-05-01' = {
  name: 'la-newdayerp-dev-pg-start'
  location: location
  tags: tags
  identity: { type: 'SystemAssigned' }
  properties: {
    state: 'Enabled'
    definition: {
      '$schema': schema
      contentVersion: '1.0.0.0'
      triggers: {
        weekday_morning: {
          type: 'Recurrence'
          recurrence: {
            frequency: 'Week'
            interval: 1
            timeZone: 'FLE Standard Time'
            schedule: { weekDays: [ 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday' ], hours: [ 7 ], minutes: [ 0 ] }
          }
        }
      }
      actions: {
        start_server: {
          type: 'Http'
          runAfter: {}
          inputs: {
            method: 'POST'
            uri: '${databaseUri}/start?api-version=${postgresApiVersion}'
            authentication: msi
          }
        }
      }
    }
  }
}

resource stop 'Microsoft.Logic/workflows@2019-05-01' = {
  name: 'la-newdayerp-dev-pg-stop'
  location: location
  tags: tags
  identity: { type: 'SystemAssigned' }
  properties: {
    state: 'Enabled'
    definition: {
      '$schema': schema
      contentVersion: '1.0.0.0'
      triggers: {
        every_evening: {
          type: 'Recurrence'
          recurrence: {
            frequency: 'Day'
            interval: 1
            timeZone: 'FLE Standard Time'
            schedule: { hours: [ 20 ], minutes: [ 0 ] }
          }
        }
      }
      actions: {
        // Already stopped: the call fails and the run shows it; nothing else happens.
        stop_database: {
          type: 'Http'
          runAfter: {}
          inputs: {
            method: 'POST'
            uri: '${databaseUri}/stop?api-version=${postgresApiVersion}'
            authentication: msi
          }
        }
      }
    }
  }
}

// The kill switch may disable the start schedule (and nothing else here).
var logicAppContributor = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '87a39d53-fc1b-424a-814c-f7e04687dc9e')

resource guardDisablesStart 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(start.id, guardPrincipalId, logicAppContributor)
  scope: start
  properties: { roleDefinitionId: logicAppContributor, principalId: guardPrincipalId, principalType: 'ServicePrincipal' }
}

output startPrincipalId string = start.identity.principalId
output stopPrincipalId string = stop.identity.principalId
output startWorkflowName string = start.name
output startWorkflowId string = start.id
