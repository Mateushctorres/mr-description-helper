# Sets up the local API: secrets in the .NET user secrets and the team configuration.
# Secrets live in your Windows profile, outside this folder and outside Git.
# Run it again whenever you want to change a value: leave it blank to keep the current one.
# Messages follow Team:Language in appsettings.Local.json (Portuguese for pt-BR), or the Windows language.
# The Portuguese texts have no accents on purpose: Windows PowerShell 5.1 garbles them in files without a BOM.

$ErrorActionPreference = 'Stop'
$api = Join-Path $PSScriptRoot 'src\MrDescriptionHelper.Api'
$localConfig = Join-Path $api 'appsettings.Local.json'

$pt = (Get-UICulture).Name -like 'pt*'
if (Test-Path $localConfig) {
    try {
        $teamLanguage = (Get-Content $localConfig -Raw | ConvertFrom-Json).Team.Language
        if ($teamLanguage) { $pt = $teamLanguage -like 'pt*' }
    } catch { }
}
function T([string]$en, [string]$ptText) { if ($pt) { $ptText } else { $en } }

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-Host (T 'The .NET SDK was not found. Install the .NET 8 SDK and run this script again.' 'O .NET SDK nao foi encontrado. Instale o .NET 8 SDK e rode este script de novo.') -ForegroundColor Red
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
    Write-Host ("  $key " + (T 'saved.' 'salvo.')) -ForegroundColor Green
}

$existing = dotnet user-secrets list --project $api 2>$null

# Team configuration (outside Git): project prefix, product profiles, glossary and language
if (Test-Path $localConfig) {
    Write-Host ((T '  Using the team configuration in ' '  Usando a configuracao do time em ') + $localConfig) -ForegroundColor Green
} else {
    Write-Host ''
    Write-Host (T 'appsettings.Local.json not found. If your team has one, copy it to' 'Nao encontrei o appsettings.Local.json. Se o seu time tem um pronto, copie para') -ForegroundColor Yellow
    Write-Host "  $localConfig" -ForegroundColor Yellow
    Write-Host (T 'and run this script again. Or answer below to create a basic one.' 'e rode este script de novo. Ou responda abaixo para criar um basico.') -ForegroundColor Yellow
    $baseUrl = Read-Host (T 'GitLab URL (Enter = https://gitlab.com)' 'URL do GitLab (Enter = https://gitlab.com)')
    if ([string]::IsNullOrWhiteSpace($baseUrl)) { $baseUrl = 'https://gitlab.com' }
    $prefix = ''
    while ([string]::IsNullOrWhiteSpace($prefix)) {
        $prefix = Read-Host (T 'Group whose projects can be described (e.g. my-group/my-projects)' 'Grupo cujos projetos podem ser descritos (ex.: meu-grupo/meus-projetos)')
    }
    $defaultLanguage = if ($pt) { 'pt-BR' } else { 'en' }
    $language = Read-Host ((T 'Description language: pt-BR, en or es (Enter = ' 'Idioma da descricao: pt-BR, en ou es (Enter = ') + $defaultLanguage + ')')
    if ($language -notin @('pt-BR', 'en', 'es')) { $language = $defaultLanguage }
    $config = [ordered]@{
        Helper = [ordered]@{ AllowedProjectPrefix = ($prefix.Trim('/') + '/') }
        GitLab = [ordered]@{ BaseUrl = $baseUrl.TrimEnd('/') }
        Team   = [ordered]@{ Name = ''; Language = $language; AllowLanguageChoice = $true; DefaultProductName = ''; Glossary = @(); Profiles = @() }
    }
    $config | ConvertTo-Json -Depth 10 | Set-Content -Path $localConfig -Encoding UTF8
    $pt = $language -like 'pt*'
    Write-Host ("  $localConfig " + (T 'created. See appsettings.Local.example.json for profiles and the glossary.' 'criado. Veja o appsettings.Local.example.json para perfis e glossario.')) -ForegroundColor Green
}

Write-Host ''
Write-Host (T '== MR Description Helper: setup ==' '== MR Description Helper: configuracao ==') -ForegroundColor Cyan
Write-Host (T 'Leave blank to keep the current value.' 'Deixe em branco para manter o valor atual.')
Write-Host ''

Set-Secret 'GitLab:Token' (Read-Secret (T 'Read-only GitLab token (glpat-...)' 'Token do GitLab somente leitura (glpat-...)'))

# By default the AI runs through Claude Code with your subscription: no API key needed
if (Get-Command claude -ErrorAction SilentlyContinue) {
    Write-Host (T '  Claude Code found: descriptions will use your subscription, at no extra cost.' '  Claude Code encontrado: as descricoes vao usar sua assinatura, sem custo extra.') -ForegroundColor Green
} else {
    Write-Host (T '  The "claude" command was not found on the PATH. Install Claude Code and use /login with your account.' '  Nao encontrei o comando "claude" no PATH. Instale o Claude Code e faca /login com sua conta.') -ForegroundColor Yellow
}

Write-Host ''
$useJira = Read-Host (T 'Set up Jira to use the issue as context? (y/N)' 'Configurar o Jira para usar o card como contexto? (s/N)')
if ($useJira -match '^[yYsS]') {
    Set-Secret 'Jira:BaseUrl' (Read-Host (T 'Jira URL (e.g. https://yourcompany.atlassian.net)' 'URL do Jira (ex.: https://suaempresa.atlassian.net)'))
    Set-Secret 'Jira:Email' (Read-Host (T 'Your Jira e-mail' 'Seu e-mail no Jira'))
    Set-Secret 'Jira:ApiToken' (Read-Secret (T 'Jira API token' 'API token do Jira'))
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
Write-Host (T 'Done. Paste this token in the extension options:' 'Pronto. Cole este token nas opcoes da extensao:') -ForegroundColor Cyan
Write-Host "  $localToken" -ForegroundColor Yellow
Write-Host ''
Write-Host (T 'To start the API:' 'Para iniciar a API:') -ForegroundColor Cyan
Write-Host '  dotnet run --project src\MrDescriptionHelper.Api'
