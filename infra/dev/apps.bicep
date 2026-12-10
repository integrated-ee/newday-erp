// The dev environment's apps: `server` (NewDay.Server: REST, MCP, token service) at api.dev.newdayerp.com,
// `web` (the static web app behind nginx) at app.dev.newdayerp.com, and the `migrate` job that brings the
// database up to date as the owner role. Secrets are Key Vault references read by the apps' managed identity.
param location string
param tags object
param environmentName string
@description('User-assigned identities: the server reads its own secrets, the job the database passwords, web nothing.')
param serverIdentityId string
param migrateIdentityId string
param webIdentityId string
param registryServer string
param keyVaultUri string
param postgresFqdn string
param ownerLogin string

@description('VerifyFull for Flexible Server; Disable for the container fallback (no TLS inside the environment).')
param postgresSslMode string = 'VerifyFull'

@description('Image of the server and the migration job, e.g. <registry>/newday-server:<sha>.')
param serverImage string

@description('Image of the web app, e.g. <registry>/newday-web:<sha>.')
param webImage string

@description('True once the managed certificates exist (deploy.sh checks); false runs the first-time add/certify/bind sequence.')
param certificatesExist bool = false

param zone string = 'newdayerp.com'
param apiHost string = 'api.dev'
param webHost string = 'app.dev'

@description('The app role the server runs as; created by the migration job.')
param appRole string = 'newday_app'

resource environment 'Microsoft.App/managedEnvironments@2024-03-01' existing = {
  name: environmentName
}

var apiDomain = '${apiHost}.${zone}'
var webDomain = '${webHost}.${zone}'
var apiOrigin = 'https://${apiDomain}'
var webOrigin = 'https://${webDomain}'
var kvSecret = '${keyVaultUri}secrets/'
// GSS Encryption Mode=Disable: no Kerberos here, and the image has no libgssapi (Npgsql would log an error per connection).
var database = 'Host=${postgresFqdn};Port=5432;Database=newday;SSL Mode=${postgresSslMode};GSS Encryption Mode=Disable'

// CNAME and domain-verification TXT records in the shared zone. The app's address is known before it exists.
module records 'dns-records.bicep' = {
  name: 'dev-dns-records'
  scope: resourceGroup('rg-newdayerp-shared')
  params: {
    zone: zone
    records: [
      { name: apiHost, target: 'server.${environment.properties.defaultDomain}' }
      { name: webHost, target: 'web.${environment.properties.defaultDomain}' }
    ]
    verificationId: environment.properties.customDomainConfiguration.customDomainVerificationId
  }
}

var serverSecrets = [
  { name: 'db-app-password', keyVaultUrl: '${kvSecret}db-app-password', identity: serverIdentityId }
  // Key Vault certificates: their secret is the PKCS#12 (base64) with the private key.
  { name: 'identity-signing-certificate', keyVaultUrl: '${kvSecret}identity-signing', identity: serverIdentityId }
  { name: 'identity-encryption-certificate', keyVaultUrl: '${kvSecret}identity-encryption', identity: serverIdentityId }
  { name: 'identity-dev-password-admin', keyVaultUrl: '${kvSecret}identity-dev-password-admin', identity: serverIdentityId }
  { name: 'identity-dev-password-accountant', keyVaultUrl: '${kvSecret}identity-dev-password-accountant', identity: serverIdentityId }
]

var serverEnv = [
  // Never Development or Testing: development stand-ins trust those names (#194 item 6).
  { name: 'ASPNETCORE_ENVIRONMENT', value: 'Staging' }
  // TLS ends at the Container Apps ingress; the server must see https and the public host.
  { name: 'ASPNETCORE_FORWARDEDHEADERS_ENABLED', value: 'true' }
  { name: 'ConnectionStrings__newday', value: '${database};Username=${appRole}' }
  { name: 'PGPASSWORD', secretRef: 'db-app-password' }
  { name: 'Database__MigrateOnStartup', value: 'false' }
  { name: 'Identity__Issuer', value: '${apiOrigin}/' }
  { name: 'Identity__DevPasswordSignIn', value: 'true' }
  // The Estonian demo company, three customers and a USD rate (R1; ADR 0008 item 9).
  { name: 'Seed__DemoData', value: 'true' }
  { name: 'ExchangeRates__Ecb__Url', value: 'https://www.ecb.europa.eu/stats/eurofxref/eurofxref-daily.xml' }
  { name: 'Identity__WebRedirectUris__0', value: '${webOrigin}/signin-callback' }
  { name: 'Cors__AllowedOrigins__0', value: webOrigin }
  { name: 'Secrets__identity-signing-certificate', secretRef: 'identity-signing-certificate' }
  { name: 'Secrets__identity-encryption-certificate', secretRef: 'identity-encryption-certificate' }
  { name: 'Secrets__identity-dev-password-admin', secretRef: 'identity-dev-password-admin' }
  { name: 'Secrets__identity-dev-password-accountant', secretRef: 'identity-dev-password-accountant' }
]

var webEnv = [
  { name: 'API_ORIGIN', value: apiOrigin }
]

var managedCertificates = '${environment.id}/managedCertificates/'

// First deployment only: add the domains unbound, so the managed certificates can be issued.
module serverAdd 'app.bicep' = if (!certificatesExist) {
  name: 'dev-app-server-add'
  params: {
    location: location
    tags: tags
    environmentId: environment.id
    identityId: serverIdentityId
    registryServer: registryServer
    name: 'server'
    image: serverImage
    targetPort: 8080
    cpu: '0.5'
    memory: '1Gi'
    env: serverEnv
    secrets: serverSecrets
    probePath: '/alive'
    customDomain: apiDomain
  }
  dependsOn: [ records ]
}

module webAdd 'app.bicep' = if (!certificatesExist) {
  name: 'dev-app-web-add'
  params: {
    location: location
    tags: tags
    environmentId: environment.id
    identityId: webIdentityId
    registryServer: registryServer
    name: 'web'
    image: webImage
    targetPort: 8080
    cpu: '0.25'
    memory: '0.5Gi'
    env: webEnv
    probePath: '/healthz'
    customDomain: webDomain
  }
  dependsOn: [ records ]
}

// Managed (DigiCert) certificates, validated by the CNAME records; CAA in the zone allows digicert.com.
resource apiCertificate 'Microsoft.App/managedEnvironments/managedCertificates@2024-03-01' = if (!certificatesExist) {
  parent: environment
  name: 'mc-api-dev'
  location: location
  tags: tags
  properties: { subjectName: apiDomain, domainControlValidation: 'CNAME' }
  dependsOn: [ serverAdd ]
}

resource webCertificate 'Microsoft.App/managedEnvironments/managedCertificates@2024-03-01' = if (!certificatesExist) {
  parent: environment
  name: 'mc-app-dev'
  location: location
  tags: tags
  properties: { subjectName: webDomain, domainControlValidation: 'CNAME' }
  dependsOn: [ webAdd ]
}

module server 'app.bicep' = {
  name: 'dev-app-server'
  params: {
    location: location
    tags: tags
    environmentId: environment.id
    identityId: serverIdentityId
    registryServer: registryServer
    name: 'server'
    image: serverImage
    targetPort: 8080
    cpu: '0.5'
    memory: '1Gi'
    env: serverEnv
    secrets: serverSecrets
    probePath: '/alive'
    customDomain: apiDomain
    certificateId: '${managedCertificates}mc-api-dev'
  }
  dependsOn: [ records, apiCertificate ]
}

module web 'app.bicep' = {
  name: 'dev-app-web'
  params: {
    location: location
    tags: tags
    environmentId: environment.id
    identityId: webIdentityId
    registryServer: registryServer
    name: 'web'
    image: webImage
    targetPort: 8080
    cpu: '0.25'
    memory: '0.5Gi'
    env: webEnv
    probePath: '/healthz'
    customDomain: webDomain
    certificateId: '${managedCertificates}mc-app-dev'
  }
  dependsOn: [ records, webCertificate ]
}

// Migrations as the owner role, before a new server version starts: kernel and identity tables, and the
// app role with its password and grants. Started by deploy.sh and the deploy workflow.
resource migrate 'Microsoft.App/jobs@2024-03-01' = {
  name: 'migrate'
  location: location
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${migrateIdentityId}': {} }
  }
  properties: {
    environmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: {
      triggerType: 'Manual'
      manualTriggerConfig: { parallelism: 1, replicaCompletionCount: 1 }
      replicaTimeout: 600
      replicaRetryLimit: 0
      registries: [ { server: registryServer, identity: migrateIdentityId } ]
      secrets: [
        { name: 'db-owner-password', keyVaultUrl: '${kvSecret}db-owner-password', identity: migrateIdentityId }
        { name: 'db-app-password', keyVaultUrl: '${kvSecret}db-app-password', identity: migrateIdentityId }
      ]
    }
    template: {
      containers: [
        {
          name: 'migrate'
          image: serverImage
          args: [ 'migrate' ]
          resources: { cpu: json('0.5'), memory: '1Gi' }
          env: [
            { name: 'ASPNETCORE_ENVIRONMENT', value: 'Staging' }
            { name: 'ConnectionStrings__newday', value: '${database};Username=${ownerLogin}' }
            { name: 'PGPASSWORD', secretRef: 'db-owner-password' }
            { name: 'Database__AppRole', value: appRole }
            { name: 'Secrets__db-app-password', secretRef: 'db-app-password' }
          ]
        }
      ]
    }
  }
}

output apiUrl string = apiOrigin
output webUrl string = webOrigin
output serverFqdn string = server.outputs.fqdn
output webFqdn string = web.outputs.fqdn
