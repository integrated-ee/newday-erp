// Role assignments for the custom roles defined in main.bicep: the database schedule may start and stop
// the dev database (that resource only); the GitHub Actions deploy identity may update the container
// apps and jobs and start/stop the database (in the dev group; it pushes images through AcrPush in base.bicep).
param postgresStartStopRoleId string
param deployerRoleId string
param schedulePrincipalIds array

@allowed([ 'container', 'flexible' ])
param postgresMode string

@description('Principal (object) id of the GitHub Actions deploy identity; empty skips it.')
param deployerPrincipalId string = ''

resource databaseApp 'Microsoft.App/containerApps@2024-03-01' existing = if (postgresMode == 'container') {
  name: 'postgres'
}

resource databaseServer 'Microsoft.DBforPostgreSQL/flexibleServers@2024-08-01' existing = if (postgresMode == 'flexible') {
  name: 'psql-newdayerp-dev'
}

resource scheduleOnApp 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for principalId in schedulePrincipalIds: if (postgresMode == 'container') {
  name: guid(resourceGroup().id, 'postgres-app', principalId, postgresStartStopRoleId)
  scope: databaseApp
  properties: { roleDefinitionId: postgresStartStopRoleId, principalId: principalId, principalType: 'ServicePrincipal' }
}]

resource scheduleOnServer 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for principalId in schedulePrincipalIds: if (postgresMode == 'flexible') {
  name: guid(resourceGroup().id, 'postgres-server', principalId, postgresStartStopRoleId)
  scope: databaseServer
  properties: { roleDefinitionId: postgresStartStopRoleId, principalId: principalId, principalType: 'ServicePrincipal' }
}]

resource deployer 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(deployerPrincipalId)) {
  name: guid(resourceGroup().id, deployerPrincipalId, deployerRoleId)
  properties: { roleDefinitionId: deployerRoleId, principalId: deployerPrincipalId, principalType: 'ServicePrincipal' }
}
