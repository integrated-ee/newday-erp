// FALLBACK while Burstable PostgreSQL Flexible Server is not available to this subscription in Sweden
// Central (SkuNotAvailable; a support request is open): PostgreSQL 17 as a container app in the
// dev environment, data on an Azure Files share. Dev only: no managed backups, no TLS (traffic stays in
// the environment's network), one replica. Switch back with postgresMode = 'flexible' (main.bicep).
//
// Never run two replicas or two revisions at once on the same data directory: maxReplicas is 1 and the
// template only changes when the image or settings do; stop the app before changing it.
param location string
param tags object
param environmentName string
param identityId string
param registryServer string
param keyVaultUri string
param storageAccountName string

@description('PostgreSQL 17 image, imported into the dev registry by deploy.sh.')
param image string

param ownerLogin string = 'newday_owner'

resource environment 'Microsoft.App/managedEnvironments@2024-03-01' existing = {
  name: environmentName
}

resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' existing = {
  name: storageAccountName
}

resource fileService 'Microsoft.Storage/storageAccounts/fileServices@2023-05-01' = {
  parent: storage
  name: 'default'
}

resource share 'Microsoft.Storage/storageAccounts/fileServices/shares@2023-05-01' = {
  parent: fileService
  name: 'pgdata'
  properties: { shareQuota: 32, accessTier: 'TransactionOptimized' }
}

resource envStorage 'Microsoft.App/managedEnvironments/storages@2024-03-01' = {
  parent: environment
  name: 'pgdata'
  properties: {
    azureFile: {
      accountName: storage.name
      accountKey: storage.listKeys().keys[0].value
      shareName: share.name
      accessMode: 'ReadWrite'
    }
  }
}

resource postgres 'Microsoft.App/containerApps@2024-03-01' = {
  name: 'postgres'
  location: location
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${identityId}': {} }
  }
  properties: {
    environmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: {
      activeRevisionsMode: 'Single'
      // Reachable only inside the environment, as TCP on 5432.
      ingress: {
        external: false
        transport: 'tcp'
        targetPort: 5432
        exposedPort: 5432
      }
      registries: [ { server: registryServer, identity: identityId } ]
      secrets: [
        { name: 'db-owner-password', keyVaultUrl: '${keyVaultUri}secrets/db-owner-password', identity: identityId }
      ]
    }
    template: {
      containers: [
        {
          name: 'postgres'
          image: image
          resources: { cpu: json('0.5'), memory: '1Gi' }
          env: [
            { name: 'POSTGRES_USER', value: ownerLogin }
            { name: 'POSTGRES_PASSWORD', secretRef: 'db-owner-password' }
            { name: 'POSTGRES_DB', value: 'newday' }
            { name: 'PGDATA', value: '/var/lib/postgresql/data/pgdata' }
          ]
          volumeMounts: [ { volumeName: 'pgdata', mountPath: '/var/lib/postgresql/data' } ]
          probes: [
            { type: 'Startup', tcpSocket: { port: 5432 }, periodSeconds: 5, failureThreshold: 60 }
            { type: 'Liveness', tcpSocket: { port: 5432 }, periodSeconds: 30 }
          ]
        }
      ]
      volumes: [
        {
          name: 'pgdata'
          storageType: 'AzureFile'
          storageName: envStorage.name
          // The image's postgres user is uid/gid 999; PostgreSQL wants its data directory private (0700).
          mountOptions: 'uid=999,gid=999,dir_mode=0700,file_mode=0600,nobrl,mfsymlinks,cache=strict'
        }
      ]
      scale: { minReplicas: 1, maxReplicas: 1 }
    }
  }
}

output appName string = postgres.name
output resourceId string = postgres.id
// The app name: other apps in the environment reach a TCP app by name on its exposed port (the internal
// FQDN did not connect from the VNet-integrated environment).
output fqdn string = postgres.name
output ownerLogin string = ownerLogin
