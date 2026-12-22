// One container app of the live environment. Public apps get an HTTPS ingress on a custom domain and are
// used twice by apps.bicep on the first deployment: first with the domain added but not bound (a managed
// certificate needs that), then bound. Internal apps (gotenberg) have no custom domain.
param name string
param location string
param tags object
param environmentId string
param identityId string
param registryServer string
param image string
param targetPort int
param cpu string
param memory string
param env array = []
param secrets array = []
param probePath string

@description('Arguments in place of the image\'s own; empty keeps the image\'s.')
param args array = []

@description('True: reachable from the internet. False: only from other apps in the environment.')
param external bool = true

@description('Plain HTTP as well as HTTPS; only for calls that stay inside the environment.')
param allowInsecure bool = false

@description('The custom domain of a public app; empty for none.')
param customDomain string = ''

@description('Resource id of the managed certificate for the custom domain; empty adds the domain without binding it.')
param certificateId string = ''

@description('CIDR ranges allowed to reach the ingress; empty allows everyone.')
param allowedIpRanges array = []

@description('Volumes of the app: { name, storageName, mountPath }. Each is an Azure Files share registered in the environment.')
param volumes array = []

@description('Numeric user and group id the container runs as; the mounted files belong to it.')
param runAsId int = 0

param minReplicas int = 0
param maxReplicas int = 1

@description('Scale rules besides the HTTP one (public apps scale on requests anyway).')
param extraScaleRules array = []

var domains = empty(customDomain) ? [] : [
  empty(certificateId)
    ? { name: customDomain, bindingType: 'Disabled' }
    : { name: customDomain, bindingType: 'SniEnabled', certificateId: certificateId }
]

var ipRules = [for (range, i) in allowedIpRanges: {
  name: 'allow-${i}'
  ipAddressRange: range
  action: 'Allow'
}]

// nobrl: byte-range locks stay local (one replica writes); the files are private to the container's user.
var mountOptions = 'uid=${runAsId},gid=${runAsId},dir_mode=0700,file_mode=0600,nobrl,mfsymlinks,cache=strict'

var volumeMounts = [for volume in volumes: { volumeName: volume.name, mountPath: volume.mountPath }]

var appVolumes = [for volume in volumes: {
  name: volume.name
  storageType: 'AzureFile'
  storageName: volume.storageName
  mountOptions: mountOptions
}]

resource app 'Microsoft.App/containerApps@2024-03-01' = {
  name: name
  location: location
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${identityId}': {} }
  }
  properties: {
    environmentId: environmentId
    workloadProfileName: 'Consumption'
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: {
        external: external
        targetPort: targetPort
        transport: 'auto'
        allowInsecure: allowInsecure
        customDomains: domains
        ipSecurityRestrictions: ipRules
      }
      registries: [ { server: registryServer, identity: identityId } ]
      secrets: secrets
    }
    template: {
      containers: [
        {
          name: name
          image: image
          args: empty(args) ? null : args
          resources: { cpu: json(cpu), memory: memory }
          env: env
          volumeMounts: volumeMounts
          probes: [
            // 120 seconds to answer. The first start of a server that adds a projection or a list index builds it
            // before it answers (#826), so that counts too. When it needs longer: infra/README.md, live, "New
            // projections", "When the first build takes longer than two minutes".
            { type: 'Startup', httpGet: { path: probePath, port: targetPort }, periodSeconds: 3, failureThreshold: 40 }
            { type: 'Liveness', httpGet: { path: probePath, port: targetPort }, periodSeconds: 30 }
          ]
        }
      ]
      volumes: appVolumes
      // Never more than one replica by default: the server's workers and the erasure log expect one writer.
      scale: {
        minReplicas: minReplicas
        maxReplicas: maxReplicas
        rules: concat([ { name: 'http', http: { metadata: { concurrentRequests: '50' } } } ], extraScaleRules)
      }
    }
  }
}

output fqdn string = app.properties.configuration.ingress.fqdn
