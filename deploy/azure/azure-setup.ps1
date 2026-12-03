<#
.SYNOPSIS
  Creates (or updates) BaytReel's staging environment on Azure. Safe to run again.

.DESCRIPTION
  Run from the repo root after `az login` with your own Azure account:

    .\deploy\azure\azure-setup.ps1

  Creates, in one resource group and region (architecture §10):
    - PostgreSQL Flexible Server 17 (Burstable B1ms, 32 GB, 7-day backups) with the vector,
      pg_trgm and unaccent extensions allowed, and the database "baytreel"
    - Azure Container Registry (Basic) for the api and worker images
    - Log Analytics workspace and a Container Apps environment
    - Container apps "api" (public HTTPS, scales to zero) and "worker" (one replica, no ingress),
      and the manual job "migrate" that the deploy runs before each release
    - Generated secrets (database passwords, JWT and OTP keys) stored as Container Apps secrets.
      They go straight into Azure; they are never printed or written to the repo.
    - A federated login for GitHub Actions (no stored password) and the repository variables the
      deploy job needs (via the GitHub CLI if it's signed in, otherwise printed for you to add).

  Provider keys (WhatsApp, Cloudflare R2, Anthropic) and admin numbers are entered afterwards with
  .\deploy\azure\azure-secrets.ps1.

.PARAMETER Location
  Azure region. New subscriptions can't create PostgreSQL in some busy regions (e.g.
  germanywestcentral, westeurope); the script checks this first.
#>
param(
    [string]$Location = 'francecentral',
    [string]$Prefix = 'baytreel',
    [string]$Environment = 'staging',
    [string]$GitHubRepo = 'mahmoudhsein/baytreel',
    # The subject GitHub puts in the deploy job's login token. This repository's tokens use the format
    # with owner and repo IDs; a failed deploy login prints the exact value to use.
    [string]$GitHubOidcSubject = 'repo:mahmoudhsein@16366192/baytreel@1477624129:environment:staging'
)

$ErrorActionPreference = 'Stop'

function Invoke-Az {
    # Runs az and fails loudly; returns parsed JSON when there is output.
    $output = & az @args --only-show-errors -o json
    if ($LASTEXITCODE -ne 0) {
        # Only the command words (e.g. "az postgres flexible-server create"), never the values:
        # those can include passwords.
        $command = @($args | ForEach-Object { "$_" } | Where-Object { $_ -notlike '-*' } | Select-Object -First 3) -join ' '
        throw "az $command failed (exit $LASTEXITCODE). See the error above."
    }
    if ($output) { return ($output | Out-String | ConvertFrom-Json) }
}

function Test-Az {
    # True when the az command succeeds (used for "does it exist?" checks). Windows PowerShell
    # turns redirected error output into terminating errors under 'Stop', hence 'Continue' here.
    $ErrorActionPreference = 'Continue'
    & az @args --only-show-errors -o none 2>$null
    return $LASTEXITCODE -eq 0
}

function New-Secret([int]$Length = 48) {
    # Letters and digits only, so values never need quoting anywhere (the migrate job also requires it).
    $alphabet = 'abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789'
    $bytes = New-Object byte[] $Length
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    return -join ($bytes | ForEach-Object { $alphabet[$_ % $alphabet.Length] })
}

function Grant-Role([string]$PrincipalId, [string]$Role, [string]$Scope) {
    # Matches on the object ID instead of `list --assignee`, which looks the ID up in Entra ID and
    # fails for a few minutes after an identity is created. The create can hit the same delay, so
    # it retries for up to about three minutes.
    $existing = @(Invoke-Az role assignment list --scope $Scope --role $Role | Where-Object { $_.principalId -eq $PrincipalId })
    if ($existing.Count -gt 0) { return }
    for ($attempt = 1; ; $attempt++) {
        if (Test-Az role assignment create --assignee-object-id $PrincipalId --assignee-principal-type ServicePrincipal --role $Role --scope $Scope) { return }
        if ($attempt -ge 12) {
            Invoke-Az role assignment create --assignee-object-id $PrincipalId --assignee-principal-type ServicePrincipal --role $Role --scope $Scope | Out-Null
            return
        }
        Write-Host "  Waiting for the new identity to reach Entra ID ($attempt/12) ..."
        Start-Sleep -Seconds 15
    }
}

function Get-SecretNames([string]$Kind, [string]$Name) {
    # $Kind is 'app' (container app) or 'job'.
    $list = if ($Kind -eq 'job') { Invoke-Az containerapp job secret list --name $Name --resource-group $group } else { Invoke-Az containerapp secret list --name $Name --resource-group $group }
    return @($list | ForEach-Object { $_.name })
}

function Set-Secrets([string]$Kind, [string]$Name, [hashtable]$Secrets) {
    # Container Apps secret names: lowercase letters, digits and '-'. Values stay on this computer's
    # command line only for the duration of the call.
    if ($Secrets.Count -eq 0) { return }
    $pairs = @($Secrets.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" })
    if ($Kind -eq 'job') { Invoke-Az containerapp job secret set --name $Name --resource-group $group --secrets @pairs | Out-Null }
    else { Invoke-Az containerapp secret set --name $Name --resource-group $group --secrets @pairs | Out-Null }
}

function Set-EnvVars([string]$Kind, [string]$Name, [hashtable]$Vars) {
    # Values are plain settings or "secretref:<secret name>".
    if ($Vars.Count -eq 0) { return }
    $pairs = @($Vars.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" })
    if ($Kind -eq 'job') { Invoke-Az containerapp job update --name $Name --resource-group $group --set-env-vars @pairs | Out-Null }
    else { Invoke-Az containerapp update --name $Name --resource-group $group --set-env-vars @pairs | Out-Null }
}

if (-not (Get-Command az -ErrorAction SilentlyContinue)) {
    throw 'The Azure CLI (az) is not installed. Install it, run "az login", then run this script again.'
}
Invoke-Az extension add --name containerapp --upgrade | Out-Null

# --- Which account and subscription -----------------------------------------------------------
$account = Invoke-Az account show
Write-Host ''
Write-Host "Signed in as:   $($account.user.name)"
Write-Host "Subscription:   $($account.name)"
Write-Host "Region:         $Location"
Write-Host "Environment:    $Environment"
Write-Host ''
if ((Read-Host 'Create or update BaytReel here? (y/n)') -ne 'y') {
    Write-Host 'Stopped. Switch with "az login" or "az account set --subscription <name>".'
    exit 1
}

# Short, stable suffix from the subscription ID: some names must be globally unique, and re-runs
# must find the same resources.
$sha = [Security.Cryptography.SHA256]::Create()
$hash = $sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($account.id))
$suffix = -join ($hash[0..2] | ForEach-Object { $_.ToString('x2') })

$short = if ($Environment -eq 'staging') { 'stg' } else { $Environment }
$group = "$Prefix-$Environment"
$dbServer = "$Prefix-$short-db-$suffix"
$dbName = 'baytreel'
$dbOwner = 'baytreel_owner'
$registry = "$Prefix$short$suffix"          # letters and digits only
$workspace = "$Prefix-$short-logs"
$containerEnv = "$Prefix-$short-env"
$identity = "$Prefix-$short-pull"
$apiApp = "$Prefix-$short-api"
$workerApp = "$Prefix-$short-worker"
$migrateJob = "$Prefix-$short-migrate"
$placeholder = 'mcr.microsoft.com/k8se/quickstart:latest'   # until the first deploy pushes real images

# --- Service providers ------------------------------------------------------------------------
foreach ($namespace in 'Microsoft.DBforPostgreSQL', 'Microsoft.App', 'Microsoft.OperationalInsights', 'Microsoft.ContainerRegistry', 'Microsoft.ManagedIdentity') {
    $state = (Invoke-Az provider show --namespace $namespace).registrationState
    if ($state -ne 'Registered') {
        Write-Host "Enabling $namespace for this subscription (can take a few minutes) ..."
        Invoke-Az provider register --namespace $namespace --wait | Out-Null
    }
}

# --- Resource group ---------------------------------------------------------------------------
$skus = @(Invoke-Az postgres flexible-server list-skus --location $Location)
if ($skus.Count -gt 0 -and $skus[0].reason) {
    throw "PostgreSQL can't be created in '$Location' for this subscription: $($skus[0].reason) Run again with -Location francecentral (or northeurope, italynorth)."
}
Write-Host "Resource group $group ..."
if ((Invoke-Az group exists --name $group) -ne $true) {
    Invoke-Az group create --name $group --location $Location | Out-Null
}

# --- PostgreSQL -------------------------------------------------------------------------------
$newOwnerPassword = $null
if (Test-Az postgres flexible-server show --name $dbServer --resource-group $group) {
    Write-Host "PostgreSQL server $dbServer exists."
}
else {
    Write-Host "Creating PostgreSQL server $dbServer (takes about 5-10 minutes) ..."
    $newOwnerPassword = New-Secret 32
    # --public-access 0.0.0.0 allows connections from Azure services only (our container apps).
    Invoke-Az postgres flexible-server create `
        --name $dbServer --resource-group $group --location $Location `
        --tier Burstable --sku-name Standard_B1ms --storage-size 32 --version 17 `
        --admin-user $dbOwner --admin-password $newOwnerPassword `
        --public-access 0.0.0.0 --backup-retention 7 --yes | Out-Null
}
# Extensions must be allow-listed before the migrate job can create them.
Invoke-Az postgres flexible-server parameter set --server-name $dbServer --resource-group $group `
    --name azure.extensions --value 'VECTOR,PG_TRGM,UNACCENT' | Out-Null
# Newer Azure CLI versions name the database with --name, older ones with --database-name, so the
# check lists databases and the create tries the new flag first.
$databases = @(Invoke-Az postgres flexible-server db list --server-name $dbServer --resource-group $group | ForEach-Object { $_.name })
if ($databases -notcontains $dbName) {
    if (-not (Test-Az postgres flexible-server db create --server-name $dbServer --resource-group $group --name $dbName)) {
        Invoke-Az postgres flexible-server db create --server-name $dbServer --resource-group $group --database-name $dbName | Out-Null
    }
}
$dbHost = "$dbServer.postgres.database.azure.com"

# --- Registry, logs, environment, identity ----------------------------------------------------
Write-Host "Container registry $registry ..."
if (-not (Test-Az acr show --name $registry --resource-group $group)) {
    Invoke-Az acr create --name $registry --resource-group $group --location $Location --sku Basic --admin-enabled false | Out-Null
}
$acr = Invoke-Az acr show --name $registry --resource-group $group

Write-Host "Log Analytics workspace $workspace ..."
if (-not (Test-Az monitor log-analytics workspace show --workspace-name $workspace --resource-group $group)) {
    Invoke-Az monitor log-analytics workspace create --workspace-name $workspace --resource-group $group --location $Location --retention-time 30 | Out-Null
}
$logs = Invoke-Az monitor log-analytics workspace show --workspace-name $workspace --resource-group $group

Write-Host "Container Apps environment $containerEnv ..."
if (-not (Test-Az containerapp env show --name $containerEnv --resource-group $group)) {
    $logKey = (Invoke-Az monitor log-analytics workspace get-shared-keys --workspace-name $workspace --resource-group $group).primarySharedKey
    Invoke-Az containerapp env create --name $containerEnv --resource-group $group --location $Location `
        --logs-workspace-id $logs.customerId --logs-workspace-key $logKey | Out-Null
}

# The apps pull images with this identity; no registry password exists anywhere.
Write-Host "Pull identity $identity ..."
if (-not (Test-Az identity show --name $identity --resource-group $group)) {
    Invoke-Az identity create --name $identity --resource-group $group --location $Location | Out-Null
}
$pull = Invoke-Az identity show --name $identity --resource-group $group
Grant-Role $pull.principalId 'AcrPull' $acr.id

# --- Container apps and the migrate job -------------------------------------------------------
$registryArgs = @('--registry-server', $acr.loginServer, '--registry-identity', $pull.id)

Write-Host "Container app $apiApp ..."
if (-not (Test-Az containerapp show --name $apiApp --resource-group $group)) {
    # The placeholder listens on 80; the deploy switches the ingress to the API's port 8080.
    Invoke-Az containerapp create --name $apiApp --resource-group $group --environment $containerEnv `
        --image $placeholder --ingress external --target-port 80 --transport auto `
        --user-assigned $pull.id @registryArgs `
        --cpu 0.5 --memory 1Gi --min-replicas 0 --max-replicas 2 | Out-Null
}

Write-Host "Container app $workerApp ..."
if (-not (Test-Az containerapp show --name $workerApp --resource-group $group)) {
    # Exactly one worker: it polls the job queue, so it must not scale to zero.
    Invoke-Az containerapp create --name $workerApp --resource-group $group --environment $containerEnv `
        --image $placeholder --user-assigned $pull.id @registryArgs `
        --cpu 0.5 --memory 1Gi --min-replicas 1 --max-replicas 1 | Out-Null  # room for the headless browser
}

Write-Host "Migrate job $migrateJob ..."
if (-not (Test-Az containerapp job show --name $migrateJob --resource-group $group)) {
    # Runs the API image with "--migrate" (ENTRYPOINT stays "dotnet BaytReel.Api.dll").
    Invoke-Az containerapp job create --name $migrateJob --resource-group $group --environment $containerEnv `
        --trigger-type Manual --replica-timeout 1800 --replica-retry-limit 0 --parallelism 1 --replica-completion-count 1 `
        --image $placeholder --mi-user-assigned $pull.id @registryArgs `
        --cpu 0.5 --memory 1Gi '--args=--migrate' | Out-Null
}

$api = Invoke-Az containerapp show --name $apiApp --resource-group $group
$apiHost = $api.properties.configuration.ingress.fqdn
$siteUrl = "https://$apiHost"

# --- Secrets and settings ---------------------------------------------------------------------
$apiSecrets = Get-SecretNames 'app' $apiApp
$jobSecrets = Get-SecretNames 'job' $migrateJob
$appSecrets = @{}
$migrateSecrets = @{}

function ConnectionString([string]$User, [string]$Password) {
    return "Host=$dbHost;Database=$dbName;Username=$User;Password=$Password;SSL Mode=VerifyFull"
}

# The owner's password lives only in the migrate job. If an earlier run stopped before saving it,
# nothing can be using it yet, so a fresh one is set.
if (-not $newOwnerPassword -and $jobSecrets -notcontains 'db-migrations') {
    Write-Host 'Setting a new database owner password (an earlier run stopped before saving it) ...'
    $newOwnerPassword = New-Secret 32
    Invoke-Az postgres flexible-server update --name $dbServer --resource-group $group --admin-password $newOwnerPassword | Out-Null
}
if ($newOwnerPassword) { $migrateSecrets['db-migrations'] = ConnectionString $dbOwner $newOwnerPassword }

# App and platform role passwords: generated once; the migrate job creates the roles with them.
if ($apiSecrets -notcontains 'db-app' -or $jobSecrets -notcontains 'db-app-password') {
    $appPassword = New-Secret 32
    $platformPassword = New-Secret 32
    $appSecrets['db-app'] = ConnectionString 'baytreel_app' $appPassword
    $appSecrets['db-platform'] = ConnectionString 'baytreel_platform' $platformPassword
    $migrateSecrets['db-app-password'] = $appPassword
    $migrateSecrets['db-platform-password'] = $platformPassword
}
# Generated once; re-running keeps them (a new JWT key would sign everyone out).
if ($apiSecrets -notcontains 'jwt-signing-key') { $appSecrets['jwt-signing-key'] = New-Secret 64 }
if ($apiSecrets -notcontains 'otp-hash-key') { $appSecrets['otp-hash-key'] = New-Secret 64 }

Write-Host 'Secrets ...'
foreach ($app in $apiApp, $workerApp) { Set-Secrets 'app' $app $appSecrets }
Set-Secrets 'job' $migrateJob $migrateSecrets

$common = @{
    'DOTNET_ENVIRONMENT'                  = 'Production'
    'ASPNETCORE_ENVIRONMENT'              = 'Production'
    'ConnectionStrings__Default'          = 'secretref:db-app'
    'ConnectionStrings__Platform'         = 'secretref:db-platform'
    'Jwt__SigningKey'                     = 'secretref:jwt-signing-key'
    'Otp__HashKey'                        = 'secretref:otp-hash-key'
    'Otp__Sender'                         = 'WhatsApp'
    'Storage__Region'                     = 'auto'
}
$apiVars = $common.Clone()
# Container Apps terminates HTTPS in front of the app: trust its X-Forwarded-* headers so the app
# sees https and the client's IP (used for rate limiting).
$apiVars['ASPNETCORE_FORWARDEDHEADERS_ENABLED'] = 'true'

Write-Host 'Settings ...'
Set-EnvVars 'app' $apiApp $apiVars
Set-EnvVars 'app' $workerApp $common
Set-EnvVars 'job' $migrateJob @{
    'DOTNET_ENVIRONMENT'             = 'Production'
    'ASPNETCORE_ENVIRONMENT'         = 'Production'
    'ConnectionStrings__Migrations'  = 'secretref:db-migrations'
    'Database__AppRolePassword'      = 'secretref:db-app-password'
    'Database__PlatformRolePassword' = 'secretref:db-platform-password'
}

# --- GitHub Actions login (federated, no stored password) -------------------------------------
Write-Host 'GitHub deploy login ...'
$appRegName = "$Prefix-$short-github-deploy"
$appReg = @(Invoke-Az ad app list --display-name $appRegName) | Select-Object -First 1
if (-not $appReg) { $appReg = Invoke-Az ad app create --display-name $appRegName }
$clientId = $appReg.appId
if (-not (Test-Az ad sp show --id $clientId)) { Invoke-Az ad sp create --id $clientId | Out-Null }
$servicePrincipalId = (Invoke-Az ad sp show --id $clientId).id

$credentials = @(Invoke-Az ad app federated-credential list --id $clientId)
if (-not ($credentials | Where-Object { $_.subject -eq $GitHubOidcSubject })) {
    $credFile = Join-Path ([IO.Path]::GetTempPath()) ("baytreel-fic-" + [guid]::NewGuid().ToString('N') + '.json')
    try {
        $credential = @{ name = "github-$Environment"; issuer = 'https://token.actions.githubusercontent.com'; subject = $GitHubOidcSubject; audiences = @('api://AzureADTokenExchange') }
        [IO.File]::WriteAllText($credFile, (ConvertTo-Json $credential -Depth 3))
        # A credential of this name with an older subject is updated in place (names are unique).
        $sameName = $credentials | Where-Object { $_.name -eq $credential.name } | Select-Object -First 1
        if ($sameName) {
            Invoke-Az ad app federated-credential update --id $clientId --federated-credential-id $sameName.id --parameters "@$credFile" | Out-Null
        }
        else {
            Invoke-Az ad app federated-credential create --id $clientId --parameters "@$credFile" | Out-Null
        }
    }
    finally {
        Remove-Item $credFile -Force -ErrorAction SilentlyContinue
    }
}
# Push images to this registry and update the apps in this resource group, nothing else.
$groupId = (Invoke-Az group show --name $group).id
foreach ($grant in @(@{ Role = 'AcrPush'; Scope = $acr.id }, @{ Role = 'Contributor'; Scope = $groupId })) {
    Grant-Role $servicePrincipalId $grant.Role $grant.Scope
}

$variables = [ordered]@{
    AZURE_CLIENT_ID       = $clientId
    AZURE_TENANT_ID       = $account.tenantId
    AZURE_SUBSCRIPTION_ID = $account.id
    AZURE_RESOURCE_GROUP  = $group
    AZURE_REGISTRY        = $acr.loginServer
    AZURE_API_APP         = $apiApp
    AZURE_WORKER_APP      = $workerApp
    AZURE_MIGRATE_JOB     = $migrateJob
    AZURE_API_HOST        = $apiHost
}
$ghReady = $false
if (Get-Command gh -ErrorAction SilentlyContinue) {
    $ErrorActionPreference = 'Continue'
    & gh auth status *> $null
    $ghReady = $LASTEXITCODE -eq 0
    $ErrorActionPreference = 'Stop'
}
if ($ghReady) {
    # The deploy job runs in this GitHub environment; its login subject names it.
    & gh api -X PUT "repos/$GitHubRepo/environments/$Environment" *> $null
    foreach ($entry in $variables.GetEnumerator()) {
        & gh variable set $entry.Key --repo $GitHubRepo --env $Environment --body $entry.Value
        if ($LASTEXITCODE -ne 0) { $ghReady = $false; break }
    }
}

# --- Summary ----------------------------------------------------------------------------------
Write-Host ''
Write-Host 'Done.' -ForegroundColor Green
Write-Host "API (after the first deploy): $siteUrl"
Write-Host "Database: $dbServer (backups kept 7 days)"
Write-Host ''
if ($ghReady) {
    Write-Host "GitHub variables set on the '$Environment' environment of $GitHubRepo."
}
else {
    Write-Host "In GitHub, create the environment '$Environment' (Settings > Environments) and add these as its VARIABLES (not secrets):"
    foreach ($entry in $variables.GetEnumerator()) { Write-Host ("  {0} = {1}" -f $entry.Key, $entry.Value) }
}
Write-Host ''
Write-Host 'R2 bucket CORS policy (Cloudflare > R2 > bucket > Settings > CORS policy):'
$cors = @(@{ AllowedOrigins = @($siteUrl); AllowedMethods = @('GET', 'HEAD', 'PUT'); AllowedHeaders = @('*'); ExposeHeaders = @('ETag'); MaxAgeSeconds = 3600 })
Write-Host (ConvertTo-Json -InputObject $cors -Depth 3)
Write-Host ''
Write-Host 'Next: .\deploy\azure\azure-secrets.ps1 to enter the WhatsApp, R2 and Anthropic settings and the admin numbers.'
