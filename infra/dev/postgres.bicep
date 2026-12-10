// PostgreSQL 17 for the dev environment: Burstable B1ms, 32 GB, reachable only from the dev network
// (no public endpoint). The admin login is the owner role that runs migrations; the server runs as a
// separate app role that owns nothing (created by the migration job, see NewDay.Server `migrate`).
// A schedule in rg-newdayerp-guard stops it outside 07:00-20:00 Tallinn time on weekdays.
param location string
param tags object
param vnetId string
param subnetId string

@description('Login of the owner role (the server admin), which owns the tables and runs migrations.')
param ownerLogin string = 'newday_owner'

@secure()
@description('Password of the owner role; from Key Vault (db-owner-password), never in the repo.')
param ownerPassword string

var serverName = 'psql-newdayerp-dev'

// Name resolution for the server inside the network (a VNet-integrated server needs a private zone).
resource zone 'Microsoft.Network/privateDnsZones@2024-06-01' = {
  name: 'newdayerp-dev.private.postgres.database.azure.com'
  location: 'global'
  tags: tags
}

resource zoneLink 'Microsoft.Network/privateDnsZones/virtualNetworkLinks@2024-06-01' = {
  parent: zone
  name: 'vnet-newdayerp-dev'
  location: 'global'
  tags: tags
  properties: {
    registrationEnabled: false
    virtualNetwork: { id: vnetId }
  }
}

resource server 'Microsoft.DBforPostgreSQL/flexibleServers@2024-08-01' = {
  name: serverName
  location: location
  tags: tags
  sku: { name: 'Standard_B1ms', tier: 'Burstable' }
  properties: {
    version: '17'
    // Without a zone, Sweden Central answered SkuNotAvailable for B1ms; zone 1 as in the kernel spike (#22).
    availabilityZone: '1'
    administratorLogin: ownerLogin
    administratorLoginPassword: ownerPassword
    authConfig: { passwordAuth: 'Enabled', activeDirectoryAuth: 'Disabled' }
    storage: { storageSizeGB: 32, autoGrow: 'Disabled' }
    backup: { backupRetentionDays: 7, geoRedundantBackup: 'Disabled' }
    highAvailability: { mode: 'Disabled' }
    network: {
      delegatedSubnetResourceId: subnetId
      privateDnsZoneArmResourceId: zone.id
      publicNetworkAccess: 'Disabled'
    }
  }
  dependsOn: [ zoneLink ]
}

resource database 'Microsoft.DBforPostgreSQL/flexibleServers/databases@2024-08-01' = {
  parent: server
  name: 'newday'
  properties: { charset: 'UTF8', collation: 'en_US.utf8' }
}

output serverName string = server.name
output serverId string = server.id
output fqdn string = server.properties.fullyQualifiedDomainName
output ownerLogin string = ownerLogin
output databaseName string = database.name
