<#
.SYNOPSIS
  Enters the provider keys and admin numbers into BaytReel's container apps. Safe to run again.

.DESCRIPTION
  Run after .\deploy\azure\azure-setup.ps1:

    .\deploy\azure\azure-secrets.ps1

  Asks for each value. Secret values are hidden while you type and go straight to Azure as
  Container Apps secrets; they are not printed, saved to a file or stored in the repo. Press Enter
  to keep a value that's already set. The api and worker restart with the new values.
#>
param(
    [string]$Prefix = 'baytreel',
    [string]$Environment = 'staging'
)

$ErrorActionPreference = 'Stop'

function Invoke-Az {
    $output = & az @args --only-show-errors -o json
    if ($LASTEXITCODE -ne 0) {
        # Only the command words, never the values: those can include keys.
        $command = @($args | ForEach-Object { "$_" } | Where-Object { $_ -notlike '-*' } | Select-Object -First 3) -join ' '
        throw "az $command failed (exit $LASTEXITCODE). See the error above."
    }
    if ($output) { return ($output | Out-String | ConvertFrom-Json) }
}

function Read-Plain([string]$Prompt) {
    $secure = Read-Host -AsSecureString $Prompt
    $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    try { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr).Trim() }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
}

# A setting: plain values become environment variables; secret ones become a Container Apps
# secret plus an environment variable that refers to it.
function Read-Setting([string]$Name, [string]$Prompt, [string]$Default, [string]$Secret, [int]$MinLength = 0) {
    $isSet = $script:existingVars -contains $Name
    $hint = if ($isSet) { ' [set; Enter keeps it]' } elseif ($Default) { " [$Default]" } else { '' }
    if ($Secret) {
        $value = Read-Plain "$Prompt$hint"
        # Ctrl+V in a hidden prompt types one control character instead of pasting; right-click pastes.
        while ($value -and $value.Length -lt $MinLength) {
            Write-Warning "That's only $($value.Length) characters; expected at least $MinLength. Paste with a right-click, not Ctrl+V."
            $value = Read-Plain "$Prompt$hint"
        }
    }
    else {
        $value = (Read-Host "$Prompt$hint").Trim()
    }
    if (-not $value -and $Default -and -not $isSet) { $value = $Default }
    if (-not $value) {
        if (-not $isSet) { Write-Warning "$Name is still empty." }
        return
    }
    if ($Secret) {
        $script:secrets[$Secret] = $value
        $script:vars[$Name] = "secretref:$Secret"
    }
    else {
        $script:vars[$Name] = $value
    }
}

$short = if ($Environment -eq 'staging') { 'stg' } else { $Environment }
$group = "$Prefix-$Environment"
$apiApp = "$Prefix-$short-api"
$workerApp = "$Prefix-$short-worker"

$api = Invoke-Az containerapp show --name $apiApp --resource-group $group
$existingVars = @($api.properties.template.containers[0].env | ForEach-Object { $_.name })
$secrets = @{}
$vars = @{}

Write-Host "Container apps: $apiApp, $workerApp"
Write-Host ''
Write-Host 'Admins (sign-in numbers that can open /admin, in E.164, e.g. +96170123456)'
Read-Setting 'Admin__PhoneNumbers__0' 'First admin number'
Read-Setting 'Admin__PhoneNumbers__1' 'Second admin number (optional)'

Write-Host ''
Write-Host 'WhatsApp sign-in codes: staging uses the HomeReel number and its authentication template (the defaults);'
Write-Host 'the token is the same system user token (Meta Business settings > System users).'
# The phone number ID (WhatsApp > API Setup, under the "From" number), not the system user's ID.
Read-Setting 'WhatsApp__PhoneNumberId' 'Phone number ID (WhatsApp > API Setup, not the system user ID)' '1383851204818859'
Read-Setting 'WhatsApp__AuthTemplateName' 'Authentication template name' 'homereel_login'
Read-Setting 'WhatsApp__AccessToken' 'System user access token (paste with right-click)' -Secret 'whatsapp-token' -MinLength 50

Write-Host ''
Write-Host 'Cloudflare R2 (R2 > Overview for the account ID; R2 > Manage API tokens for the keys)'
# The apps don't start without the storage endpoint, so this one is asked until it's set.
$hasEndpoint = $existingVars -contains 'Storage__ServiceUrl'
do {
    $accountId = (Read-Host ('Cloudflare account ID (32 letters and digits, R2 > Overview)' + $(if ($hasEndpoint) { ' [set; Enter keeps it]' } else { '' }))).Trim()
    if ($accountId -and $accountId -notmatch '^[0-9a-fA-F]{32}$') {
        Write-Warning 'An account ID is 32 letters and digits, e.g. 0123456789abcdef0123456789abcdef.'
        $accountId = ''
    }
} while (-not $accountId -and -not $hasEndpoint)
if ($accountId) { $vars['Storage__ServiceUrl'] = "https://$($accountId.ToLowerInvariant()).r2.cloudflarestorage.com" }
Read-Setting 'Storage__Bucket' 'Bucket name' 'baytreel-staging'
Read-Setting 'Storage__AccessKey' 'Access Key ID (paste with right-click)' -Secret 'storage-access-key' -MinLength 20
Read-Setting 'Storage__SecretKey' 'Secret Access Key (paste with right-click)' -Secret 'storage-secret-key' -MinLength 40

Write-Host ''
Write-Host 'Anthropic (console.anthropic.com > API keys; set a monthly limit on the key for staging)'
Read-Setting 'Anthropic__ApiKey' 'API key (paste with right-click)' -Secret 'anthropic-api-key' -MinLength 40

if ($vars.Count -eq 0) {
    Write-Host 'Nothing changed.'
    exit 0
}

# A changed secret reaches running containers only with a new revision; this setting forces one.
if ($secrets.Count -gt 0) { $vars['SECRETS_UPDATED_AT'] = (Get-Date).ToUniversalTime().ToString('o') }

foreach ($app in $apiApp, $workerApp) {
    if ($secrets.Count -gt 0) {
        $pairs = @($secrets.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" })
        Invoke-Az containerapp secret set --name $app --resource-group $group --secrets @pairs | Out-Null
    }
    $pairs = @($vars.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" })
    Invoke-Az containerapp update --name $app --resource-group $group --set-env-vars @pairs | Out-Null
}

Write-Host ''
Write-Host ("Saved: " + (($vars.Keys | Sort-Object) -join ', ')) -ForegroundColor Green
Write-Host 'The api and worker restart with the new settings.'
