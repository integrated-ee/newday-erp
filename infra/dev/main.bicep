// New Day ERP dev environment with a cost guard.
// Deploy with infra/dev/deploy.sh (it bootstraps secrets, keeps the running images and runs migrations);
// the raw command is: az deployment sub create -l swedencentral -f infra/dev/main.bicep -p infra/dev/main.bicepparam --subscription <id>
targetScope = 'subscription'

@description('Azure region; Sweden Central per the design doc.')
param location string = 'swedencentral'

@description('Monthly budget in the billing currency for the dev resource group.')
param budgetAmount int = 100

@description('Where budget alerts go.')
param alertEmail string

@description('First day of the current month, yyyy-MM-01. Budgets cannot start in the past month.')
param budgetStartDate string

@description('False deploys only the base (vault, network, registry), e.g. before the first secrets exist.')
param deployApps bool = true

@description('Server image, e.g. <registry>/newday-server:<sha>. deploy.sh passes the running one.')
param serverImage string = ''

@description('Web image, e.g. <registry>/newday-web:<sha>. deploy.sh passes the running one.')
param webImage string = ''

@description('True once the managed certificates for the custom domains exist (deploy.sh checks).')
param certificatesExist bool = false

@description('Object id of the service principal GitHub Actions deploys as (OIDC, no secret); empty skips its roles.')
param deployerPrincipalId string = ''

@description('container: PostgreSQL 17 as a container app (fallback while Burstable Flexible Server is refused in Sweden Central); flexible: Azure Database for PostgreSQL Flexible Server B1ms.')
@allowed([ 'container', 'flexible' ])
param postgresMode string = 'container'

@description('PostgreSQL image for postgresMode container, e.g. <registry>/postgres:17 (deploy.sh imports it).')
param postgresImage string = ''

var tags = { product: 'newdayerp', env: 'dev', managedBy: 'bicep' }

resource devRg 'Microsoft.Resources/resourceGroups@2024-03-01' = {
  name: 'rg-newdayerp-dev'
  location: location
  tags: tags
}

// The guard lives outside the dev group so stopping or recreating dev never touches it.
resource guardRg 'Microsoft.Resources/resourceGroups@2024-03-01' = {
  name: 'rg-newdayerp-guard'
  location: location
  tags: tags
}

module guard 'guard.bicep' = {
  name: 'guard'
  scope: guardRg
  params: {
    location: location
    alertEmail: alertEmail
    targetResourceGroupId: devRg.id
    tags: tags
  }
}

module guardAccess 'guard-access.bicep' = {
  name: 'guard-access'
  scope: devRg
  params: {
    principalId: guard.outputs.principalId
  }
}

module budget 'budget.bicep' = {
  name: 'budget'
  scope: devRg
  params: {
    amount: budgetAmount
    startDate: budgetStartDate
    alertEmail: alertEmail
    actionGroupId: guard.outputs.actionGroupId
  }
}

module base 'base.bicep' = {
  name: 'base'
  scope: devRg
  params: {
    location: location
    tags: tags
    deployerPrincipalId: deployerPrincipalId
  }
}

// Least-privilege custom roles, assignable only in the dev group.
resource postgresStartStop 'Microsoft.Authorization/roleDefinitions@2022-04-01' = {
  name: guid(subscription().id, 'newdayerp-dev-postgres-start-stop')
  properties: {
    roleName: 'New Day dev: PostgreSQL start/stop'
    description: 'Read, start and stop PostgreSQL flexible servers (dev office-hours schedule).'
    type: 'CustomRole'
    assignableScopes: [ devRg.id ]
    permissions: [
      {
        actions: [
          'Microsoft.DBforPostgreSQL/flexibleServers/read'
          'Microsoft.DBforPostgreSQL/flexibleServers/start/action'
          'Microsoft.DBforPostgreSQL/flexibleServers/stop/action'
          // The container fallback (postgres-container.bicep).
          'Microsoft.App/containerApps/read'
          'Microsoft.App/containerApps/start/action'
          'Microsoft.App/containerApps/stop/action'
        ]
      }
    ]
  }
}

resource deployer 'Microsoft.Authorization/roleDefinitions@2022-04-01' = {
  name: guid(subscription().id, 'newdayerp-dev-deployer')
  properties: {
    roleName: 'New Day dev: deployer'
    description: 'GitHub Actions deploys to dev: update container apps and jobs, start the migration job, start/stop PostgreSQL around it.'
    type: 'CustomRole'
    assignableScopes: [ devRg.id ]
    permissions: [
      {
        // Exactly what release.sh and build-images.sh use; no exec, delete, auth settings or role changes.
        actions: [
          'Microsoft.Resources/subscriptions/resourceGroups/read'
          'Microsoft.App/containerApps/read'
          'Microsoft.App/containerApps/write'
          'Microsoft.App/containerApps/listSecrets/action'
          'Microsoft.App/containerApps/revisions/read'
          'Microsoft.App/containerApps/revisions/restart/action'
          'Microsoft.App/containerApps/start/action'
          'Microsoft.App/jobs/read'
          'Microsoft.App/jobs/write'
          'Microsoft.App/jobs/listSecrets/action'
          'Microsoft.App/jobs/start/action'
          'Microsoft.App/jobs/executions/read'
          'Microsoft.App/jobs/getAuthToken/action'
          'Microsoft.App/managedEnvironments/read'
          'Microsoft.App/managedEnvironments/join/action'
          'Microsoft.ManagedIdentity/userAssignedIdentities/read'
          'Microsoft.ManagedIdentity/userAssignedIdentities/assign/action'
          'Microsoft.ContainerRegistry/registries/read'
          'Microsoft.DBforPostgreSQL/flexibleServers/read'
          'Microsoft.DBforPostgreSQL/flexibleServers/start/action'
          'Microsoft.DBforPostgreSQL/flexibleServers/stop/action'
        ]
      }
    ]
  }
}

// The PostgreSQL owner password, created by deploy.sh in Key Vault before this runs.
// Same name as base.bicep computes (getSecret needs a name known when the deployment starts).
resource vault 'Microsoft.KeyVault/vaults@2023-07-01' existing = {
  name: 'kv-ndev-${uniqueString(devRg.id)}'
  scope: devRg
}

module postgres 'postgres.bicep' = if (deployApps && postgresMode == 'flexible') {
  name: 'postgres'
  scope: devRg
  params: {
    location: location
    tags: tags
    vnetId: base.outputs.vnetId
    subnetId: base.outputs.postgresSubnetId
    ownerPassword: vault.getSecret('db-owner-password')
  }
}

module postgresContainer 'postgres-container.bicep' = if (deployApps && postgresMode == 'container') {
  name: 'postgres-container'
  scope: devRg
  params: {
    location: location
    tags: tags
    environmentName: base.outputs.containerAppsEnvironment
    identityId: base.outputs.postgresIdentityId
    registryServer: base.outputs.registryLoginServer
    keyVaultUri: base.outputs.keyVaultUri
    storageAccountName: base.outputs.storageAccountName
    image: postgresImage
  }
  dependsOn: [ secretAccess ]
}

var flexible = postgresMode == 'flexible'

module schedule 'schedule.bicep' = if (deployApps) {
  name: 'postgres-schedule'
  scope: guardRg
  params: {
    location: location
    tags: tags
    postgresResourceId: flexible ? postgres!.outputs.serverId : postgresContainer!.outputs.resourceId
    postgresApiVersion: flexible ? '2024-08-01' : '2024-03-01'
    guardPrincipalId: guard.outputs.principalId
  }
}

module roles 'roles.bicep' = if (deployApps) {
  name: 'roles'
  scope: devRg
  params: {
    postgresStartStopRoleId: postgresStartStop.id
    deployerRoleId: deployer.id
    schedulePrincipalIds: [ schedule!.outputs.startPrincipalId, schedule!.outputs.stopPrincipalId ]
    postgresMode: postgresMode
    deployerPrincipalId: deployerPrincipalId
  }
}

module secretAccess 'secret-access.bicep' = if (deployApps) {
  name: 'secret-access'
  scope: devRg
  params: {
    vaultName: base.outputs.keyVaultName
    serverPrincipalId: base.outputs.serverPrincipalId
    migratePrincipalId: base.outputs.migratePrincipalId
    // Only the container fallback reads the owner password itself.
    postgresPrincipalId: postgresMode == 'container' ? base.outputs.postgresPrincipalId : ''
  }
}

module apps 'apps.bicep' = if (deployApps) {
  name: 'apps'
  scope: devRg
  params: {
    location: location
    tags: tags
    environmentName: base.outputs.containerAppsEnvironment
    serverIdentityId: base.outputs.serverIdentityId
    migrateIdentityId: base.outputs.migrateIdentityId
    webIdentityId: base.outputs.webIdentityId
    registryServer: base.outputs.registryLoginServer
    keyVaultUri: base.outputs.keyVaultUri
    postgresFqdn: flexible ? postgres!.outputs.fqdn : postgresContainer!.outputs.fqdn
    postgresSslMode: flexible ? 'VerifyFull' : 'Disable'
    ownerLogin: flexible ? postgres!.outputs.ownerLogin : postgresContainer!.outputs.ownerLogin
    serverImage: serverImage
    webImage: webImage
    certificatesExist: certificatesExist
  }
  dependsOn: [ secretAccess ]
}

output devResourceGroup string = devRg.name
output guardResourceGroup string = guardRg.name
output keyVaultName string = base.outputs.keyVaultName
output registryLoginServer string = base.outputs.registryLoginServer
output apiUrl string = deployApps ? apps!.outputs.apiUrl : ''
output webUrl string = deployApps ? apps!.outputs.webUrl : ''
