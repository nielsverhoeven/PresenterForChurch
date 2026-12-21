// SPDX-License-Identifier: GPL-3.0-only
// PfC Central on Azure: a Linux App Service plan, a Web App for Containers and Azure Database for
// PostgreSQL flexible server (design/08-central-server.md, docs/central-server.md).
//
//   az group create -n <group> -l <region>
//   az deployment group create -g <group> -f main.bicep -p name=<short-name> image=<registry>/pfc-central:<tag> \
//       adminEmail=<e-mail> adminPassword=<password> databasePassword=<password>
//
// One instance only: the server serialises its writes in the process (decision CS5).

@description('Short name used for all resources (lower-case letters, digits and dashes).')
@minLength(3)
@maxLength(24)
param name string

@description('Region.')
param location string = resourceGroup().location

@description('Container image, for example ghcr.io/<owner>/pfc-central:<tag>.')
param image string

@description('Registry server URL when the image is private, for example https://ghcr.io. Empty for a public image.')
param registryUrl string = ''

@description('Registry user name for a private image.')
param registryUsername string = ''

@secure()
@description('Registry password or token for a private image.')
param registryPassword string = ''

@description('Name shown in the web UI and to the application.')
param serverName string = 'Presenter for Church Central'

@description('E-mail address of the first administrator (used only while there is no administrator).')
param adminEmail string

@secure()
@description('Password of the first administrator, at least 12 characters.')
param adminPassword string

@secure()
@description('Password of the PostgreSQL administrator.')
param databasePassword string

@description('App Service plan size. B1 is the smallest that keeps the app always on.')
param planSku string = 'B1'

@description('PostgreSQL compute size.')
param databaseSku string = 'Standard_B1ms'

@description('Largest file (media, Bible) in megabytes.')
param maxBlobMegabytes int = 200

@secure()
@description('Extra app settings, for example the Central__Oidc__... settings of an identity provider. Secure: it may hold a client secret.')
param extraSettings object = {}

var databaseName = 'pfc_central'
var databaseUser = 'pfcadmin'

resource postgres 'Microsoft.DBforPostgreSQL/flexibleServers@2024-08-01' = {
  name: '${name}-db'
  location: location
  sku: {
    name: databaseSku
    tier: 'Burstable'
  }
  properties: {
    version: '17'
    administratorLogin: databaseUser
    administratorLoginPassword: databasePassword
    storage: {
      storageSizeGB: 32
    }
    backup: {
      backupRetentionDays: 7
      geoRedundantBackup: 'Disabled'
    }
    highAvailability: {
      mode: 'Disabled'
    }
  }

  resource database 'databases' = {
    name: databaseName
  }

  // 0.0.0.0 is Azure's marker for "any service inside Azure", of any customer: the internet outside Azure is kept out,
  // the password is the protection inside it. For more, use virtual network integration with a private endpoint.
  resource allowAzure 'firewallRules' = {
    name: 'allow-azure-services'
    properties: {
      startIpAddress: '0.0.0.0'
      endIpAddress: '0.0.0.0'
    }
  }
}

resource plan 'Microsoft.Web/serverfarms@2024-04-01' = {
  name: '${name}-plan'
  location: location
  kind: 'linux'
  sku: {
    name: planSku
    capacity: 1
  }
  properties: {
    reserved: true
  }
}

var baseSettings = {
  WEBSITES_PORT: '8080'
  // /home is the persistent share: files and cookie keys live there. The database does not (SQLite cannot lock on it).
  WEBSITES_ENABLE_APP_SERVICE_STORAGE: 'true'
  Central__ServerName: serverName
  Central__DataDirectory: '/home/pfc-central'
  Central__TrustForwardedHeaders: 'true'
  Central__MaxBlobMegabytes: string(maxBlobMegabytes)
  Central__Database__Provider: 'postgres'
  Central__Database__ConnectionString: 'Host=${postgres.properties.fullyQualifiedDomainName};Database=${databaseName};Username=${databaseUser};Password=${databasePassword};SSL Mode=VerifyFull'
  Central__Bootstrap__AdminEmail: adminEmail
  Central__Bootstrap__AdminPassword: adminPassword
}

var registrySettings = empty(registryUrl) ? {} : {
  DOCKER_REGISTRY_SERVER_URL: registryUrl
  DOCKER_REGISTRY_SERVER_USERNAME: registryUsername
  DOCKER_REGISTRY_SERVER_PASSWORD: registryPassword
}

resource site 'Microsoft.Web/sites@2024-04-01' = {
  name: name
  location: location
  kind: 'app,linux,container'
  properties: {
    serverFarmId: plan.id
    httpsOnly: true
    // Blazor keeps a connection per browser tab: the same instance must answer.
    clientAffinityEnabled: true
    siteConfig: {
      linuxFxVersion: 'DOCKER|${image}'
      alwaysOn: true
      webSocketsEnabled: true
      http20Enabled: true
      minTlsVersion: '1.2'
      ftpsState: 'Disabled'
      healthCheckPath: '/healthz'
      numberOfWorkers: 1
    }
  }

  resource settings 'config' = {
    name: 'appsettings'
    properties: union(baseSettings, registrySettings, extraSettings)
  }
}

output url string = 'https://${site.properties.defaultHostName}'
output databaseHost string = postgres.properties.fullyQualifiedDomainName
