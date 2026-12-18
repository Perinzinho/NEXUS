#Requires -Version 5.1
# NEXUS - enfileira uma producao de DEMONSTRACAO (IsDemo=true, custo real zero, sem chamadas externas)
# e acompanha o pipeline ate a publicacao simulada.
# Uso: scripts/demo.ps1 [-ApiBase http://localhost:5080] [-TopicHint "..."] [-TimeoutSeconds 300] [-NoWait]
# Credenciais: variaveis ADMIN_EMAIL / ADMIN_PASSWORD ou digitacao interativa (nunca ficam no script).
param(
    [string]$ApiBase = 'http://localhost:5080',
    [string]$TopicHint = 'Misterios da historia: demonstracao NEXUS',
    [int]$TimeoutSeconds = 300,
    [switch]$NoWait
)
$ErrorActionPreference = 'Stop'
$ApiBase = $ApiBase.TrimEnd('/')

function Read-Secret([string]$Prompt) {
    $sec = Read-Host $Prompt -AsSecureString
    $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec)
    try { return [Runtime.InteropServices.Marshal]::PtrToStringAuto($bstr) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
}

function Invoke-NexusJson([string]$Method, [string]$Path, [hashtable]$Body, [string]$Token) {
    $headers = @{}
    if ($Token) { $headers['Authorization'] = "Bearer $Token" }
    $requestParams = @{ Method = $Method; Uri = "$ApiBase$Path"; Headers = $headers; UseBasicParsing = $true }
    if ($null -ne $Body) {
        $json = $Body | ConvertTo-Json -Compress
        # UTF-8 explicito: Windows PowerShell 5.1 corrompe acentos em corpos JSON se usar string direta.
        $requestParams['ContentType'] = 'application/json; charset=utf-8'
        $requestParams['Body'] = [System.Text.Encoding]::UTF8.GetBytes($json)
    }
    return Invoke-RestMethod @requestParams
}

$email = $env:ADMIN_EMAIL
if (-not $email) { $email = Read-Host 'E-mail do administrador' }
$password = $env:ADMIN_PASSWORD
if (-not $password) { $password = Read-Secret 'Senha do administrador' }

try {
    $login = Invoke-NexusJson 'Post' '/api/auth/login' @{ email = $email; password = $password } ''
    $token = [string]$login.token
    if (-not $token) { throw 'Login nao retornou token.' }

    $key = 'demo-' + [Guid]::NewGuid().ToString('N')
    $created = Invoke-NexusJson 'Post' '/api/productions' @{ isDemo = $true; topicHint = $TopicHint; idempotencyKey = $key } $token
    $id = [string]$created.production.id
    $ref = [string]$created.production.referenceCode
    Write-Host "[NEXUS] Producao de demonstracao criada: $ref ($id)" -ForegroundColor Cyan

    if ($NoWait) {
        Write-Host "[NEXUS] Acompanhe em http://localhost:5173/producao (id $id)"
        return
    }

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    $status = 'Pending'
    $lastLine = ''
    do {
        Start-Sleep -Seconds 3
        $detail = Invoke-NexusJson 'Get' "/api/productions/$id" $null $token
        $p = $detail.production
        $status = [string]$p.status
        $line = '[NEXUS] {0} {1}% - {2}' -f $p.statusLabel, $p.progress, $status
        if ($line -ne $lastLine) { Write-Host $line; $lastLine = $line }
        if ($status -in @('Published', 'Failed', 'Cancelled')) { break }
    } while ((Get-Date) -lt $deadline)

    if ($status -eq 'Failed' -or $status -eq 'Cancelled') {
        throw "Producao demo terminou com status $status. Detalhes em http://localhost:5173/fila"
    }
    if ($status -ne 'Published') {
        throw "Tempo esgotado aguardando a publicacao simulada (status atual: $status)."
    }
    Write-Host '[NEXUS] Producao demo publicada nas 3 plataformas simuladas (YouTubeShorts, InstagramReels, TikTok).' -ForegroundColor Green
    Write-Host '[NEXUS] Abra o dashboard em http://localhost:5173 para ver o video, custos e logs.'
} catch {
    Write-Error $_.Exception.Message
    exit 1
}
