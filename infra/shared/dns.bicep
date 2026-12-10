// Public DNS zone. Layout (design doc, Platform tab): app, api, mcp, auth (token issuer, never
// changes), in (inbound mail), *.dev, docs. Service records are added by the environments that
// own them; this file holds the zone and the records that protect the domain.
param domain string
param tags object

resource zone 'Microsoft.Network/dnsZones@2018-05-01' = {
  name: domain
  location: 'global'
  tags: tags
}

// The domain sends no mail yet: SPF allows no sender, DMARC rejects spoofed mail, null MX says
// the apex receives none. Update SPF and DMARC when the mail provider is added.
resource apexTxt 'Microsoft.Network/dnsZones/TXT@2018-05-01' = {
  parent: zone
  name: '@'
  properties: {
    TTL: 3600
    TXTRecords: [ { value: [ 'v=spf1 -all' ] } ]
  }
}

resource dmarc 'Microsoft.Network/dnsZones/TXT@2018-05-01' = {
  parent: zone
  name: '_dmarc'
  properties: {
    TTL: 3600
    TXTRecords: [ { value: [ 'v=DMARC1; p=reject; adkim=s; aspf=s' ] } ]
  }
}

resource nullMx 'Microsoft.Network/dnsZones/MX@2018-05-01' = {
  parent: zone
  name: '@'
  properties: {
    TTL: 3600
    MXRecords: [ { preference: 0, exchange: '.' } ]
  }
}

// Only the authorities behind Azure-managed certificates may issue; no wildcard certificates.
resource caa 'Microsoft.Network/dnsZones/CAA@2018-05-01' = {
  parent: zone
  name: '@'
  properties: {
    TTL: 3600
    caaRecords: [
      { flags: 0, tag: 'issue', value: 'digicert.com' }
      { flags: 0, tag: 'issue', value: 'letsencrypt.org' }
      { flags: 0, tag: 'issuewild', value: ';' }
    ]
  }
}

output nameServers array = zone.properties.nameServers
