// Key Vault Secrets User on single secrets, never on the whole vault: the server reads its own secrets
// (app role password, token certificates, the admin's sign-in password and, with Entra sign-in, the app
// registration's certificate, and the secrets a hoster named for modules of their own), the migration job the two database passwords (the two projection jobs run
// with its identity and are given only the app role's), and the dbinit job the owner password. The secrets
// must exist (deploy.sh; entra.sh for the registration's certificate).
param vaultName string
param serverPrincipalId string
param migratePrincipalId string
param dbinitPrincipalId string

@description('True when the server signs people in through Entra: it then also reads the certificate of the app registration.')
param entraSignIn bool = false

@description('Names of more secrets the server reads (NEWDAY_SERVER_SECRET__ lines in infra/.env). A name may come twice.')
param extraServerSecrets array = []

var secretsUser = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '4633458b-17de-408a-b874-0445c86b69e6')

var grants = concat(entraSignIn ? [
  { secret: 'identity-entra-client', principal: serverPrincipalId }
] : [], [
  { secret: 'db-app-password', principal: serverPrincipalId }
  { secret: 'identity-signing', principal: serverPrincipalId }
  { secret: 'identity-encryption', principal: serverPrincipalId }
  { secret: 'identity-dev-password-admin', principal: serverPrincipalId }
  { secret: 'db-owner-password', principal: migratePrincipalId }
  { secret: 'db-app-password', principal: migratePrincipalId }
  { secret: 'db-owner-password', principal: dbinitPrincipalId }
], map(union(extraServerSecrets, []), name => { secret: name, principal: serverPrincipalId }))

resource vault 'Microsoft.KeyVault/vaults@2023-07-01' existing = {
  name: vaultName
}

resource secrets 'Microsoft.KeyVault/vaults/secrets@2023-07-01' existing = [for grant in grants: {
  parent: vault
  name: grant.secret
}]

resource access 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for (grant, i) in grants: {
  name: guid(secrets[i].id, grant.principal, secretsUser)
  scope: secrets[i]
  properties: { roleDefinitionId: secretsUser, principalId: grant.principal, principalType: 'ServicePrincipal' }
}]
