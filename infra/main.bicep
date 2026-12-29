// Infraestructura de la web de ArchSimulator. No crea el recurso de Foundry: usa uno existente.
extension microsoftGraphV1

targetScope = 'resourceGroup'

@description('Prefijo de los nombres, en minúsculas.')
@minLength(3)
@maxLength(12)
param name string = 'archsim'

param location string = resourceGroup().location

@description('Imagen de la web en el registro creado aquí. Vacía en el primer despliegue: crea todo menos la aplicación.')
param image string = ''

@description('Endpoint del recurso de Foundry, por ejemplo https://recurso.services.ai.azure.com')
param foundryEndpoint string

@description('Nombre del despliegue del modelo.')
param foundryDeployment string

@description('User: cada persona llama a Foundry con sus permisos. ManagedIdentity: llama la identidad de la aplicación.')
@allowed(['User', 'ManagedIdentity'])
param foundryAuth string = 'User'

@description('Object ID del grupo de Entra que puede usar la aplicación.')
param allowedGroupId string

param tags object = { app: 'archsimulator' }

var suffix = take(uniqueString(resourceGroup().id, name), 8)
var host = '${name}-web.${environment.properties.defaultDomain}'
var roles = {
  acrPull: '7f951dda-4ed3-4680-a7ca-43fe172d538d'
  blobContributor: 'ba92f5b4-2d11-453d-a403-e96b0029c9fe'
}

resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' = {
  name: '${name}-id'
  location: location
  tags: tags
}

resource logs 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: '${name}-logs'
  location: location
  tags: tags
  properties: { sku: { name: 'PerGB2018' }, retentionInDays: 90 }
}

resource vnet 'Microsoft.Network/virtualNetworks@2024-05-01' = {
  name: '${name}-vnet'
  location: location
  tags: tags
  properties: {
    addressSpace: { addressPrefixes: ['10.90.0.0/22'] }
    subnets: [
      {
        name: 'apps'
        properties: {
          addressPrefix: '10.90.0.0/23'
          delegations: [{ name: 'apps', properties: { serviceName: 'Microsoft.App/environments' } }]
        }
      }
      { name: 'endpoints', properties: { addressPrefix: '10.90.2.0/27' } }
    ]
  }
}

resource storage 'Microsoft.Storage/storageAccounts@2024-01-01' = {
  name: take('${replace(name, '-', '')}${suffix}', 24)
  location: location
  tags: tags
  kind: 'StorageV2'
  sku: { name: 'Standard_ZRS' }
  properties: {
    allowBlobPublicAccess: false
    allowSharedKeyAccess: false
    minimumTlsVersion: 'TLS1_2'
    supportsHttpsTrafficOnly: true
    publicNetworkAccess: 'Disabled'
  }

  resource blob 'blobServices' = {
    name: 'default'
    properties: {
      deleteRetentionPolicy: { enabled: true, days: 14 }
      containerDeleteRetentionPolicy: { enabled: true, days: 14 }
      isVersioningEnabled: true
    }
    resource projects 'containers' = { name: 'projects' }
    resource keys 'containers' = { name: 'keys' }
  }
}

resource blobAccess 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(storage.id, identity.id, roles.blobContributor)
  scope: storage
  properties: {
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.blobContributor)
  }
}

resource blobEndpoint 'Microsoft.Network/privateEndpoints@2024-05-01' = {
  name: '${name}-blob-pe'
  location: location
  tags: tags
  properties: {
    subnet: { id: vnet.properties.subnets[1].id }
    privateLinkServiceConnections: [{ name: 'blob', properties: { privateLinkServiceId: storage.id, groupIds: ['blob'] } }]
  }
  resource dns 'privateDnsZoneGroups' = {
    name: 'default'
    properties: { privateDnsZoneConfigs: [{ name: 'blob', properties: { privateDnsZoneId: blobZone.id } }] }
  }
}

resource blobZone 'Microsoft.Network/privateDnsZones@2024-06-01' = {
  name: 'privatelink.blob.${az.environment().suffixes.storage}'
  location: 'global'
  tags: tags
  resource link 'virtualNetworkLinks' = {
    name: 'apps'
    location: 'global'
    properties: { registrationEnabled: false, virtualNetwork: { id: vnet.id } }
  }
}

resource registry 'Microsoft.ContainerRegistry/registries@2023-07-01' = {
  name: '${replace(name, '-', '')}${suffix}'
  location: location
  tags: tags
  sku: { name: 'Basic' }
  properties: { adminUserEnabled: false }
}

resource pull 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(registry.id, identity.id, roles.acrPull)
  scope: registry
  properties: {
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.acrPull)
  }
}

resource environment 'Microsoft.App/managedEnvironments@2025-01-01' = {
  name: '${name}-env'
  location: location
  tags: tags
  properties: {
    appLogsConfiguration: { destination: 'azure-monitor' }
    vnetConfiguration: { infrastructureSubnetId: vnet.properties.subnets[0].id }
    workloadProfiles: [{ name: 'Consumption', workloadProfileType: 'Consumption' }]
  }
}

resource diagnostics 'Microsoft.Insights/diagnosticSettings@2021-05-01-preview' = {
  name: 'logs'
  scope: environment
  properties: { workspaceId: logs.id, logs: [{ categoryGroup: 'allLogs', enabled: true }] }
}

// API de Foundry (https://ai.azure.com) en Entra.
resource foundryApi 'Microsoft.Graph/servicePrincipals@v1.0' existing = {
  appId: '18a66f5f-dbdf-4c17-9dd7-1634712a9cbe'
}

// Registro en Entra, sin secretos: la managed identity actúa como credencial federada.
resource app 'Microsoft.Graph/applications@v1.0' = {
  uniqueName: '${name}-${suffix}'
  displayName: 'ArchSimulator (${name})'
  signInAudience: 'AzureADMyOrg'
  web: {
    redirectUris: ['https://${host}/signin-oidc']
    logoutUrl: 'https://${host}/signout-oidc'
    implicitGrantSettings: { enableIdTokenIssuance: true, enableAccessTokenIssuance: false }
  }
  requiredResourceAccess: foundryAuth == 'User' ? [
    {
      resourceAppId: foundryApi.appId
      resourceAccess: [{ id: filter(foundryApi.oauth2PermissionScopes, s => s.value == 'user_impersonation')[0].id, type: 'Scope' }]
    }
  ] : []
  resource federated 'federatedIdentityCredentials' = {
    name: '${name}-${suffix}/managed-identity'
    audiences: ['api://AzureADTokenExchange']
    issuer: '${az.environment().authentication.loginEndpoint}${tenant().tenantId}/v2.0'
    subject: identity.properties.principalId
  }
}

resource principal 'Microsoft.Graph/servicePrincipals@v1.0' = {
  appId: app.appId
  // Solo entran las personas asignadas.
  appRoleAssignmentRequired: true
}

resource access 'Microsoft.Graph/appRoleAssignedTo@v1.0' = {
  appRoleId: '00000000-0000-0000-0000-000000000000'
  principalId: allowedGroupId
  resourceId: principal.id
}

resource consent 'Microsoft.Graph/oauth2PermissionGrants@v1.0' = if (foundryAuth == 'User') {
  clientId: principal.id
  consentType: 'AllPrincipals'
  resourceId: foundryApi.id
  scope: 'user_impersonation'
}

resource web 'Microsoft.App/containerApps@2025-01-01' = if (!empty(image)) {
  name: '${name}-web'
  location: location
  tags: tags
  identity: { type: 'UserAssigned', userAssignedIdentities: { '${identity.id}': {} } }
  dependsOn: [pull, blobAccess, blobEndpoint::dns, blobZone::link]
  properties: {
    environmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: { external: true, targetPort: 8080, transport: 'auto', allowInsecure: false }
      registries: [{ server: registry.properties.loginServer, identity: identity.id }]
    }
    template: {
      containers: [
        {
          name: 'web'
          image: image
          resources: { cpu: json('0.5'), memory: '1Gi' }
          env: [
            { name: 'Mode', value: 'Azure' }
            { name: 'AllowedHosts', value: host }
            { name: 'ManagedIdentityClientId', value: identity.properties.clientId }
            { name: 'Storage__BlobEndpoint', value: storage.properties.primaryEndpoints.blob }
            { name: 'Foundry__Endpoint', value: foundryEndpoint }
            { name: 'Foundry__Deployment', value: foundryDeployment }
            { name: 'Foundry__Auth', value: foundryAuth }
            { name: 'AzureAd__Instance', value: az.environment().authentication.loginEndpoint }
            { name: 'AzureAd__TenantId', value: tenant().tenantId }
            { name: 'AzureAd__ClientId', value: app.appId }
            { name: 'AzureAd__ClientCredentials__0__SourceType', value: 'SignedAssertionFromManagedIdentity' }
            { name: 'AzureAd__ClientCredentials__0__ManagedIdentityClientId', value: identity.properties.clientId }
          ]
          probes: [
            { type: 'Liveness', httpGet: { path: '/healthz', port: 8080, httpHeaders: [{ name: 'Host', value: host }] } }
            { type: 'Readiness', httpGet: { path: '/healthz', port: 8080, httpHeaders: [{ name: 'Host', value: host }] } }
          ]
        }
      ]
      // Una sola réplica: la caché de tokens de usuario está en memoria.
      scale: { minReplicas: 1, maxReplicas: 1 }
    }
  }
}

output url string = 'https://${host}'
output registryName string = registry.name
output identityPrincipalId string = identity.properties.principalId
