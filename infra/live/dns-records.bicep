// The live environment's records in the shared zone (rg-newdayerp-shared): a CNAME per host to its
// container app and the asuid TXT record that proves the domain to Container Apps.
param zone string
param records array
param verificationId string

resource dnsZone 'Microsoft.Network/dnsZones@2018-05-01' existing = {
  name: zone
}

resource cnames 'Microsoft.Network/dnsZones/CNAME@2018-05-01' = [for record in records: {
  parent: dnsZone
  name: record.name
  properties: {
    TTL: 3600
    CNAMERecord: { cname: record.target }
  }
}]

resource verification 'Microsoft.Network/dnsZones/TXT@2018-05-01' = [for record in records: {
  parent: dnsZone
  name: 'asuid.${record.name}'
  properties: {
    TTL: 3600
    TXTRecords: [ { value: [ verificationId ] } ]
  }
}]
