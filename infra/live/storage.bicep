// The live storage account: the blob store's folder (attachments, rendered PDFs, statement files) and the
// erasure log, as Azure Files shares mounted into the server (apps.bicep). Zone-redundant: these are
// source documents with a seven-year life. backup.bicep backs the shares up every day.
param name string
param location string
param tags object

@description('The shares: [{ name, quotaGb }].')
param shares array

@description('The apps\' subnet when the environment has a network of its own: data access then only from there (service endpoint). Empty: the shares are reached over the public endpoint, with the account key, over encrypted SMB.')
param subnetId string

resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: name
  location: location
  tags: tags
  kind: 'StorageV2'
  sku: { name: 'Standard_ZRS' }
  properties: {
    minimumTlsVersion: 'TLS1_2'
    allowBlobPublicAccess: false
    supportsHttpsTrafficOnly: true
    // AzureServices lets Azure Backup reach the shares when everything else is denied.
    networkAcls: empty(subnetId)
      ? { defaultAction: 'Allow', bypass: 'AzureServices' }
      : { defaultAction: 'Deny', bypass: 'AzureServices', virtualNetworkRules: [ { id: subnetId, action: 'Allow' } ] }
  }
}

resource fileService 'Microsoft.Storage/storageAccounts/fileServices@2023-05-01' = {
  parent: storage
  name: 'default'
  properties: {
    // A share deleted by mistake can be brought back for 14 days.
    shareDeleteRetentionPolicy: { enabled: true, days: 14 }
  }
}

// Pay for use: the quota is only a ceiling.
resource fileShares 'Microsoft.Storage/storageAccounts/fileServices/shares@2023-05-01' = [for share in shares: {
  parent: fileService
  name: share.name
  properties: { shareQuota: share.quotaGb, accessTier: 'TransactionOptimized' }
}]

// Deleting the account (or its resource group) is refused until this lock is removed on purpose.
resource deleteLock 'Microsoft.Authorization/locks@2020-05-01' = {
  name: 'live-data'
  scope: storage
  properties: {
    level: 'CanNotDelete'
    notes: 'Holds the live blob store and erasure log. See infra/README.md (live, tear down).'
  }
}

output name string = storage.name
