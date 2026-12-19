// One-time setup, run by a person with Owner rights on the `quorix` and `shared` resource groups.
// Creates the identities (in `shared`) and the access that the CI deployment (main.bicep) relies on. CI itself
// never runs this file, so it never needs rights to grant access outside the `quorix` resource group.
//
//   az deployment group create -g quorix -f infra/bootstrap.bicep
//
// Also create the GitHub environment named by githubEnvironment, allow it to deploy from `main` only, and set
// its secrets AZURE_CLIENT_ID (the deployClientId output), AZURE_TENANT_ID and AZURE_SUBSCRIPTION_ID. The
// federated credential trusts that environment, so the branch rule is what keeps other branches out.
//
// Re-running it is safe: every resource and role assignment has a deterministic name.

targetScope = 'resourceGroup'

@description('Azure region for the identities. Defaults to the resource group region.')
param location string = resourceGroup().location

@description('Resource group for the identities. The deployment identity must have no rights there.')
param identityResourceGroup string = 'shared'

// GitHub issues this repository's OIDC tokens with immutable IDs in the subject
// (repo:<owner>@<owner id>/<repo>@<repo id>:...), so a renamed or re-created repository cannot inherit access.
// Find the IDs with: gh api repos/<owner>/<repo> --jq '"\(.owner.id) \(.id)"'
@description('GitHub repository as it appears in the OIDC subject: owner@ownerId/name@repoId.')
param githubRepository string = 'brendankowitz@197221/quorix@1502584783'

@description('GitHub environment whose jobs may sign in as the deployment identity.')
param githubEnvironment string = 'production'

@description('Container registry that holds the images.')
param registryName string = 'brendankowitz'

@description('Resource group of the container registry.')
param registryResourceGroup string = 'shared'

@description('Region of the container registry.')
param registryLocation string = 'centralus'

var roles = {
  contributor: 'b24988ac-6180-42a0-ab88-20f7382dd24c'
  rbacAdministrator: 'f58310d9-a9f6-439a-9e8d-f62e7b41a168'
  storageBlobDataContributor: 'ba92f5b4-2d11-453d-a403-e96b0029c9fe'
  storageQueueDataContributor: '974c5e8b-45b9-4653-ba55-5f855dd0fb88'
  storageTableDataContributor: '0a9a7e1f-b9d0-4cc4-a60d-0319b160aaa3'
}

module identities 'modules/identities.bicep' = {
  name: 'quorix-identities'
  scope: resourceGroup(identityResourceGroup)
  params: {
    location: location
    githubRepository: githubRepository
    githubEnvironment: githubEnvironment
  }
}

// The deployment creates and updates every resource in this group.
resource deployContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(resourceGroup().id, identityResourceGroup, 'id-quorix-deploy', roles.contributor)
  properties: {
    principalId: identities.outputs.deployPrincipalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.contributor)
  }
}

// main.bicep grants the apps identity data access to the storage account it creates. The deployment may grant
// (or remove) only those three storage data roles, so a compromised workflow cannot hand out Owner.
var assignableRoles = '${roles.storageBlobDataContributor}, ${roles.storageQueueDataContributor}, ${roles.storageTableDataContributor}'

resource deployRbacAdministrator 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(resourceGroup().id, identityResourceGroup, 'id-quorix-deploy', roles.rbacAdministrator)
  properties: {
    principalId: identities.outputs.deployPrincipalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.rbacAdministrator)
    conditionVersion: '2.0'
    condition: '((!(ActionMatches{\'Microsoft.Authorization/roleAssignments/write\'})) OR (@Request[Microsoft.Authorization/roleAssignments:RoleDefinitionId] ForAnyOfAnyValues:GuidEquals {${assignableRoles}})) AND ((!(ActionMatches{\'Microsoft.Authorization/roleAssignments/delete\'})) OR (@Resource[Microsoft.Authorization/roleAssignments:RoleDefinitionId] ForAnyOfAnyValues:GuidEquals {${assignableRoles}}))'
  }
}

module registryAccess 'modules/registry-access.bicep' = {
  name: 'quorix-registry-access'
  scope: resourceGroup(registryResourceGroup)
  params: {
    registryName: registryName
    registryLocation: registryLocation
    pullPrincipalIds: [
      identities.outputs.appsPrincipalId
      identities.outputs.webPrincipalId
    ]
    pushPrincipalId: identities.outputs.deployPrincipalId
  }
}

output deployClientId string = identities.outputs.deployClientId
output tenantId string = tenant().tenantId
output subscriptionId string = subscription().subscriptionId
