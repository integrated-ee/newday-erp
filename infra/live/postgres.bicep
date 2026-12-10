// PostgreSQL 17 for the live environment: Burstable, 32 GB, always on, 35 days of point-in-time restore.
// With privateNetwork it is reachable only from the live network (no public endpoint); without, only
// from Azure addresses, over TLS, with the two long random passwords. Two databases: `newday` (the books and
// the identity store) and `newday_keys` (the personal-data key store, spec personal-data decision 4).
// The admin login is the owner role that runs migrations; the server runs as a separate app role that
// owns nothing in `newday` (created by the migration job, see NewDay.Server `migrate`).
//
// Not the design doc's production database (General Purpose, zone-redundant, geo-redundant backup,
// key store on its own server): a deliberate low-cost step for our own books, see infra/README.md.
param location string
param tags object

@description('Name of the server. After a point-in-time restore: the restored server (infra/README.md, Restore).')
param serverName string

@description('True: the server joins the live network (vnetId, subnetId) and has no public endpoint. Fixed at creation.')
param privateNetwork bool
param vnetId string
param subnetId string

@description('Disk size. deploy.sh passes the current size once autogrow has made it larger: a disk cannot shrink.')
@minValue(32)
param storageGb int = 32

@description('Burstable size. B1ms allows 50 connections (35 for the apps); B2s about 430.')
@allowed([ 'Standard_B1ms', 'Standard_B2s' ])
param skuName string = 'Standard_B1ms'

@description('Login of the owner role (the server admin), which owns the tables and runs migrations.')
param ownerLogin string = 'newday_owner'

@secure()
@description('Password of the owner role; from Key Vault (db-owner-password), never in the repo.')
param ownerPassword string

// Name resolution for the server inside the network (a VNet-integrated server needs a private zone).
resource zone 'Microsoft.Network/privateDnsZones@2024-06-01' = if (privateNetwork) {
  name: 'newdayerp-live.private.postgres.database.azure.com'
  location: 'global'
  tags: tags
}

resource zoneLink 'Microsoft.Network/privateDnsZones/virtualNetworkLinks@2024-06-01' = if (privateNetwork) {
  parent: zone
  name: 'vnet-newdayerp-live'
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
  sku: { name: skuName, tier: 'Burstable' }
  properties: {
    version: '17'
    // A zone is named: without one, Sweden Central answered SkuNotAvailable for B1ms
    // (infra/dev/postgres.bicep). Zone 1 is where North Europe granted the size on 9 Dec 2026; the restore
    // command in infra/README.md names it too.
    availabilityZone: '1'
    administratorLogin: ownerLogin
    administratorLoginPassword: ownerPassword
    authConfig: { passwordAuth: 'Enabled', activeDirectoryAuth: 'Disabled' }
    // A full disk makes the server read-only, so let it grow (it only ever grows).
    storage: { storageSizeGB: storageGb, autoGrow: 'Enabled' }
    // The longest retention there is. Geo-redundant backup can only be chosen at creation; left off
    // for cost (moving to it later means a new server and a dump and restore).
    backup: { backupRetentionDays: 35, geoRedundantBackup: 'Disabled' }
    highAvailability: { mode: 'Disabled' }
    // Patching restarts the server: from Saturday 22:00 UTC, which is Sunday 00:00 or 01:00 in Tallinn,
    // two hours or more before the server's nightly window (apps.bicep).
    maintenanceWindow: { customWindow: 'Enabled', dayOfWeek: 6, startHour: 22, startMinute: 0 }
    network: privateNetwork
      ? { delegatedSubnetResourceId: subnetId, privateDnsZoneArmResourceId: zone.id, publicNetworkAccess: 'Disabled' }
      : { publicNetworkAccess: 'Enabled' }
  }
  dependsOn: [ zoneLink ]
}

// Without a network of its own the environment has no fixed outbound address, so the narrowest rule there
// is: connections from Azure addresses only (the range 0.0.0.0-0.0.0.0 is how Azure spells that; the name
// is the one the portal gives it). Anything hosted in Azure, in any tenant, can then reach the port; TLS is
// required and the two passwords are 32 random characters.
resource azureOnly 'Microsoft.DBforPostgreSQL/flexibleServers/firewallRules@2024-08-01' = if (!privateNetwork) {
  parent: server
  name: 'AllowAllAzureServicesAndResourcesWithinAzureIps'
  properties: { startIpAddress: '0.0.0.0', endIpAddress: '0.0.0.0' }
  dependsOn: [ keysDatabase ]
}

resource database 'Microsoft.DBforPostgreSQL/flexibleServers/databases@2024-08-01' = {
  parent: server
  name: 'newday'
  properties: { charset: 'UTF8', collation: 'en_US.utf8' }
}

// The key store's default name: the tenant database's name plus `_keys`
// (PostgresPersonalDataKeyStore.DefaultConnectionString). The app role cannot create a database, so it
// exists before the server first needs it; the `dbinit` job gives the app role its rights in it.
resource keysDatabase 'Microsoft.DBforPostgreSQL/flexibleServers/databases@2024-08-01' = {
  parent: server
  name: '${database.name}_keys'
  properties: { charset: 'UTF8', collation: 'en_US.utf8' }
}

// Deleting the server (or its resource group) is refused until this lock is removed on purpose.
resource deleteLock 'Microsoft.Authorization/locks@2020-05-01' = {
  name: 'live-data'
  scope: server
  properties: {
    level: 'CanNotDelete'
    notes: 'Holds the live books. See infra/README.md (live, tear down).'
  }
}

output serverName string = server.name
output fqdn string = server.properties.fullyQualifiedDomainName
output ownerLogin string = ownerLogin
output databaseName string = database.name
output keysDatabaseName string = keysDatabase.name
