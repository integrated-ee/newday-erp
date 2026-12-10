// One container app with a public HTTPS ingress on a custom domain. Used twice by apps.bicep on the first
// deployment: first with the domain added but not bound (a managed certificate needs that), then bound.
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
param env array
param secrets array = []
param probePath string
param customDomain string

@description('Resource id of the managed certificate for the custom domain; empty adds the domain without binding it.')
param certificateId string = ''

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
        external: true
        targetPort: targetPort
        transport: 'auto'
        allowInsecure: false
        customDomains: [
          empty(certificateId)
            ? { name: customDomain, bindingType: 'Disabled' }
            : { name: customDomain, bindingType: 'SniEnabled', certificateId: certificateId }
        ]
      }
      registries: [ { server: registryServer, identity: identityId } ]
      secrets: secrets
    }
    template: {
      containers: [
        {
          name: name
          image: image
          resources: { cpu: json(cpu), memory: memory }
          env: env
          probes: [
            { type: 'Startup', httpGet: { path: probePath, port: targetPort }, periodSeconds: 3, failureThreshold: 40 }
            { type: 'Liveness', httpGet: { path: probePath, port: targetPort }, periodSeconds: 30 }
          ]
        }
      ]
      // Scale to zero when idle: the dev environment costs almost nothing between uses.
      scale: {
        minReplicas: 0
        maxReplicas: 1
        rules: [ { name: 'http', http: { metadata: { concurrentRequests: '50' } } } ]
      }
    }
  }
}

output fqdn string = app.properties.configuration.ingress.fqdn
