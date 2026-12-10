// Key Vault Secrets User on single secrets, never on the whole vault: the server reads its own secrets
// (app role password, token certificates, dev passwords) and the migration job reads the two database
// passwords. Only the migration job can read the owner password. The secrets must exist (deploy.sh).
param vaultName string
param serverPrincipalId string
param migratePrincipalId string

@description('The PostgreSQL container (fallback) reads the owner password to initialise the database; empty in flexible mode.')
param postgresPrincipalId string

var secretsUser = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '4633458b-17de-408a-b874-0445c86b69e6')

var grants = [
  { secret: 'db-app-password', principal: serverPrincipalId }
  { secret: 'identity-signing', principal: serverPrincipalId }
  { secret: 'identity-encryption', principal: serverPrincipalId }
  { secret: 'identity-dev-password-admin', principal: serverPrincipalId }
  { secret: 'identity-dev-password-accountant', principal: serverPrincipalId }
  { secret: 'db-owner-password', principal: migratePrincipalId }
  { secret: 'db-app-password', principal: migratePrincipalId }
]

var postgresGrants = empty(postgresPrincipalId) ? [] : [ { secret: 'db-owner-password', principal: postgresPrincipalId } ]
var allGrants = concat(grants, postgresGrants)

resource vault 'Microsoft.KeyVault/vaults@2023-07-01' existing = {
  name: vaultName
}

resource secrets 'Microsoft.KeyVault/vaults/secrets@2023-07-01' existing = [for grant in allGrants: {
  parent: vault
  name: grant.secret
}]

resource access 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for (grant, i) in allGrants: {
  name: guid(secrets[i].id, grant.principal, secretsUser)
  scope: secrets[i]
  properties: { roleDefinitionId: secretsUser, principalId: grant.principal, principalType: 'ServicePrincipal' }
}]
