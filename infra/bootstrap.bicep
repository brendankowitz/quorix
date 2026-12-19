// One-time setup, run by a person with Owner rights on the `quorix` and `shared` resource groups.
// Creates the identities and the access that the CI deployment (main.bicep) relies on. CI itself never
// runs this file, so it never needs rights to grant access outside the `quorix` resource group.
//
//   az deployment group create -g quorix -f infra/bootstrap.bicep
//
// Re-running it is safe: every resource and role assignment has a deterministic name.

targetScope = 'resourceGroup'

@description('Azure region for the identities. Defaults to the resource group region.')
param location string = resourceGroup().location

@description('GitHub repository, as owner/name, allowed to deploy through OIDC.')
param githubRepository string = 'brendankowitz/quorix'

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

// Runtime identity of the API and worker container apps: pulls images and reads and writes storage.
resource appsIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: 'id-quorix-apps'
  location: location
}

// Identity GitHub Actions signs in as (OIDC, no stored secret) to push images and deploy main.bicep.
resource deployIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: 'id-quorix-deploy'
  location: location
}

resource githubFederation 'Microsoft.ManagedIdentity/userAssignedIdentities/federatedIdentityCredentials@2023-01-31' = {
  parent: deployIdentity
  name: 'github-${githubEnvironment}'
  properties: {
    issuer: 'https://token.actions.githubusercontent.com'
    subject: 'repo:${githubRepository}:environment:${githubEnvironment}'
    audiences: [
      'api://AzureADTokenExchange'
    ]
  }
}

// The deployment creates and updates every resource in this group.
resource deployContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(resourceGroup().id, deployIdentity.id, roles.contributor)
  properties: {
    principalId: deployIdentity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.contributor)
  }
}

// main.bicep grants the apps identity data access to the storage account it creates. The deployment may grant
// (or remove) only those three storage data roles, so a compromised workflow cannot hand out Owner.
var assignableRoles = '${roles.storageBlobDataContributor}, ${roles.storageQueueDataContributor}, ${roles.storageTableDataContributor}'

resource deployRbacAdministrator 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(resourceGroup().id, deployIdentity.id, roles.rbacAdministrator)
  properties: {
    principalId: deployIdentity.properties.principalId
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
    pullPrincipalId: appsIdentity.properties.principalId
    pushPrincipalId: deployIdentity.properties.principalId
  }
}

output appsIdentityName string = appsIdentity.name
output deployClientId string = deployIdentity.properties.clientId
output tenantId string = tenant().tenantId
output subscriptionId string = subscription().subscriptionId
