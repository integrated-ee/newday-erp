// New Day ERP live environment: our own books, on the cheapest setup that keeps them safe (#668).
// Not the design doc's production environment; infra/README.md lists the differences.
// Deploy with infra/live/deploy.sh (it bootstraps secrets, keeps the running images and runs migrations);
// the raw command is: az deployment sub create -l <location> -f infra/live/main.bicep -p infra/live/main.bicepparam --subscription <id>
targetScope = 'subscription'

@description('Azure region of everything here. No default: main.bicepparam says it, and the scripts read it from there (place.sh). Fixed once deployed: a resource cannot move to another region, so another region means building the environment again under another resourceGroupName.')
param location string

@description('Name of the resource group. No default, for the same reason as location. Fixed once deployed. After a delete the name cannot be used in another region for 90 days: the Key Vault name is derived from it and stays held that long (in the same region, az keyvault recover brings the vault back first).')
param resourceGroupName string

@description('Monthly budget in the billing currency for the live resource group (alerts only).')
param budgetAmount int = 60

@description('Where budget alerts go.')
param alertEmail string

@description('First day of the current month, yyyy-MM-01. Budgets cannot start in the past month.')
param budgetStartDate string

@description('False deploys only the base (vault, storage and its backup, registry, identities; the network when there is one), e.g. before the first secrets exist.')
param deployApps bool = true

@description('Server image, e.g. <registry>/newday-server:<sha>. deploy.sh passes the running one.')
param serverImage string = ''

@description('Web image, e.g. <registry>/newday-web:<sha>. deploy.sh passes the running one.')
param webImage string = ''

@description('Gotenberg 8 image in the live registry, pinned by digest (deploy.sh imports it).')
param gotenbergImage string = ''

@description('PostgreSQL 17 image in the live registry, pinned by digest (deploy.sh imports it); only its psql is used.')
param postgresImage string = ''

@description('True once the managed certificates for the custom domains exist (deploy.sh checks).')
param certificatesExist bool = false

@description('Database size: Standard_B1ms (50 connections) or Standard_B2s (about 430).')
@allowed([ 'Standard_B1ms', 'Standard_B2s' ])
param postgresSku string = 'Standard_B1ms'

@description('Name of the PostgreSQL server. Changes only after a point-in-time restore, to the restored server (infra/README.md, Restore).')
param postgresServerName string = 'psql-newdayerp-live'

@description('Database disk in GB. deploy.sh passes the current size once autogrow has made it larger: a disk cannot shrink.')
param postgresStorageGb int = 32

@description('True: the apps and PostgreSQL share a virtual network and the database has no public endpoint; Azure then bills a load balancer and a public address, about 21 a month more. False: the database accepts connections from Azure addresses only, over TLS, and the file shares are reached with the account key. Chosen at the first deployment: changing it later means building the environment again. No default on purpose: it is money against exposure, so main.bicepparam must say it (infra/README.md, Private network or not).')
param privateNetwork bool

@description('True: the two file shares are registered with Azure Backup. deploy.sh passes it on every run, so a value in main.bicepparam has no effect there: true on the first deployment, when a share is unprotected, or with BACKUP_FILES=1; false otherwise, which removes nothing (what is protected stays protected).')
param backupFiles bool = true

@description('False only on the very first deployment (deploy.sh): the database and the jobs are created and the migration runs before the server first starts, because the server cannot start without its role and tables.')
param startApps bool = true

@description('Client (application) id of the Entra app registration people sign in through (infra/live/entra.sh makes it); empty leaves Entra sign-in off. Not in the repository: main.bicepparam reads it from the environment.')
param entraClientId string = ''

@description('Whether admin@dev may sign in with a password. Only for inviting the first person of a new environment; off after that.')
param passwordSignIn bool = false

@description('Id of the one Entra directory (tenant) whose users may sign in. Needed with entraClientId.')
param entraTenantId string = ''

@description('Codes of the e-invoice channels the server must have a connection for, separated by commas; empty requires none. The server and the migration job both get it.')
param requiredChannels string = ''

@description('More settings of the server: { name, value }. No secrets: the values are kept in the deployment history. deploy.sh refuses one that the template sets itself.')
param extraSettings array = []

@description('More settings of the server whose value is a secret: { name, vaultSecret }, where vaultSecret is the name of a secret in the vault, never its value.')
param extraSecrets array = []

@description('0: the server sleeps when unused and wakes on a request and once a night. 1: always on (costs more).')
@allowed([ 0, 1 ])
param serverMinReplicas int = 0

@description('CIDR ranges allowed to reach the server and the web app; empty allows everyone.')
param allowedIpRanges array = []

var tags = { product: 'newdayerp', env: 'live', managedBy: 'bicep' }

resource liveRg 'Microsoft.Resources/resourceGroups@2024-03-01' = {
  name: resourceGroupName
  location: location
  tags: tags
}

module budget 'budget.bicep' = {
  name: 'live-budget'
  scope: liveRg
  params: {
    amount: budgetAmount
    startDate: budgetStartDate
    alertEmail: alertEmail
  }
}

module base 'base.bicep' = {
  name: 'live-base'
  scope: liveRg
  params: {
    location: location
    tags: tags
    privateNetwork: privateNetwork
    backupFiles: backupFiles
  }
}

// The PostgreSQL owner password, created by deploy.sh in Key Vault before this runs.
// Same name as base.bicep computes (getSecret needs a name known when the deployment starts).
resource vault 'Microsoft.KeyVault/vaults@2023-07-01' existing = {
  name: 'kv-nlive-${uniqueString(liveRg.id)}'
  scope: liveRg
}

module postgres 'postgres.bicep' = if (deployApps) {
  name: 'live-postgres'
  scope: liveRg
  params: {
    location: location
    tags: tags
    serverName: postgresServerName
    privateNetwork: privateNetwork
    vnetId: base.outputs.vnetId
    subnetId: base.outputs.postgresSubnetId
    skuName: postgresSku
    storageGb: postgresStorageGb
    ownerPassword: vault.getSecret('db-owner-password')
  }
}

module secretAccess 'secret-access.bicep' = if (deployApps) {
  name: 'live-secret-access'
  scope: liveRg
  params: {
    vaultName: base.outputs.keyVaultName
    serverPrincipalId: base.outputs.serverPrincipalId
    migratePrincipalId: base.outputs.migratePrincipalId
    dbinitPrincipalId: base.outputs.dbinitPrincipalId
    entraSignIn: !empty(entraClientId)
    extraServerSecrets: map(extraSecrets, setting => setting.vaultSecret)
  }
}

module apps 'apps.bicep' = if (deployApps) {
  name: 'live-apps'
  scope: liveRg
  params: {
    location: location
    tags: tags
    environmentName: base.outputs.containerAppsEnvironment
    serverIdentityId: base.outputs.serverIdentityId
    migrateIdentityId: base.outputs.migrateIdentityId
    webIdentityId: base.outputs.webIdentityId
    gotenbergIdentityId: base.outputs.gotenbergIdentityId
    dbinitIdentityId: base.outputs.dbinitIdentityId
    registryServer: base.outputs.registryLoginServer
    keyVaultUri: base.outputs.keyVaultUri
    storageAccountName: base.outputs.storageAccountName
    postgresFqdn: postgres!.outputs.fqdn
    ownerLogin: postgres!.outputs.ownerLogin
    databaseName: postgres!.outputs.databaseName
    keysDatabaseName: postgres!.outputs.keysDatabaseName
    serverImage: serverImage
    webImage: webImage
    gotenbergImage: gotenbergImage
    postgresImage: postgresImage
    certificatesExist: certificatesExist
    startApps: startApps
    serverMinReplicas: serverMinReplicas
    allowedIpRanges: allowedIpRanges
    passwordSignIn: passwordSignIn
    entraClientId: entraClientId
    entraTenantId: entraTenantId
    requiredChannels: requiredChannels
    extraSettings: extraSettings
    extraSecrets: extraSecrets
  }
  dependsOn: [ secretAccess ]
}

output liveResourceGroup string = liveRg.name
output keyVaultName string = base.outputs.keyVaultName
output registryLoginServer string = base.outputs.registryLoginServer
output apiUrl string = deployApps ? apps!.outputs.apiUrl : ''
output webUrl string = deployApps ? apps!.outputs.webUrl : ''
