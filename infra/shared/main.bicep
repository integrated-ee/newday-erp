// Shared resources used by every environment: the public DNS zone for newdayerp.com.
// Deploy: az deployment sub create -l swedencentral -f infra/shared/main.bicep --subscription <id>
targetScope = 'subscription'

param location string = 'swedencentral'
param domain string = 'newdayerp.com'

var tags = { product: 'newdayerp', env: 'shared', managedBy: 'bicep' }

resource sharedRg 'Microsoft.Resources/resourceGroups@2024-03-01' = {
  name: 'rg-newdayerp-shared'
  location: location
  tags: tags
}

module dns 'dns.bicep' = {
  name: 'dns'
  scope: sharedRg
  params: {
    domain: domain
    tags: tags
  }
}

output nameServers array = dns.outputs.nameServers
