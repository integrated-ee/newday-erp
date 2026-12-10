// Daily backup of the file shares (Azure Backup): the blob store's folder and the erasure log. Point-in-time
// restore covers only the database; without this, a file deleted or overwritten inside a share could not
// be brought back (share soft delete only restores a share deleted as a whole), and the erasure log is the
// file the kernel checks on every start. Snapshots are kept 30 days. They live in the same storage
// account, which is zone-redundant and has a delete lock: this guards against a lost or damaged file, not
// against losing the account.
param location string
param tags object
param storageAccountName string

@description('Names of the shares to back up.')
param shareNames array

resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' existing = {
  name: storageAccountName
}

resource vault 'Microsoft.RecoveryServices/vaults@2024-04-01' = {
  name: 'rsv-newdayerp-live'
  location: location
  tags: tags
  sku: { name: 'RS0', tier: 'Standard' }
  properties: { publicNetworkAccess: 'Enabled' }
}

// 02:00 UTC: after the server's nightly window (03:00 in Tallinn is 00:00 or 01:00 UTC). Only the time of
// day counts in these values.
var runTimes = [ '2026-01-01T02:00:00Z' ]

resource daily 'Microsoft.RecoveryServices/vaults/backupPolicies@2024-04-01' = {
  parent: vault
  name: 'files-daily-30'
  properties: {
    backupManagementType: 'AzureStorage'
    workLoadType: 'AzureFileShare'
    timeZone: 'UTC'
    schedulePolicy: {
      schedulePolicyType: 'SimpleSchedulePolicy'
      scheduleRunFrequency: 'Daily'
      scheduleRunTimes: runTimes
    }
    retentionPolicy: {
      retentionPolicyType: 'LongTermRetentionPolicy'
      dailySchedule: {
        retentionTimes: runTimes
        retentionDuration: { count: 30, durationType: 'Days' }
      }
    }
  }
}

// Registers the storage account with the vault. The name is the form Azure Backup expects.
resource container 'Microsoft.RecoveryServices/vaults/backupFabrics/protectionContainers@2024-04-01' = {
  name: '${vault.name}/Azure/storagecontainer;Storage;${resourceGroup().name};${storage.name}'
  properties: {
    backupManagementType: 'AzureStorage'
    containerType: 'StorageContainer'
    sourceResourceId: storage.id
  }
}

// One at a time: the vault refuses two registrations on one account at once.
@batchSize(1)
resource items 'Microsoft.RecoveryServices/vaults/backupFabrics/protectionContainers/protectedItems@2024-04-01' = [for share in shareNames: {
  parent: container
  name: 'AzureFileShare;${share}'
  properties: {
    protectedItemType: 'AzureFileShareProtectedItem'
    sourceResourceId: storage.id
    policyId: daily.id
  }
}]
