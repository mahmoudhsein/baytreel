<#
.SYNOPSIS
  Enters the provider keys and admin emails into BaytReel's container apps. Safe to run again.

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
Write-Host 'Admins (sign-in emails that can open /admin)'
Read-Setting 'Admin__Emails__0' 'First admin email'
Read-Setting 'Admin__Emails__1' 'Second admin email (optional)'
Write-Host 'First admin password (10+ characters): lets admins sign in with email and password, no email service needed.'
Write-Host 'It only applies to admins who have no password yet; change it under Your account after signing in.'
Read-Setting 'Admin__BootstrapPassword' 'First admin password' -Secret 'admin-bootstrap-password' -MinLength 10

Write-Host ''
Write-Host 'Sign-in emails: any provider with SMTP (Resend: smtp.resend.com, user "resend", password = an API key;'
Write-Host 'Azure Communication Services: smtp.azurecomm.net). The sender address must be on a domain verified with the'
Write-Host 'provider (SPF and DKIM). Without a host the API still starts, but no sign-in code can be sent.'
Read-Setting 'Email__Host' 'SMTP host' 'smtp.resend.com'
Read-Setting 'Email__Port' 'SMTP port (STARTTLS)' '587'
Read-Setting 'Email__UserName' 'SMTP user name' 'resend'
Read-Setting 'Email__Password' 'SMTP password or API key (paste with right-click)' -Secret 'smtp-password' -MinLength 8
Read-Setting 'Email__FromAddress' 'Sender address' 'no-reply@baytreel.com'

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

Write-Host ''
Write-Host 'Azure AI Speech, for WhatsApp voice notes (portal.azure.com > the Speech resource > Keys and Endpoint; HomeReel''s works).'
Write-Host 'Without these, the Assistant asks the lead to type instead.'
Read-Setting 'Speech__Endpoint' 'Speech endpoint (https://...)'
Read-Setting 'Speech__Key' 'Speech key (paste with right-click)' -Secret 'speech-key' -MinLength 32

Write-Host ''
Write-Host 'WhatsApp through Zernio (zernio.com > Settings > API keys; the webhook secret is the "secret" you give Zernio when you create'
Write-Host 'the webhook, any long random text; the profile ID is the Zernio profile the agencies'' numbers are connected under).'
Read-Setting 'Assistant__Zernio__ApiKey' 'Zernio API key (paste with right-click)' -Secret 'zernio-api-key' -MinLength 20
Read-Setting 'Assistant__Zernio__WebhookSecret' 'Zernio webhook secret (paste with right-click)' -Secret 'zernio-webhook-secret' -MinLength 16
Read-Setting 'Assistant__Zernio__ProfileId' 'Zernio profile ID'
Read-Setting 'Assistant__Zernio__WebBaseUrl' 'Web address of the app (for the connect link)'
Write-Host 'Sharing posts to Facebook and Instagram uses the same Zernio key and web address. Its webhook is a second one in Zernio'
Write-Host '(events post.published, post.failed, post.partial, account.disconnected) with its own secret; Enter keeps the current one.'
Read-Setting 'Studio__Social__WebhookSecret' 'Zernio webhook secret for shared posts (paste with right-click)' -Secret 'zernio-social-webhook-secret' -MinLength 16
Read-Setting 'Assistant__WhatsApp__PublicBaseUrl' 'Public address of the API (shown as the webhook address)'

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
