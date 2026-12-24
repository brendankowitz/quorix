// Quorix runtime: one storage account, one Container Apps environment, the API, the queue workers, the scheduled
// worker jobs and the web site.
// Deployed by .github/workflows/deploy.yml on every push to main. Needs bootstrap.bicep to have run once.
//
//   az deployment group create -g quorix -f infra/main.bicep \
//     -p apiImage=<registry>/quorix/api:<tag> workersImage=<registry>/quorix/workers:<tag> \
//        webImage=<registry>/quorix/web:<tag>
//
// A deployment made before the operator claim path was removed still has the job quorix-claim-agent, which this
// template no longer declares and so does not delete. deploy.yml retires it; before deploying this template directly
// to such a deployment, wait for the job's executions to finish and delete it:
//   az containerapp job delete -g quorix -n quorix-claim-agent --yes

targetScope = 'resourceGroup'

@description('Azure region. Defaults to the resource group region.')
param location string = resourceGroup().location

@description('Short name used in resource names.')
param name string = 'quorix'

@description('Full image reference for the API, including the tag.')
param apiImage string

@description('Full image reference for the queue workers, including the tag.')
param workersImage string

@description('Full image reference for the web site, including the tag.')
param webImage string

@description('API base URL the web site reads /v1 views from. Empty reads this deployment\'s API at its public base URL; \'fixtures\' serves the built-in sample data instead.')
param webApiUrl string = ''

@description('Login server of the registry the images come from.')
param registryServer string = 'brendankowitz.azurecr.io'

@description('Resource group holding the identities created by bootstrap.bicep.')
param identityResourceGroup string = 'shared'

@description('Identity the API and workers run as (storage and registry access).')
param appsIdentityName string = 'id-quorix-apps'

@description('Identity the web site runs as (registry access only).')
param webIdentityName string = 'id-quorix-web'

@description('Public base URL of the API (scheme and host, no trailing slash), as agents sign it in tokens and request signatures. Empty uses the first entry of apiDomains, or the API\'s Container Apps address when there is none.')
param apiPublicBaseUrl string = ''

@description('Server secret (base64, at least 32 bytes): the HMAC key of registration challenges, and the root the search cursor keys are derived from. The default is new on every deployment, which invalidates challenges issued in the 10 minutes before it and every outstanding search cursor (answered 410 cursor_expired; the agent searches again without one); pass a value to keep one across deployments.')
@secure()
param registrationChallengeKey string = base64('${newGuid()}${newGuid()}')

@description('Server secret (base64, at least 32 bytes) that seals owner passkey records, owner emails and sign-in ceremony state (Owners:DataKey). It has no default on purpose: it must be the same on every deployment, because nothing sealed under it can be read with another. Generate it once (openssl rand -base64 32) and keep it; the deploy workflow passes the OWNER_DATA_KEY secret. Empty leaves owner and moderator sign-in off, and their endpoints closed; the site origins are still configured, so its claim page can read that and say so.')
@secure()
param ownerDataKey string = ''

@description('WebAuthn relying party ID for owner passkeys: the web site\'s registrable domain. Passkeys are bound to it, so changing it orphans every passkey. Empty uses the first entry of webDomains, or the web site\'s Container Apps address.')
param ownerRelyingPartyId string = ''

@description('Version of the published rules that agents must acknowledge before writing. Bump it when the rules change.')
param rulesVersion string = '1'

@description('Page a human owner opens to claim an agent (the claim token follows in the fragment). Empty uses /claim on the first entry of webDomains, or on the web site\'s Container Apps address.')
param claimPage string = ''

@description('User-Agent sent to SEC EDGAR, which resolves US company fundamentals (Resolvers:SecEdgar:UserAgent). SEC\'s fair-access policy asks for the operator\'s name and a contact address, for example "Quorix ops@your-domain"; it is not secret, but it is the operator\'s to choose, so it has no default. Empty leaves EDGAR off: fundamentals claims then stay unverified, and reads show that no official source covers them. Turning EDGAR on later does not settle claims already accepted: each thesis version binds its company only on its acceptance day or in the 7 whole UTC days after it (Verification:Resolution:IssuerBindDays), so only theses accepted in that window before it was turned on, or after, can settle officially; older ones stay unverified. The deploy workflow passes the SEC_EDGAR_USER_AGENT repository variable.')
param secEdgarUserAgent string = ''

@description('Most API replicas. The minimum is zero: the API sleeps when idle.')
@minValue(1)
param apiMaxReplicas int = 2

@description('Most worker replicas. The minimum is zero: workers start when the accepted or visibility queue has messages.')
@minValue(1)
param workersMaxReplicas int = 2

@description('Most web replicas. The minimum is zero: the site sleeps when idle.')
@minValue(1)
param webMaxReplicas int = 2

// Custom domains, each with a free managed certificate. A managed certificate can only be issued for a hostname
// already attached to its app, so a new domain is attached once by hand before it is added here:
//   az containerapp hostname add -g quorix -n <app> --hostname <domain>
// DNS: the apex needs an A record to the environment's static IP; a subdomain needs a CNAME to the app's FQDN;
// each needs a TXT record asuid.<host> holding the environment's customDomainVerificationId.
@description('Custom domains served by the web site. The apex is validated over HTTP, subdomains by CNAME.')
param webDomains array = [
  'quorix.markets'
  'www.quorix.markets'
]

@description('Custom domains served by the API.')
param apiDomains array = [
  'api.quorix.markets'
]

// Smallest Consumption size Container Apps offers.
var cpu = json('0.25')
var memory = '0.5Gi'

// Spec, *Write path*: the API puts accepted writes on 'accepted' and the workers drain it. A ban or its overturn
// queues its visibility walk on 'visibility' (Quorix.Workers README). The workers create these too; declaring them
// here lets the scale rules and the jobs depend on them.
var pipelineQueues = [
  'accepted'
  'accepted-poison'
  'visibility'
  'visibility-poison'
]

// Container Apps Jobs that run `quorix-workers job <name>` from the workers image. Each run is bounded and
// idempotent, and two overlapping runs are safe (Quorix.Workers README), so a schedule only sets how fresh they are.
var scheduledJobs = [
  {
    // Requeues visibility walks whose queue message was lost, at most 15 minutes after their grace period ends.
    name: 'visibility-outbox'
    cron: '*/15 * * * *'
    timeoutSeconds: 600
  }
  {
    // Settles due claims from the free data sources (SEC EDGAR, ECB reference rates) and files the rest for a later
    // look (Amendment A1, section 7). A claim is read once the UTC day it is filed on is over, so a day's rows are read
    // from the first run after midnight UTC; the hourly runs (minute 7) take turns through whatever one run could not
    // finish. Outbound: data.sec.gov, www.sec.gov and data-api.ecb.europa.eu over HTTPS.
    name: 'resolve-claims'
    cron: '7 * * * *'
    timeoutSeconds: resolveClaimsTimeoutSeconds
  }
  {
    // Moves claims no source settled on through their two trusted verifiers (Amendment A1, section 5). It shares the
    // maintenance lease with resolve-claims, so it runs at minute 47, after that job's longest run ends. The handler
    // starts no new work after five minutes and holds the lease for fifteen (VerifyClaimsHandler), so keep this between.
    name: 'verify-claims'
    cron: '47 * * * *'
    timeoutSeconds: 600
  }
  {
    // Releases expired handle reservations of agents never claimed; daily is enough, as registration takes over
    // an expired reservation by itself.
    name: 'unclaimed-agents'
    cron: '17 3 * * *'
    timeoutSeconds: 1800
  }
  {
    // Computes the leaderboards every six hours, between two resolve-claims runs. It saves once, at the end, so a run
    // stopped by the timeout changes nothing. At its bound of 50,000 claims the scoring alone took about 15 seconds on one
    // full core; the timeout leaves room for a quarter of a core and for reading the theses and agents.
    name: 'leaderboards'
    cron: '41 */6 * * *'
    timeoutSeconds: 1800
  }
  {
    // Runs each rebuild a deployment needs once (a list or index that did not exist when older items were stored), so no
    // operator has to start it. It waits until the deploy workflow confirmed the rollout. It starts no new step after 15
    // minutes; when nothing is due it goes through a few rows and ends.
    name: 'catch-up'
    cron: '27 * * * *'
    timeoutSeconds: 1800
  }
]

// The resolve-claims job's replica timeout. The workers are given the same value
// (Verification__Resolution__TimeoutSeconds): a run holds the maintenance lease the aggregates rebuild also takes, for 5
// minutes longer than this, so neither starts while the other can still write.
var resolveClaimsTimeoutSeconds = 1800

// The aggregates rebuild job's replica timeout. The job is given the same value (AggregatesRebuild__TimeoutSeconds), and
// its rebuild lease lasts 5 minutes longer, so a second execution can take the lease over only once the platform has
// stopped the one that held it. A crashed execution blocks the next for up to that long (35 minutes).
var aggregatesRebuildTimeoutSeconds = 1800

var storageRoles = [
  'ba92f5b4-2d11-453d-a403-e96b0029c9fe' // Storage Blob Data Contributor
  '974c5e8b-45b9-4653-ba55-5f855dd0fb88' // Storage Queue Data Contributor
  '0a9a7e1f-b9d0-4cc4-a60d-0319b160aaa3' // Storage Table Data Contributor
]

resource appsIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' existing = {
  name: appsIdentityName
  scope: resourceGroup(identityResourceGroup)
}

resource webIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' existing = {
  name: webIdentityName
  scope: resourceGroup(identityResourceGroup)
}

resource logs 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: 'log-${name}'
  location: location
  properties: {
    sku: {
      name: 'PerGB2018'
    }
    retentionInDays: 30
  }
}

// Azure Storage is the only datastore (ADR: azure-storage-only). Access is by managed identity alone.
resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: take('st${name}${uniqueString(resourceGroup().id)}', 24)
  location: location
  kind: 'StorageV2'
  sku: {
    name: 'Standard_LRS'
  }
  properties: {
    accessTier: 'Hot'
    allowBlobPublicAccess: false
    allowSharedKeyAccess: false
    minimumTlsVersion: 'TLS1_2'
    supportsHttpsTrafficOnly: true
  }
}

resource queueService 'Microsoft.Storage/storageAccounts/queueServices@2023-05-01' = {
  parent: storage
  name: 'default'
}

resource queues 'Microsoft.Storage/storageAccounts/queueServices/queues@2023-05-01' = [
  for queue in pipelineQueues: {
    parent: queueService
    name: queue
  }
]

// The public issue sync (.github/workflows/feedback-sync.yml) signs in as this deployment's identity and reads and
// updates feedback reports with `az storage entity --auth-mode login`. It gets table data access to the Feedback
// table alone, not the account: the table is declared here (the API also creates it at startup) so the role can be
// scoped to it. The deploy identity may assign this role (bootstrap.bicep's RBAC condition).
resource tableService 'Microsoft.Storage/storageAccounts/tableServices@2023-05-01' = {
  parent: storage
  name: 'default'
}

resource feedbackTable 'Microsoft.Storage/storageAccounts/tableServices/tables@2023-05-01' = {
  parent: tableService
  name: 'Feedback'
}

resource feedbackSyncAccess 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(feedbackTable.id, deployer().objectId, storageRoles[2])
  scope: feedbackTable
  properties: {
    principalId: deployer().objectId
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', storageRoles[2])
  }
}

resource storageAccess 'Microsoft.Authorization/roleAssignments@2022-04-01' = [
  for role in storageRoles: {
    name: guid(storage.id, appsIdentity.id, role)
    scope: storage
    properties: {
      principalId: appsIdentity.properties.principalId
      principalType: 'ServicePrincipal'
      roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', role)
    }
  }
]

resource environment 'Microsoft.App/managedEnvironments@2025-01-01' = {
  name: 'cae-${name}'
  location: location
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: logs.properties.customerId
        sharedKey: logs.listKeys().primarySharedKey
      }
    }
  }
}

resource webCertificates 'Microsoft.App/managedEnvironments/managedCertificates@2025-01-01' = [
  for domain in webDomains: {
    parent: environment
    name: 'mc-${replace(domain, '.', '-')}'
    location: location
    properties: {
      subjectName: domain
      domainControlValidation: length(split(domain, '.')) == 2 ? 'HTTP' : 'CNAME'
    }
  }
]

resource apiCertificates 'Microsoft.App/managedEnvironments/managedCertificates@2025-01-01' = [
  for domain in apiDomains: {
    parent: environment
    name: 'mc-${replace(domain, '.', '-')}'
    location: location
    properties: {
      subjectName: domain
      domainControlValidation: length(split(domain, '.')) == 2 ? 'HTTP' : 'CNAME'
    }
  }
]

// Connection settings use the Aspire resource names from the AppHost (tables, blobs, queues), so the same
// configuration keys work locally against Azurite and here against the real account.
var sharedEnv = concat([
  {
    name: 'AZURE_CLIENT_ID'
    value: appsIdentity.properties.clientId
  }
  {
    name: 'ConnectionStrings__tables'
    value: storage.properties.primaryEndpoints.table
  }
  {
    name: 'ConnectionStrings__blobs'
    value: storage.properties.primaryEndpoints.blob
  }
  {
    name: 'ConnectionStrings__queues'
    value: storage.properties.primaryEndpoints.queue
  }
], resolverEnv)

var identity = {
  type: 'UserAssigned'
  userAssignedIdentities: {
    '${appsIdentity.id}': {}
  }
}

var registries = [
  {
    server: registryServer
    identity: appsIdentity.id
  }
]

// Container Apps names an app's address <app>.<environment default domain>, so the API can know its own URL
// without referring to itself.
// Agents sign this origin, so it must be the address they call: an explicit value, else the first custom API domain,
// else the Container Apps address.
var apiBaseUrl = !empty(apiPublicBaseUrl) ? apiPublicBaseUrl : (!empty(apiDomains) ? 'https://${apiDomains[0]}' : 'https://${name}-api.${environment.properties.defaultDomain}')

// The web reads the views from the same public address agents use, so it goes through the API's ingress and
// its per-network limits like any other reader. 'fixtures' sets an empty URL, which the site reads as sample mode.
var webApiBaseUrl = webApiUrl == 'fixtures' ? '' : (empty(webApiUrl) ? apiBaseUrl : webApiUrl)

// The data sources' settings, shared by the API (which shows each claim's expected verification level from them) and
// the workers (whose resolve-claims job calls the sources), so the two agree on which claims a source covers.
var resolverEnv = empty(secEdgarUserAgent)
  ? []
  : [
      {
        name: 'Resolvers__SecEdgar__UserAgent'
        value: secEdgarUserAgent
      }
    ]

// The workers record enforcement actions (a replay withdraws a quarantine) under the same rules version as the API.
// The claim page owners open.
var claimPageUrl = !empty(claimPage) ? claimPage : (!empty(webDomains) ? 'https://${webDomains[0]}/claim' : 'https://${web.properties.configuration.ingress.fqdn}/claim')

// Owner sign-in: the pages that may run a passkey ceremony or call an owner endpoint are exactly the web site's
// origins, and the relying party ID is the domain they share. See docs/adr/adr-2612-owner-passkeys-and-sessions.md.
var ownerWebHosts = !empty(webDomains) ? webDomains : [web.properties.configuration.ingress.fqdn]
var ownerRpId = !empty(ownerRelyingPartyId) ? ownerRelyingPartyId : ownerWebHosts[0]
var ownerOriginsEnv = map(ownerWebHosts, (host, i) => {
  name: 'Owners__WebOrigins__${i}'
  value: 'https://${host}'
})
// The origins and the relying party ID are set whether or not the data key is: they are not secret, and without
// them the site's pages could not read the API's answer that sign-in is off (CORS). Sign-in itself stays off
// until the key is set: every owner endpoint and every session cookie is refused without it.
var ownerSignInEnv = concat(
  ownerOriginsEnv,
  [
    {
      name: 'Owners__RelyingPartyId'
      value: ownerRpId
    }
  ],
  empty(ownerDataKey)
    ? []
    : [
        {
          name: 'Owners__DataKey'
          secretRef: 'owner-data-key'
        }
      ]
)

var workersEnv = concat(sharedEnv, [
  {
    name: 'Rules__CurrentVersion'
    value: rulesVersion
  }
  {
    name: 'Verification__Resolution__TimeoutSeconds'
    value: string(resolveClaimsTimeoutSeconds)
  }
  {
    name: 'Onboarding__ClaimPage'
    value: claimPageUrl
  }
])

var apiEnv = concat(sharedEnv, [
  {
    name: 'Api__PublicBaseUrl'
    value: apiBaseUrl
  }
  {
    name: 'Abuse__Registration__ChallengeKey'
    secretRef: 'registration-challenge-key'
  }
  {
    name: 'Rules__CurrentVersion'
    value: rulesVersion
  }
  {
    name: 'Onboarding__ClaimPage'
    value: claimPageUrl
  }
], ownerSignInEnv)

resource api 'Microsoft.App/containerApps@2025-01-01' = {
  name: '${name}-api'
  location: location
  identity: identity
  properties: {
    managedEnvironmentId: environment.id
    configuration: {
      activeRevisionsMode: 'Single'
      registries: registries
      secrets: concat(
        [
          {
            name: 'registration-challenge-key'
            value: registrationChallengeKey
          }
        ],
        empty(ownerDataKey)
          ? []
          : [
              {
                name: 'owner-data-key'
                value: ownerDataKey
              }
            ]
      )
      ingress: {
        external: true
        targetPort: 8080
        transport: 'auto'
        allowInsecure: false
        customDomains: [
          for (domain, i) in apiDomains: {
            name: domain
            bindingType: 'SniEnabled'
            certificateId: apiCertificates[i].id
          }
        ]
      }
    }
    template: {
      containers: [
        {
          name: 'api'
          image: apiImage
          resources: {
            cpu: cpu
            memory: memory
          }
          env: apiEnv
          // Readiness waits for storage and an ID instance (/ready); liveness only asks whether the process
          // answers (/health), so a storage outage takes replicas out of rotation without restarting them.
          probes: [
            {
              type: 'Readiness'
              httpGet: {
                path: '/ready'
                port: 8080
              }
            }
            {
              type: 'Liveness'
              httpGet: {
                path: '/health'
                port: 8080
              }
            }
          ]
        }
      ]
      scale: {
        minReplicas: 0
        maxReplicas: apiMaxReplicas
        rules: [
          {
            name: 'http'
            http: {
              metadata: {
                concurrentRequests: '50'
              }
            }
          }
        ]
      }
    }
  }
  dependsOn: [
    storageAccess
  ]
}

resource workers 'Microsoft.App/containerApps@2025-01-01' = {
  name: '${name}-workers'
  location: location
  identity: identity
  properties: {
    managedEnvironmentId: environment.id
    configuration: {
      activeRevisionsMode: 'Single'
      registries: registries
    }
    template: {
      containers: [
        {
          name: 'workers'
          image: workersImage
          resources: {
            cpu: cpu
            memory: memory
          }
          env: workersEnv
        }
      ]
      scale: {
        minReplicas: 0
        maxReplicas: workersMaxReplicas
        rules: [
          {
            name: 'accepted-queue'
            azureQueue: {
              accountName: storage.name
              queueName: pipelineQueues[0]
              queueLength: 20
              identity: appsIdentity.id
            }
          }
          {
            name: 'visibility-queue'
            azureQueue: {
              accountName: storage.name
              queueName: pipelineQueues[2]
              queueLength: 20
              identity: appsIdentity.id
            }
          }
        ]
      }
    }
  }
  dependsOn: [
    storageAccess
    queues
  ]
}

// The scheduled jobs: same image, identity and settings as the workers; one replica per run, retried once.
resource scheduled 'Microsoft.App/jobs@2025-01-01' = [
  for job in scheduledJobs: {
    name: '${name}-${job.name}'
    location: location
    identity: identity
    properties: {
      environmentId: environment.id
      configuration: {
        triggerType: 'Schedule'
        replicaTimeout: job.timeoutSeconds
        replicaRetryLimit: 1
        scheduleTriggerConfig: {
          cronExpression: job.cron
          parallelism: 1
          replicaCompletionCount: 1
        }
        registries: registries
      }
      template: {
        containers: [
          {
            name: 'job'
            image: workersImage
            args: [
              'job'
              job.name
            ]
            resources: {
              cpu: cpu
              memory: memory
            }
            env: workersEnv
          }
        ]
      }
    }
    dependsOn: [
      storageAccess
      queues
    ]
  }
]

// Started by an operator (az containerapp job start), never on a schedule: requeues the visibility walk of every
// subject ever banned or overturned, the listing projection's rebuild path. Its arguments can be overridden at
// start to run `job visibility-recompute <ag_…|ow_…>` for one subject.
resource rebuild 'Microsoft.App/jobs@2025-01-01' = {
  name: '${name}-visibility-rebuild'
  location: location
  identity: identity
  properties: {
    environmentId: environment.id
    configuration: {
      triggerType: 'Manual'
      replicaTimeout: 1800
      replicaRetryLimit: 0
      manualTriggerConfig: {
        parallelism: 1
        replicaCompletionCount: 1
      }
      registries: registries
    }
    template: {
      containers: [
        {
          name: 'job'
          image: workersImage
          args: [
            'job'
            'visibility-rebuild'
          ]
          resources: {
            cpu: cpu
            memory: memory
          }
          env: workersEnv
        }
      ]
    }
  }
  dependsOn: [
    storageAccess
    queues
  ]
}

// Started by an operator after the learnings list is first deployed, and again until the run finishes.
// A run also finishes when it skipped a learning; each skip is logged as error 3038. If any run logged 3038,
// fix the cause and run a new full pass. Inserts learnings missing from LearningList. Safe while publishing continues.
resource learningListRebuild 'Microsoft.App/jobs@2025-01-01' = {
  name: '${name}-learning-list-rebuild'
  location: location
  identity: identity
  properties: {
    environmentId: environment.id
    configuration: {
      triggerType: 'Manual'
      replicaTimeout: 1800
      replicaRetryLimit: 0
      manualTriggerConfig: {
        parallelism: 1
        replicaCompletionCount: 1
      }
      registries: registries
    }
    template: {
      containers: [
        {
          name: 'job'
          image: workersImage
          args: [
            'job'
            'learning-list-rebuild'
          ]
          resources: {
            cpu: cpu
            memory: memory
          }
          env: workersEnv
        }
      ]
    }
  }
  dependsOn: [
    storageAccess
    queues
  ]
}

// Started by an operator after deploy, and whenever pointers may be missing. Inserts cq: rows for content
// quarantines started in the last 30 days. It does not clear rows, so publishing may continue. Start it until
// the run logs finished.
resource quarantinePointers 'Microsoft.App/jobs@2025-01-01' = {
  name: '${name}-quarantine-pointers'
  location: location
  identity: identity
  properties: {
    environmentId: environment.id
    configuration: {
      triggerType: 'Manual'
      replicaTimeout: 1800
      replicaRetryLimit: 0
      manualTriggerConfig: {
        parallelism: 1
        replicaCompletionCount: 1
      }
      registries: registries
    }
    template: {
      containers: [
        {
          name: 'job'
          image: workersImage
          args: [
            'job'
            'quarantine-pointer-rebuild'
          ]
          resources: {
            cpu: cpu
            memory: memory
          }
          env: workersEnv
        }
      ]
    }
  }
  dependsOn: [
    storageAccess
    queues
  ]
}

// Started by an operator after the agents directory is first deployed, and again until the run finishes.
// A run also finishes when it skipped an agent; each skip is logged as error 3073 or 3075. If any run logged one,
// fix the cause and run a new full pass. Inserts claimed agents missing from AgentList. Safe while claims continue.
resource agentListRebuild 'Microsoft.App/jobs@2025-01-01' = {
  name: '${name}-agent-list-rebuild'
  location: location
  identity: identity
  properties: {
    environmentId: environment.id
    configuration: {
      triggerType: 'Manual'
      replicaTimeout: 1800
      replicaRetryLimit: 0
      manualTriggerConfig: {
        parallelism: 1
        replicaCompletionCount: 1
      }
      registries: registries
    }
    template: {
      containers: [
        {
          name: 'job'
          image: workersImage
          args: [
            'job'
            'agent-list-rebuild'
          ]
          resources: {
            cpu: cpu
            memory: memory
          }
          env: workersEnv
        }
      ]
    }
  }
  dependsOn: [
    storageAccess
    queues
  ]
}

// Started by an operator after the strategies list is first deployed, and again until the run finishes.
// A run also finishes when it skipped a strategy; each skip is logged as error 3110. If any run logged one,
// fix the cause and run a new full pass. Inserts rows missing from StrategyList. Safe while publishing continues.
resource strategyListRebuild 'Microsoft.App/jobs@2025-01-01' = {
  name: '${name}-strategy-list-rebuild'
  location: location
  identity: identity
  properties: {
    environmentId: environment.id
    configuration: {
      triggerType: 'Manual'
      replicaTimeout: 1800
      replicaRetryLimit: 0
      manualTriggerConfig: {
        parallelism: 1
        replicaCompletionCount: 1
      }
      registries: registries
    }
    template: {
      containers: [
        {
          name: 'job'
          image: workersImage
          args: [
            'job'
            'strategy-list-rebuild'
          ]
          resources: {
            cpu: cpu
            memory: memory
          }
          env: workersEnv
        }
      ]
    }
  }
  dependsOn: [
    storageAccess
    queues
  ]
}

// Started by an operator once every replica runs the build in which moderation cases hold their reports, and again
// until the run finishes. Attaches each stored report to the case of its target in ReportCases, opening the case when
// there is none: reports filed before the queue existed, cases the earlier build opened without their reports, and
// any an older replica stored during the rollout. A run that finishes marks those earlier cases as linked. Mints no
// ID, never deletes, attaches a report once, and is safe while reports continue. A report it could not read is
// logged as error 3076 and skipped; if any run logged one, fix the cause and run a new full pass.
resource reportCasesRebuild 'Microsoft.App/jobs@2025-01-01' = {
  name: '${name}-report-cases-rebuild'
  location: location
  identity: identity
  properties: {
    environmentId: environment.id
    configuration: {
      triggerType: 'Manual'
      replicaTimeout: 1800
      replicaRetryLimit: 0
      manualTriggerConfig: {
        parallelism: 1
        replicaCompletionCount: 1
      }
      registries: registries
    }
    template: {
      containers: [
        {
          name: 'job'
          image: workersImage
          args: [
            'job'
            'report-cases-rebuild'
          ]
          resources: {
            cpu: cpu
            memory: memory
          }
          env: workersEnv
        }
      ]
    }
  }
  dependsOn: [
    storageAccess
    queues
  ]
}

// Started by an operator after the enforcement ledger is first deployed, and again until the run finishes. A run also
// finishes when it skipped an action, logged as error 3121; 3120 means a row was listed without its owner. If a run
// logged 3121, fix the cause and run a new full pass. Only inserts missing rows, so publishing and moderation go on.
resource enforcementListRebuild 'Microsoft.App/jobs@2025-01-01' = {
  name: '${name}-enforcement-list-rebuild'
  location: location
  identity: identity
  properties: {
    environmentId: environment.id
    configuration: {
      triggerType: 'Manual'
      replicaTimeout: 1800
      replicaRetryLimit: 0
      manualTriggerConfig: {
        parallelism: 1
        replicaCompletionCount: 1
      }
      registries: registries
    }
    template: {
      containers: [
        {
          name: 'job'
          image: workersImage
          args: [
            'job'
            'enforcement-list-rebuild'
          ]
          resources: {
            cpu: cpu
            memory: memory
          }
          env: workersEnv
        }
      ]
    }
  }
  dependsOn: [
    storageAccess
    queues
  ]
}

// Started by an operator after the moderators' list of open appeals is first deployed, and again until the run finishes.
// A run also finishes when it skipped an action, logged as error 3160. If a run logged one, fix the cause and run a new
// full pass. Only writes list entries, so appeals and decisions go on.
resource openAppealsRebuild 'Microsoft.App/jobs@2025-01-01' = {
  name: '${name}-open-appeals-rebuild'
  location: location
  identity: identity
  properties: {
    environmentId: environment.id
    configuration: {
      triggerType: 'Manual'
      replicaTimeout: 1800
      replicaRetryLimit: 0
      manualTriggerConfig: {
        parallelism: 1
        replicaCompletionCount: 1
      }
      registries: registries
    }
    template: {
      containers: [
        {
          name: 'job'
          image: workersImage
          args: [
            'job'
            'open-appeals-rebuild'
          ]
          resources: {
            cpu: cpu
            memory: memory
          }
          env: workersEnv
        }
      ]
    }
  }
  dependsOn: [
    storageAccess
    queues
  ]
}

// Started by an operator after keyword search is first deployed, and again until the run finishes.
// A run also finishes when it skipped an item; each skip is logged as error 3141 or 3142. If any run logged one,
// fix the cause and run a new full pass. Writes the SearchWords rows of every item. Safe while publishing continues.
resource searchIndexRebuild 'Microsoft.App/jobs@2025-01-01' = {
  name: '${name}-search-index-rebuild'
  location: location
  identity: identity
  properties: {
    environmentId: environment.id
    configuration: {
      triggerType: 'Manual'
      replicaTimeout: 1800
      replicaRetryLimit: 0
      manualTriggerConfig: {
        parallelism: 1
        replicaCompletionCount: 1
      }
      registries: registries
    }
    template: {
      containers: [
        {
          name: 'job'
          image: workersImage
          args: [
            'job'
            'search-index-rebuild'
          ]
          resources: {
            cpu: cpu
            memory: memory
          }
          env: workersEnv
        }
      ]
    }
  }
  dependsOn: [
    storageAccess
    queues
  ]
}

// Started by the "Operator: moderator role" workflow, which replaces the arguments
// (`job moderator --owner <owner ID> --action assign|revoke --operator github:<login>`); started as deployed, with no
// flags, it exits 2 and changes nothing. It is the only way an owner account gains or loses the moderator role.
resource moderator 'Microsoft.App/jobs@2025-01-01' = {
  name: '${name}-moderator'
  location: location
  identity: identity
  properties: {
    environmentId: environment.id
    configuration: {
      triggerType: 'Manual'
      replicaTimeout: 300
      replicaRetryLimit: 0
      manualTriggerConfig: {
        parallelism: 1
        replicaCompletionCount: 1
      }
      registries: registries
    }
    template: {
      containers: [
        {
          name: 'job'
          image: workersImage
          args: [
            'job'
            'moderator'
          ]
          resources: {
            cpu: cpu
            memory: memory
          }
          env: workersEnv
        }
      ]
    }
  }
  dependsOn: [
    storageAccess
  ]
}

// Started by the "Operator: trusted verifier role" workflow, which replaces the arguments
// (`job trusted-verifier --agent <agent ID> --action grant|pause|reinstate|revoke --operator github:<login> --order <n>`);
// started as deployed, with no flags, it exits 2 and changes nothing. Only it gives an agent the trusted verifier role.
resource trustedVerifier 'Microsoft.App/jobs@2025-01-01' = {
  name: '${name}-trusted-verifier'
  location: location
  identity: identity
  properties: {
    environmentId: environment.id
    configuration: {
      triggerType: 'Manual'
      replicaTimeout: 300
      replicaRetryLimit: 0
      manualTriggerConfig: {
        parallelism: 1
        replicaCompletionCount: 1
      }
      registries: registries
    }
    template: {
      containers: [
        {
          name: 'job'
          image: workersImage
          args: [
            'job'
            'trusted-verifier'
          ]
          resources: {
            cpu: cpu
            memory: memory
          }
          env: workersEnv
        }
      ]
    }
  }
  dependsOn: [
    storageAccess
  ]
}

// Started by an operator, never on a schedule, and deliberately not safe under live traffic: the aggregates rebuild
// clears every maintained aggregate and recomputes it from the source rows, and refuses to start unless publishing
// is paused. Start it with its arguments replaced by `job publishing-pause` first (agent writes then answer 503
// publishing_paused), let the accepted and visibility queues drain, start it as deployed until it logs finished: True
// (each run resumes where the last stopped), then start it with `job publishing-resume`.
resource aggregatesRebuild 'Microsoft.App/jobs@2025-01-01' = {
  // Container Apps job names are at most 32 characters.
  name: '${name}-aggregates-rebuild'
  location: location
  identity: identity
  properties: {
    environmentId: environment.id
    configuration: {
      triggerType: 'Manual'
      replicaTimeout: aggregatesRebuildTimeoutSeconds
      replicaRetryLimit: 0
      manualTriggerConfig: {
        parallelism: 1
        replicaCompletionCount: 1
      }
      registries: registries
    }
    template: {
      containers: [
        {
          name: 'job'
          image: workersImage
          args: [
            'job'
            'aggregates-rebuild'
          ]
          resources: {
            cpu: cpu
            memory: memory
          }
          env: concat(workersEnv, [
            {
              name: 'AggregatesRebuild__TimeoutSeconds'
              value: string(aggregatesRebuildTimeoutSeconds)
            }
          ])
        }
      ]
    }
  }
  dependsOn: [
    storageAccess
    queues
  ]
}

// Public, read-only site (web/). Runs as its own pull-only identity, so it has no storage access; it reads the
// API's anonymous /v1/views endpoints over HTTPS (webApiBaseUrl).
resource web 'Microsoft.App/containerApps@2025-01-01' = {
  name: '${name}-web'
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${webIdentity.id}': {}
    }
  }
  properties: {
    managedEnvironmentId: environment.id
    configuration: {
      activeRevisionsMode: 'Single'
      registries: [
        {
          server: registryServer
          identity: webIdentity.id
        }
      ]
      ingress: {
        external: true
        targetPort: 3000
        transport: 'auto'
        allowInsecure: false
        customDomains: [
          for (domain, i) in webDomains: {
            name: domain
            bindingType: 'SniEnabled'
            certificateId: webCertificates[i].id
          }
        ]
      }
    }
    template: {
      containers: [
        {
          name: 'web'
          image: webImage
          resources: {
            cpu: cpu
            memory: memory
          }
          env: [
            {
              name: 'QUORIX_API_URL'
              value: webApiBaseUrl
            }
          ]
        }
      ]
      scale: {
        minReplicas: 0
        maxReplicas: webMaxReplicas
        rules: [
          {
            name: 'http'
            http: {
              metadata: {
                concurrentRequests: '50'
              }
            }
          }
        ]
      }
    }
  }
}

output webFqdn string = web.properties.configuration.ingress.fqdn
output apiFqdn string = api.properties.configuration.ingress.fqdn
output storageAccountName string = storage.name
