// Low-cost base for the dev environment: logs, Key Vault, storage, the virtual network, the Container
// Apps environment (in the network, so PostgreSQL needs no public access), the container registry and
// the identity the apps run as.
param location string
param tags object

@description('Principal (object) id of the GitHub Actions deploy identity; empty skips its registry role.')
param deployerPrincipalId string = ''

var suffix = uniqueString(resourceGroup().id)

resource logs 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: 'log-newdayerp-dev'
  location: location
  tags: tags
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: 30
    workspaceCapping: { dailyQuotaGb: 1 }
  }
}

resource vault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: 'kv-ndev-${suffix}'
  location: location
  tags: tags
  properties: {
    tenantId: subscription().tenantId
    sku: { family: 'A', name: 'standard' }
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 7
    // Lets a deployment by someone with deploy rights pass the PostgreSQL owner password to the server
    // (Bicep getSecret) without it ever leaving Azure.
    enabledForTemplateDeployment: true
  }
}

// A module, so ARM validates the subnet rule only after the subnet has its service endpoint.
module storage 'storage.bicep' = {
  name: 'dev-storage'
  params: {
    name: 'stndev${suffix}'
    location: location
    tags: tags
    subnetId: vnet.properties.subnets[0].id
  }
}

// The apps and PostgreSQL share a private network: the database has no public endpoint at all.
resource vnet 'Microsoft.Network/virtualNetworks@2024-05-01' = {
  name: 'vnet-newdayerp-dev'
  location: location
  tags: tags
  properties: {
    addressSpace: { addressPrefixes: [ '10.40.0.0/16' ] }
    subnets: [
      {
        name: 'snet-apps'
        properties: {
          addressPrefix: '10.40.0.0/23'
          delegations: [ { name: 'apps', properties: { serviceName: 'Microsoft.App/environments' } } ]
          serviceEndpoints: [ { service: 'Microsoft.Storage' } ]
        }
      }
      {
        name: 'snet-postgres'
        properties: {
          addressPrefix: '10.40.2.0/28'
          delegations: [ { name: 'postgres', properties: { serviceName: 'Microsoft.DBforPostgreSQL/flexibleServers' } } ]
        }
      }
    ]
  }
}

resource apps 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: 'cae-newdayerp-dev'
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
    // External: the apps' ingress is public (HTTPS only); outbound traffic to PostgreSQL stays in the network.
    vnetConfiguration: {
      infrastructureSubnetId: vnet.properties.subnets[0].id
      internal: false
    }
    workloadProfiles: [ { name: 'Consumption', workloadProfileType: 'Consumption' } ]
  }
}

// Basic registry (about 5/month). Pull by managed identity, push by the deploy identity (OIDC); no admin user.
resource registry 'Microsoft.ContainerRegistry/registries@2023-07-01' = {
  name: 'crndev${suffix}'
  location: location
  tags: tags
  sku: { name: 'Basic' }
  properties: {
    adminUserEnabled: false
  }
}

// One identity per workload, each with only what it needs: all pull images; Key Vault access is per
// secret (secret-access.bicep), so the server cannot read the owner password and the web app reads nothing.
var workloads = [ 'server', 'migrate', 'web', 'postgres' ]

resource identities 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = [for workload in workloads: {
  name: 'id-newdayerp-dev-${workload}'
  location: location
  tags: tags
}]

var acrPull = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '7f951dda-4ed3-4680-a7ca-43fe172d538d')
var acrPush = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '8311e382-0749-4cb8-b61a-304f252e45ec')

resource pulls 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for (workload, i) in workloads: {
  name: guid(registry.id, identities[i].id, acrPull)
  scope: registry
  properties: { roleDefinitionId: acrPull, principalId: identities[i].properties.principalId, principalType: 'ServicePrincipal' }
}]

resource deployerPush 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(deployerPrincipalId)) {
  name: guid(registry.id, deployerPrincipalId, acrPush)
  scope: registry
  properties: { roleDefinitionId: acrPush, principalId: deployerPrincipalId, principalType: 'ServicePrincipal' }
}

output keyVaultName string = vault.name
output keyVaultUri string = vault.properties.vaultUri
output storageAccountName string = storage.outputs.name
output containerAppsEnvironment string = apps.name
output containerAppsEnvironmentId string = apps.id
output customDomainVerificationId string = apps.properties.customDomainConfiguration.customDomainVerificationId
output registryName string = registry.name
output registryLoginServer string = registry.properties.loginServer
output serverIdentityId string = identities[0].id
output serverPrincipalId string = identities[0].properties.principalId
output migrateIdentityId string = identities[1].id
output migratePrincipalId string = identities[1].properties.principalId
output webIdentityId string = identities[2].id
output postgresIdentityId string = identities[3].id
output postgresPrincipalId string = identities[3].properties.principalId
output vnetId string = vnet.id
output postgresSubnetId string = vnet.properties.subnets[1].id
