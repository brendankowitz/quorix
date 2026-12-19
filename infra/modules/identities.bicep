// Quorix identities, deployed as a module of bootstrap.bicep into a resource group the CI deployment has
// no rights over. Contributor on the app resource group would otherwise let a compromised workflow add its own
// federated credentials to these identities and keep access from outside GitHub.

@description('Azure region for the identities.')
param location string

@description('GitHub repository, as owner/name, allowed to deploy through OIDC.')
param githubRepository string

@description('GitHub environment whose jobs may sign in as the deployment identity.')
param githubEnvironment string

// Lets the deployment attach an identity to a container app; grants no other rights over it.
var managedIdentityOperator = 'f1a07417-d97a-45cb-824c-7a7467783830'

// API and workers: pull images, read and write storage.
resource appsIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: 'id-quorix-apps'
  location: location
}

// Public web site: pulls its image and nothing else, so a bug in it cannot reach storage.
resource webIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: 'id-quorix-web'
  location: location
}

// GitHub Actions signs in as this identity (OIDC, no stored secret) to push images and deploy main.bicep.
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

resource assignApps 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(appsIdentity.id, deployIdentity.id, managedIdentityOperator)
  scope: appsIdentity
  properties: {
    principalId: deployIdentity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', managedIdentityOperator)
  }
}

resource assignWeb 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(webIdentity.id, deployIdentity.id, managedIdentityOperator)
  scope: webIdentity
  properties: {
    principalId: deployIdentity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', managedIdentityOperator)
  }
}

output appsPrincipalId string = appsIdentity.properties.principalId
output webPrincipalId string = webIdentity.properties.principalId
output deployPrincipalId string = deployIdentity.properties.principalId
output deployClientId string = deployIdentity.properties.clientId
