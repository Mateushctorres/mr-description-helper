# Configura os segredos da API local (user secrets do .NET).
# Os valores ficam no seu perfil do Windows, fora desta pasta e fora do Git.
# Rode de novo quando quiser trocar algum valor: deixe em branco para manter o atual.

$ErrorActionPreference = 'Stop'
$api = Join-Path $PSScriptRoot 'src\MrDescriptionHelper.Api'

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-Host 'O .NET SDK nao foi encontrado. Instale o .NET 8 SDK e rode este script de novo.' -ForegroundColor Red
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
    Write-Host "  $key salvo." -ForegroundColor Green
}

$existing = dotnet user-secrets list --project $api 2>$null

# Configuração do time (fora do Git): prefixo dos projetos, perfis de produto e glossário
$localConfig = Join-Path $api 'appsettings.Local.json'
if (Test-Path $localConfig) {
    Write-Host "  Usando a configuracao do time em $localConfig" -ForegroundColor Green
} else {
    Write-Host ''
    Write-Host 'Nao encontrei o appsettings.Local.json. Se o seu time tem um pronto, copie para' -ForegroundColor Yellow
    Write-Host "  $localConfig" -ForegroundColor Yellow
    Write-Host 'e rode este script de novo. Ou responda abaixo para criar um basico.' -ForegroundColor Yellow
    $baseUrl = Read-Host 'URL do GitLab (Enter = https://gitlab.com)'
    if ([string]::IsNullOrWhiteSpace($baseUrl)) { $baseUrl = 'https://gitlab.com' }
    $prefix = ''
    while ([string]::IsNullOrWhiteSpace($prefix)) {
        $prefix = Read-Host 'Grupo cujos projetos podem ser descritos (ex.: meu-grupo/meus-projetos)'
    }
    $config = [ordered]@{
        Helper = [ordered]@{ AllowedProjectPrefix = ($prefix.Trim('/') + '/') }
        GitLab = [ordered]@{ BaseUrl = $baseUrl.TrimEnd('/') }
        Team   = [ordered]@{ Name = ''; DefaultProductName = ''; Glossary = @(); Profiles = @() }
    }
    $config | ConvertTo-Json -Depth 10 | Set-Content -Path $localConfig -Encoding UTF8
    Write-Host "  $localConfig criado. Veja o appsettings.Local.example.json para perfis e glossario." -ForegroundColor Green
}

Write-Host ''
Write-Host '== MR Description Helper: configuracao ==' -ForegroundColor Cyan
Write-Host 'Deixe em branco para manter o valor atual.'
Write-Host ''

Set-Secret 'GitLab:Token' (Read-Secret 'Token do GitLab somente leitura (glpat-...)')

# Por padrão, a IA roda pelo Claude Code da sua assinatura: não precisa de chave de API
if (Get-Command claude -ErrorAction SilentlyContinue) {
    Write-Host '  Claude Code encontrado: as descricoes vao usar sua assinatura, sem custo extra.' -ForegroundColor Green
} else {
    Write-Host '  Nao encontrei o comando "claude" no PATH. Instale o Claude Code e faca /login com sua conta Pro.' -ForegroundColor Yellow
}

Write-Host ''
$useJira = Read-Host 'Configurar o Jira para usar o card como contexto? (s/N)'
if ($useJira -match '^[sS]') {
    Set-Secret 'Jira:BaseUrl' (Read-Host 'URL do Jira (ex.: https://suaempresa.atlassian.net)')
    Set-Secret 'Jira:Email' (Read-Host 'Seu e-mail no Jira')
    Set-Secret 'Jira:ApiToken' (Read-Secret 'API token do Jira')
}

# Token que a extensao usa para falar com a API local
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
Write-Host 'Pronto. Cole este token nas opcoes da extensao:' -ForegroundColor Cyan
Write-Host "  $localToken" -ForegroundColor Yellow
Write-Host ''
Write-Host 'Para iniciar a API:' -ForegroundColor Cyan
Write-Host '  dotnet run --project src\MrDescriptionHelper.Api'
