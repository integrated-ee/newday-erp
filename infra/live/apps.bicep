// The live environment's apps: `server` (NewDay.Server: REST, MCP, token service) at api.live.newdayerp.com,
// `web` (the static web app behind nginx) at live.newdayerp.com, `gotenberg` (PDF rendering, reachable
// only from the other apps), the `migrate` job that brings the database up to date as the owner role,
// the `dbinit` job that gives the app role its rights in the key database, and two jobs about projections:
// `check-new-projections`, which a release asks, and `rebuild-projections`, which a person runs. Secrets are
// Key Vault references read by each workload's own managed identity.
param location string
param tags object
param environmentName string
@description('User-assigned identities: the server reads its own secrets, the jobs the database passwords, web and gotenberg nothing.')
param serverIdentityId string
param migrateIdentityId string
param webIdentityId string
param gotenbergIdentityId string
param dbinitIdentityId string
param registryServer string
param keyVaultUri string
param storageAccountName string
param postgresFqdn string
param ownerLogin string
param databaseName string
param keysDatabaseName string

@description('Image of the server and of the jobs that run a mode of it, e.g. <registry>/newday-server:<sha>.')
param serverImage string

@description('Image of the web app, e.g. <registry>/newday-web:<sha>.')
param webImage string

@description('Gotenberg 8 image in the live registry, pinned by digest (deploy.sh imports it).')
param gotenbergImage string

@description('PostgreSQL 17 image in the live registry, pinned by digest (deploy.sh imports it); the dbinit job runs its psql.')
param postgresImage string

@description('True once the managed certificates exist (deploy.sh checks); false runs the first-time add/certify/bind sequence.')
param certificatesExist bool = false

@description('False only on the very first deployment: everything here except the three apps, so the migration can run before the server first starts.')
param startApps bool = true

@description('0: the server sleeps when nobody uses it and is woken by a request and once a night. 1: always on.')
@allowed([ 0, 1 ])
param serverMinReplicas int = 0

@description('CIDR ranges allowed to reach the server and the web app; empty allows everyone.')
param allowedIpRanges array = []

param zone string = 'newdayerp.com'
param apiHost string = 'api.live'
param webHost string = 'live'

@description('The app role the server runs as; created by the migration job.')
param appRole string = 'newday_app'

@description('Client (application) id of the Entra app registration people sign in through (infra/live/entra.sh); empty leaves Entra sign-in off.')
param entraClientId string = ''

@description('Whether admin@dev may sign in with a password. Only for inviting the first person of a new environment; off after that.')
param passwordSignIn bool = false

@description('Id of the one Entra directory (tenant) whose users may sign in. Needed with entraClientId.')
param entraTenantId string = ''

@description('Codes of the e-invoice channels the server must have a connection for, separated by commas; empty requires none. The server and the migration job both get it.')
param requiredChannels string = ''

@description('More settings of the server: { name, value }. No secrets: the values are kept in the deployment history. deploy.sh refuses one that the template sets itself.')
param extraSettings array = []

@description('More settings of the server whose value is a secret: { name, vaultSecret }, where vaultSecret is the name of a secret in the vault, never its value.')
param extraSecrets array = []

resource environment 'Microsoft.App/managedEnvironments@2024-03-01' existing = {
  name: environmentName
}

resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' existing = {
  name: storageAccountName
}

var apiDomain = '${apiHost}.${zone}'
var webDomain = '${webHost}.${zone}'
var apiOrigin = 'https://${apiDomain}'
var webOrigin = 'https://${webDomain}'
var kvSecret = '${keyVaultUri}secrets/'
var entraSignIn = !empty(entraClientId)
// GSS Encryption Mode=Disable: no Kerberos here, and the image has no libgssapi (Npgsql would log an error per connection).
var databaseServer = 'Host=${postgresFqdn};Port=5432;SSL Mode=VerifyFull;GSS Encryption Mode=Disable'
// The key store uses this string with the database renamed to `<database>_keys` (keysDatabaseName).
var database = '${databaseServer};Database=${databaseName}'

// The .NET images' non-root `app` user; the mounted shares belong to it.
var appUserId = 1654

// The server's files outside the database, each on its own Azure Files share (storage.bicep):
// the blob store's folder and the erasure log, which must both outlive every restart. The same names as
// `shares` in base.bicep, which creates and backs them up: change both together.
var shareNames = [ 'blobs', 'erasure-log' ]

resource shares 'Microsoft.App/managedEnvironments/storages@2024-03-01' = [for share in shareNames: {
  parent: environment
  name: share
  properties: {
    azureFile: {
      accountName: storage.name
      // Azure Files over SMB has no identity-based mount in Container Apps: the account key stays in Azure.
      accountKey: storage.listKeys().keys[0].value
      shareName: share
      accessMode: 'ReadWrite'
    }
  }
}]

var serverVolumes = [
  { name: 'blobs', storageName: 'blobs', mountPath: '/data/blobs' }
  { name: 'erasure-log', storageName: 'erasure-log', mountPath: '/data/erasure-log' }
]

// CNAME and domain-verification TXT records in the shared zone. The app's address is known before it exists.
module records 'dns-records.bicep' = {
  name: 'live-dns-records'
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

var serverSecrets = concat([
  { name: 'db-app-password', keyVaultUrl: '${kvSecret}db-app-password', identity: serverIdentityId }
  // Key Vault certificates: their secret is the PKCS#12 (base64) with the private key.
  { name: 'identity-signing-certificate', keyVaultUrl: '${kvSecret}identity-signing', identity: serverIdentityId }
  { name: 'identity-encryption-certificate', keyVaultUrl: '${kvSecret}identity-encryption', identity: serverIdentityId }
  { name: 'identity-dev-password-admin', keyVaultUrl: '${kvSecret}identity-dev-password-admin', identity: serverIdentityId }
], entraSignIn ? [
  // The app registration's certificate (entra.sh has Key Vault make it; the registration holds its public half).
  { name: 'identity-entra-client-certificate', keyVaultUrl: '${kvSecret}identity-entra-client', identity: serverIdentityId }
] : [], map(union(map(extraSecrets, setting => setting.vaultSecret), []), name => {
  // The prefix keeps them apart from the names above; deploy.sh also knows by it what a hoster named.
  name: 'ext-${name}'
  keyVaultUrl: '${kvSecret}${name}'
  identity: serverIdentityId
}))

// People sign in with their Microsoft work account. The registration is multi-tenant because the server
// accepts only the multi-tenant authority and checks the directory itself: AllowedTenants is the one
// directory whose users get past that check, and of those only invited members get in.
var entraEnv = entraSignIn ? [
  { name: 'Identity__Entra__ClientId', value: entraClientId }
  { name: 'Identity__Entra__AllowedTenants__0', value: entraTenantId }
  { name: 'Secrets__identity-entra-client-certificate', secretRef: 'identity-entra-client-certificate' }
] : []

// The server does not start, and `migrate` changes nothing, in a build that lacks one of these channels (#819).
// Left out when none is required.
var requiredChannelsEnv = empty(requiredChannels) ? [] : [
  { name: 'EInvoicing__RequiredChannels', value: requiredChannels }
]

// What a hoster's own modules need. server-settings.sh refuses a name that is set below or above: it reads the names
// out of this file, so write each setting as `{ name: '...',` on a line of its own.
var extraEnv = concat(extraSettings, map(extraSecrets, setting => { name: setting.name, secretRef: 'ext-${setting.vaultSecret}' }))

var serverEnv = concat([
  // Staging, not Production: the product cannot yet create a tenant or a first administrator there (spec
  // tenancy, decision 5), so live runs the seeded dev tenant. Never Development or Testing: development
  // stand-ins trust those names (#194 item 6).
  { name: 'ASPNETCORE_ENVIRONMENT', value: 'Staging' }
  // TLS ends at the Container Apps ingress; the server must see https and the public host.
  { name: 'ASPNETCORE_FORWARDEDHEADERS_ENABLED', value: 'true' }
  { name: 'ConnectionStrings__newday', value: '${database};Username=${appRole}' }
  { name: 'PGPASSWORD', secretRef: 'db-app-password' }
  { name: 'Database__MigrateOnStartup', value: 'false' }
  { name: 'Identity__Issuer', value: '${apiOrigin}/' }
  // On: admin@dev signs in with the password in Key Vault (identity-dev-password-admin), the way in before
  // anyone with a Microsoft account is a member, because a new member comes in by invitation only.
  // accountant@dev is seeded then too but has no password here, so it cannot sign in. Off: Microsoft only.
  { name: 'Identity__DevPasswordSignIn', value: passwordSignIn ? 'true' : 'false' }
  // Real books: no demo company and no demo documents.
  { name: 'Seed__DemoData', value: 'false' }
  { name: 'ExchangeRates__Ecb__Url', value: 'https://www.ecb.europa.eu/stats/eurofxref/eurofxref-daily.xml' }
  { name: 'Identity__WebRedirectUris__0', value: '${webOrigin}/signin-callback' }
  { name: 'Cors__AllowedOrigins__0', value: webOrigin }
  // Apps in one environment reach each other by name; plain HTTP stays inside the environment.
  { name: 'Gotenberg__Url', value: 'http://gotenberg' }
  { name: 'Storage__BlobRoot', value: '/data/blobs' }
  // Once set, never unset or emptied: the kernel refuses every call when the log is missing or older
  // than the database says (spec personal-data decision 7).
  { name: 'PersonalData__ErasureLogDirectory', value: '/data/erasure-log' }
  { name: 'Secrets__identity-signing-certificate', secretRef: 'identity-signing-certificate' }
  { name: 'Secrets__identity-encryption-certificate', secretRef: 'identity-encryption-certificate' }
  { name: 'Secrets__identity-dev-password-admin', secretRef: 'identity-dev-password-admin' }
], entraEnv, requiredChannelsEnv, extraEnv)

var webEnv = [
  { name: 'API_ORIGIN', value: apiOrigin }
]

// A sleeping server runs no schedules. One short window a night keeps a replica up, so daily work
// (exchange rates, recurring journals, maintenance) is at most a day late and never skipped: the
// scheduler runs only the latest occurrence when several are due.
var nightlyWindow = {
  name: 'nightly'
  custom: {
    type: 'cron'
    metadata: { timezone: 'Europe/Tallinn', start: '0 3 * * *', end: '20 3 * * *', desiredReplicas: '1' }
  }
}

var managedCertificates = '${environment.id}/managedCertificates/'

// PDF rendering, as in the local stack (AppHost.cs): templates are data, so no JavaScript, and Chromium
// may only load the files of the request. Scales to zero; the first render after a pause waits for it.
module gotenberg 'app.bicep' = if (startApps) {
  name: 'live-app-gotenberg'
  params: {
    location: location
    tags: tags
    environmentId: environment.id
    identityId: gotenbergIdentityId
    registryServer: registryServer
    name: 'gotenberg'
    image: gotenbergImage
    args: [ 'gotenberg', '--chromium-disable-javascript=true', '--chromium-allow-list=^file:///tmp/.*' ]
    targetPort: 3000
    cpu: '0.5'
    memory: '1Gi'
    probePath: '/health'
    external: false
    allowInsecure: true
  }
}

// First deployment only: add the domains unbound, so the managed certificates can be issued.
module serverAdd 'app.bicep' = if (startApps && !certificatesExist) {
  name: 'live-app-server-add'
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
    allowedIpRanges: allowedIpRanges
    volumes: serverVolumes
    runAsId: appUserId
    minReplicas: serverMinReplicas
    extraScaleRules: [ nightlyWindow ]
  }
  dependsOn: [ records, shares ]
}

module webAdd 'app.bicep' = if (startApps && !certificatesExist) {
  name: 'live-app-web-add'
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
    allowedIpRanges: allowedIpRanges
  }
  dependsOn: [ records ]
}

// Managed (DigiCert) certificates, validated by the CNAME records; CAA in the zone allows digicert.com.
resource apiCertificate 'Microsoft.App/managedEnvironments/managedCertificates@2024-03-01' = if (startApps && !certificatesExist) {
  parent: environment
  name: 'mc-api-live'
  location: location
  tags: tags
  properties: { subjectName: apiDomain, domainControlValidation: 'CNAME' }
  dependsOn: [ serverAdd ]
}

resource webCertificate 'Microsoft.App/managedEnvironments/managedCertificates@2024-03-01' = if (startApps && !certificatesExist) {
  parent: environment
  name: 'mc-web-live'
  location: location
  tags: tags
  properties: { subjectName: webDomain, domainControlValidation: 'CNAME' }
  dependsOn: [ webAdd ]
}

module server 'app.bicep' = if (startApps) {
  name: 'live-app-server'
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
    certificateId: '${managedCertificates}mc-api-live'
    allowedIpRanges: allowedIpRanges
    volumes: serverVolumes
    runAsId: appUserId
    minReplicas: serverMinReplicas
    extraScaleRules: [ nightlyWindow ]
  }
  dependsOn: [ records, shares, apiCertificate ]
}

module web 'app.bicep' = if (startApps) {
  name: 'live-app-web'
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
    certificateId: '${managedCertificates}mc-web-live'
    allowedIpRanges: allowedIpRanges
  }
  dependsOn: [ records, webCertificate ]
}

// Migrations as the owner role, before a new server version starts: kernel and identity tables, and the
// app role with its password and grants. Started by release.sh.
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
          env: concat([
            { name: 'ASPNETCORE_ENVIRONMENT', value: 'Staging' }
            { name: 'ConnectionStrings__newday', value: '${database};Username=${ownerLogin}' }
            { name: 'PGPASSWORD', secretRef: 'db-owner-password' }
            { name: 'Database__AppRole', value: appRole }
            { name: 'Secrets__db-app-password', secretRef: 'db-app-password' }
          ], requiredChannelsEnv)
        }
      ]
    }
  }
}

// The app role's rights in the key database. The `migrate` mode knows only the tenant database, and the
// app role cannot create a database, so without this the first save of personal data fails. The app role
// creates and owns its one table there (PostgresPersonalDataKeyStore). Idempotent; run by release.sh
// after `migrate` (which creates the role).
resource dbinit 'Microsoft.App/jobs@2024-03-01' = {
  name: 'dbinit'
  location: location
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${dbinitIdentityId}': {} }
  }
  properties: {
    environmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: {
      triggerType: 'Manual'
      manualTriggerConfig: { parallelism: 1, replicaCompletionCount: 1 }
      replicaTimeout: 300
      replicaRetryLimit: 0
      registries: [ { server: registryServer, identity: dbinitIdentityId } ]
      secrets: [
        { name: 'db-owner-password', keyVaultUrl: '${kvSecret}db-owner-password', identity: dbinitIdentityId }
      ]
    }
    template: {
      containers: [
        {
          name: 'dbinit'
          image: postgresImage
          command: [ 'psql' ]
          args: [
            '--no-psqlrc'
            '--set=ON_ERROR_STOP=1'
            '--command=GRANT CONNECT ON DATABASE "${keysDatabaseName}" TO "${appRole}"'
            '--command=GRANT USAGE, CREATE ON SCHEMA public TO "${appRole}"'
          ]
          resources: { cpu: json('0.25'), memory: '0.5Gi' }
          env: [
            { name: 'PGHOST', value: postgresFqdn }
            { name: 'PGPORT', value: '5432' }
            { name: 'PGDATABASE', value: keysDatabaseName }
            { name: 'PGUSER', value: ownerLogin }
            { name: 'PGPASSWORD', secretRef: 'db-owner-password' }
            // Encrypted, but the server's certificate is not checked: the PostgreSQL image carries no
            // certificate authorities to check it against. The server itself connects with VerifyFull.
            { name: 'PGSSLMODE', value: 'require' }
            { name: 'PGCONNECT_TIMEOUT', value: '30' }
          ]
        }
      ]
    }
  }
}

// The two projection jobs run a mode of the server's image that signs in as the app role, like the server
// (#826, src/NewDay.Host/ProjectionModes.cs). They get only the settings their mode reads. So an older image,
// which knows neither mode and would start the server instead, stops at once for want of the token service's
// certificates, before it opens a connection: it cannot pass for an answer.
//
// They run with `migrate`'s identity, which may also read the owner's password, though they need only the app
// role's. An identity of their own would keep nothing from them: the same image runs as `migrate` in every
// release, with both passwords. And its new rights would have to spread before the first run that needs them.
var appRoleSecrets = [
  { name: 'db-app-password', keyVaultUrl: '${kvSecret}db-app-password', identity: migrateIdentityId }
]
var appRoleEnv = [
  { name: 'ASPNETCORE_ENVIRONMENT', value: 'Staging' }
  { name: 'ConnectionStrings__newday', value: '${database};Username=${appRole}' }
  { name: 'PGPASSWORD', secretRef: 'db-app-password' }
]

// Would the first start of a new version build a projection or a list index on this database? release.sh asks
// before it starts one, because the old server must stop first if so (infra/README.md, live, "New
// projections"). Only reads. No retries: one run, one answer.
resource checkNewProjections 'Microsoft.App/jobs@2024-03-01' = {
  name: 'check-new-projections'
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
      secrets: appRoleSecrets
    }
    template: {
      containers: [
        {
          name: 'check-new-projections'
          image: serverImage
          args: [ 'check-new-projections' ]
          resources: { cpu: json('0.5'), memory: '1Gi' }
          env: concat(appRoleEnv, [
            // Azure shows a job's log only while the job runs: it stays up this long after its answer, so that
            // release.sh gets to read it.
            { name: 'CheckNewProjections__HoldSeconds', value: '60' }
          ])
        }
      ]
    }
  }
}

// Builds every projection and list index again from the books, after an old server committed beside a new one.
// Run by hand while the server is stopped (infra/README.md, live, "New projections"); release.sh never runs it.
// It starts the kernel as the server does, so it needs the erasure log, which expects one writer. A rebuild
// holds the whole event log in memory: twice the server's.
resource rebuildProjections 'Microsoft.App/jobs@2024-03-01' = {
  name: 'rebuild-projections'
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
      replicaTimeout: 3600
      replicaRetryLimit: 0
      registries: [ { server: registryServer, identity: migrateIdentityId } ]
      secrets: appRoleSecrets
    }
    template: {
      containers: [
        {
          name: 'rebuild-projections'
          image: serverImage
          args: [ 'rebuild-projections' ]
          resources: { cpu: json('1.0'), memory: '2Gi' }
          env: concat(appRoleEnv, [
            { name: 'PersonalData__ErasureLogDirectory', value: '/data/erasure-log' }
          ])
          volumeMounts: [ { volumeName: 'erasure-log', mountPath: '/data/erasure-log' } ]
        }
      ]
      volumes: [
        {
          name: 'erasure-log'
          storageType: 'AzureFile'
          storageName: 'erasure-log'
          // As app.bicep mounts it into the server.
          mountOptions: 'uid=${appUserId},gid=${appUserId},dir_mode=0700,file_mode=0600,nobrl,mfsymlinks,cache=strict'
        }
      ]
    }
  }
  dependsOn: [ shares ]
}

output apiUrl string = apiOrigin
output webUrl string = webOrigin
