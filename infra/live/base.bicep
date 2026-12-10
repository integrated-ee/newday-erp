// Base of the live environment: logs, Key Vault, storage and its backup, the Container Apps environment,
// the container registry and one identity per workload; with privateNetwork also a virtual network that
// the apps and PostgreSQL share. Deployed first, before any secret exists (main.bicep, deployApps = false).
param location string
param tags object

@description('True: the apps and PostgreSQL share a virtual network (main.bicep explains the choice and its cost).')
param privateNetwork bool

@description('True: the file shares are registered with Azure Backup (main.bicep).')
param backupFiles bool = true

var suffix = uniqueString(resourceGroup().id)

// The server's files outside the database, each on its own file share (storage.bicep, backup.bicep).
// apps.bicep mounts them by these names (its shareNames and serverVolumes): change both together.
var shares = [
  { name: 'blobs', quotaGb: 32 }
  { name: 'erasure-log', quotaGb: 1 }
]

resource logs 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: 'log-newdayerp-live'
  location: location
  tags: tags
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: 30
    // The biggest variable cost: capped, as in dev.
    workspaceCapping: { dailyQuotaGb: 1 }
  }
}

resource vault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: 'kv-nlive-${suffix}'
  location: location
  tags: tags
  properties: {
    tenantId: subscription().tenantId
    sku: { family: 'A', name: 'standard' }
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 90
    // A deleted vault or secret cannot be purged for 90 days; it can only be recovered.
    enablePurgeProtection: true
    // Lets a deployment pass the PostgreSQL owner password to the server (Bicep getSecret) without it
    // ever leaving Azure.
    enabledForTemplateDeployment: true
  }
}

// privateNetwork only: the apps and PostgreSQL share a network and the database has no public endpoint.
// Azure then runs the environment behind a load balancer and a public address in a group of its own
// (ME_...), and bills them whether or not anything runs: about 21 a month (dev's bill, November 2026).
// 10.41: next to dev's 10.40, so the two never overlap.
var vnetName = 'vnet-newdayerp-live'
var appsSubnetId = resourceId('Microsoft.Network/virtualNetworks/subnets', vnetName, 'snet-apps')
var postgresSubnetId = resourceId('Microsoft.Network/virtualNetworks/subnets', vnetName, 'snet-postgres')

resource vnet 'Microsoft.Network/virtualNetworks@2024-05-01' = if (privateNetwork) {
  name: vnetName
  location: location
  tags: tags
  properties: {
    addressSpace: { addressPrefixes: [ '10.41.0.0/16' ] }
    subnets: [
      {
        name: 'snet-apps'
        properties: {
          addressPrefix: '10.41.0.0/23'
          delegations: [ { name: 'apps', properties: { serviceName: 'Microsoft.App/environments' } } ]
          serviceEndpoints: [ { service: 'Microsoft.Storage' } ]
        }
      }
      {
        name: 'snet-postgres'
        properties: {
          addressPrefix: '10.41.2.0/28'
          delegations: [ { name: 'postgres', properties: { serviceName: 'Microsoft.DBforPostgreSQL/flexibleServers' } } ]
        }
      }
    ]
  }
}

// A module, so ARM validates the subnet rule only after the subnet has its service endpoint.
module storage 'storage.bicep' = {
  name: 'live-storage'
  params: {
    name: 'stnlive${suffix}'
    location: location
    tags: tags
    shares: shares
    subnetId: privateNetwork ? appsSubnetId : ''
  }
  dependsOn: [ vnet ]
}

module backup 'backup.bicep' = if (backupFiles) {
  name: 'live-backup'
  params: {
    location: location
    tags: tags
    storageAccountName: storage.outputs.name
    shareNames: [for share in shares: share.name]
  }
}

resource apps 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: 'cae-newdayerp-live'
  location: location
  tags: tags
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: logs.properties.customerId
        sharedKey: logs.listKeys().primarySharedKey
      }
    }
    // The apps' ingress is public either way (HTTPS only). In a network of its own, traffic to PostgreSQL
    // and storage stays inside it; without one, Azure hosts the environment and bills nothing for it.
    vnetConfiguration: privateNetwork ? { infrastructureSubnetId: appsSubnetId, internal: false } : null
    workloadProfiles: [ { name: 'Consumption', workloadProfileType: 'Consumption' } ]
  }
  dependsOn: [ vnet ]
}

// Basic registry (about 5/month), separate from dev's so that removing dev never touches live.
// Pull by managed identity, push by the person deploying; no admin user.
resource registry 'Microsoft.ContainerRegistry/registries@2023-07-01' = {
  name: 'crnlive${suffix}'
  location: location
  tags: tags
  sku: { name: 'Basic' }
  properties: {
    adminUserEnabled: false
  }
}

// One identity per workload, each with only what it needs: all pull images; Key Vault access is per
// secret (secret-access.bicep), so the server cannot read the owner password and web and gotenberg read nothing.
var workloads = [ 'server', 'migrate', 'web', 'gotenberg', 'dbinit' ]

resource identities 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = [for workload in workloads: {
  name: 'id-newdayerp-live-${workload}'
  location: location
  tags: tags
}]

var acrPull = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '7f951dda-4ed3-4680-a7ca-43fe172d538d')

resource pulls 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for (workload, i) in workloads: {
  name: guid(registry.id, identities[i].id, acrPull)
  scope: registry
  properties: { roleDefinitionId: acrPull, principalId: identities[i].properties.principalId, principalType: 'ServicePrincipal' }
}]

output keyVaultName string = vault.name
output keyVaultUri string = vault.properties.vaultUri
output storageAccountName string = storage.outputs.name
output containerAppsEnvironment string = apps.name
output registryName string = registry.name
output registryLoginServer string = registry.properties.loginServer
output serverIdentityId string = identities[0].id
output serverPrincipalId string = identities[0].properties.principalId
output migrateIdentityId string = identities[1].id
output migratePrincipalId string = identities[1].properties.principalId
output webIdentityId string = identities[2].id
output gotenbergIdentityId string = identities[3].id
output dbinitIdentityId string = identities[4].id
output dbinitPrincipalId string = identities[4].properties.principalId
output vnetId string = privateNetwork ? vnet.id : ''
output postgresSubnetId string = privateNetwork ? postgresSubnetId : ''
