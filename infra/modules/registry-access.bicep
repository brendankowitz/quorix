// Registry access and image retention, deployed into the registry's own resource group as a module of bootstrap.bicep.

@description('Name of the existing container registry.')
param registryName string

@description('Region of the registry; its tasks must be created there.')
param registryLocation string

@description('Principals that pull images (the container app identities).')
param pullPrincipalIds array

@description('Principal that pushes images (the GitHub deployment identity).')
param pushPrincipalId string

var acrPull = '7f951dda-4ed3-4680-a7ca-43fe172d538d'
var acrPush = '8311e382-0749-4cb8-b61a-304f252e45ec'

resource registry 'Microsoft.ContainerRegistry/registries@2023-07-01' existing = {
  name: registryName
}

resource pull 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for principalId in pullPrincipalIds: {
  name: guid(registry.id, principalId, acrPull)
  scope: registry
  properties: {
    principalId: principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', acrPull)
  }
}]

resource push 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(registry.id, pushPrincipalId, acrPush)
  scope: registry
  properties: {
    principalId: pushPrincipalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', acrPush)
  }
}

// Same retention as the ignixa registry's purgeOldImages task (daily at 02:00 UTC: delete tags older than
// 45 days, keeping the 10 newest per repository, and untagged manifests), limited to the quorix/ repositories
// because this registry is shared with other projects.
var purgeTask = '''
version: v1.1.0
steps:
  - cmd: acr purge --filter 'quorix/.*:.*' --ago 45d --keep 10 --untagged
    disableWorkingDirectoryOverride: true
'''

resource purgeQuorixImages 'Microsoft.ContainerRegistry/registries/tasks@2019-06-01-preview' = {
  parent: registry
  name: 'purgeQuorixImages'
  location: registryLocation
  properties: {
    status: 'Enabled'
    platform: {
      os: 'Linux'
      architecture: 'amd64'
    }
    agentConfiguration: {
      cpu: 2
    }
    timeout: 3600
    step: {
      type: 'EncodedTask'
      encodedTaskContent: base64(purgeTask)
    }
    trigger: {
      timerTriggers: [
        {
          name: 'daily'
          schedule: '0 2 * * *'
          status: 'Enabled'
        }
      ]
    }
  }
}
