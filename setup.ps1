# Sets up the local API: secrets in the .NET user secrets and the team configuration.
# Secrets live in your Windows profile, outside this folder and outside Git.
# Run it again whenever you want to change a value: leave it blank to keep the current one.

$ErrorActionPreference = 'Stop'
$api = Join-Path $PSScriptRoot 'src\MrDescriptionHelper.Api'

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-Host 'The .NET SDK was not found. Install the .NET 8 SDK and run this script again.' -ForegroundColor Red
    exit 1
}

function Read-Secret([string]$prompt) {
    $secure = Read-Host -Prompt $prompt -AsSecureString
    $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    try { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
}

function Set-Secret([string]$key, [string]$value) {
    if ([string]::IsNullOrWhiteSpace($value)) { return }
    dotnet user-secrets set $key $value --project $api | Out-Null
    Write-Host "  $key saved." -ForegroundColor Green
}

$existing = dotnet user-secrets list --project $api 2>$null

# Team configuration (outside Git): project prefix, product profiles, glossary and language
$localConfig = Join-Path $api 'appsettings.Local.json'
if (Test-Path $localConfig) {
    Write-Host "  Using the team configuration in $localConfig" -ForegroundColor Green
} else {
    Write-Host ''
    Write-Host 'appsettings.Local.json not found. If your team has one, copy it to' -ForegroundColor Yellow
    Write-Host "  $localConfig" -ForegroundColor Yellow
    Write-Host 'and run this script again. Or answer below to create a basic one.' -ForegroundColor Yellow
    $baseUrl = Read-Host 'GitLab URL (Enter = https://gitlab.com)'
    if ([string]::IsNullOrWhiteSpace($baseUrl)) { $baseUrl = 'https://gitlab.com' }
    $prefix = ''
    while ([string]::IsNullOrWhiteSpace($prefix)) {
        $prefix = Read-Host 'Group whose projects can be described (e.g. my-group/my-projects)'
    }
    $language = Read-Host 'Default description language: pt-BR, en or es (Enter = pt-BR)'
    if ($language -notin @('pt-BR', 'en', 'es')) { $language = 'pt-BR' }
    $config = [ordered]@{
        Helper = [ordered]@{ AllowedProjectPrefix = ($prefix.Trim('/') + '/') }
        GitLab = [ordered]@{ BaseUrl = $baseUrl.TrimEnd('/') }
        Team   = [ordered]@{ Name = ''; Language = $language; DefaultProductName = ''; Glossary = @(); Profiles = @() }
    }
    $config | ConvertTo-Json -Depth 10 | Set-Content -Path $localConfig -Encoding UTF8
    Write-Host "  $localConfig created. See appsettings.Local.example.json for profiles and the glossary." -ForegroundColor Green
}

Write-Host ''
Write-Host '== MR Description Helper: setup ==' -ForegroundColor Cyan
Write-Host 'Leave blank to keep the current value.'
Write-Host ''

Set-Secret 'GitLab:Token' (Read-Secret 'Read-only GitLab token (glpat-...)')

# By default the AI runs through Claude Code with your subscription: no API key needed
if (Get-Command claude -ErrorAction SilentlyContinue) {
    Write-Host '  Claude Code found: descriptions will use your subscription, at no extra cost.' -ForegroundColor Green
} else {
    Write-Host '  The "claude" command was not found on the PATH. Install Claude Code and use /login with your account.' -ForegroundColor Yellow
}

Write-Host ''
$useJira = Read-Host 'Set up Jira to use the issue as context? (y/N)'
if ($useJira -match '^[yYsS]') {
    Set-Secret 'Jira:BaseUrl' (Read-Host 'Jira URL (e.g. https://yourcompany.atlassian.net)')
    Set-Secret 'Jira:Email' (Read-Host 'Your Jira e-mail')
    Set-Secret 'Jira:ApiToken' (Read-Secret 'Jira API token')
}

# Token the extension uses to talk to the local API
$localToken = $null
foreach ($line in $existing) {
    if ($line -match '^Helper:LocalToken = (.+)$') { $localToken = $Matches[1].Trim() }
}
if (-not $localToken) {
    $bytes = New-Object byte[] 24
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    $localToken = [Convert]::ToBase64String($bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=')
    Set-Secret 'Helper:LocalToken' $localToken
}

Write-Host ''
Write-Host 'Done. Paste this token in the extension options:' -ForegroundColor Cyan
Write-Host "  $localToken" -ForegroundColor Yellow
Write-Host ''
Write-Host 'To start the API:' -ForegroundColor Cyan
Write-Host '  dotnet run --project src\MrDescriptionHelper.Api'
