#Requires -Version 5.1
# NEXUS - inicia a API (http://localhost:5080) e o dashboard Vite (http://localhost:5173) em modo desenvolvimento.
# Ctrl+C encerra os dois processos.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$backend = Join-Path $root 'backend'
$frontend = Join-Path $root 'frontend'

if (-not (Test-Path (Join-Path $root '.env.local'))) {
    throw 'Arquivo .env.local nao encontrado. Copie .env.example para .env.local e configure o Neon.'
}

$oldEnv = $env:ASPNETCORE_ENVIRONMENT
$env:ASPNETCORE_ENVIRONMENT = 'Development'
Write-Host '[NEXUS] Iniciando API em http://localhost:5080 ...' -ForegroundColor Cyan
$api = Start-Process -FilePath 'dotnet' `
    -ArgumentList @('run', '--project', 'src/Nexus.Api', '-c', 'Debug', '--no-launch-profile', '--urls', 'http://localhost:5080') `
    -WorkingDirectory $backend -PassThru -NoNewWindow

try {
    $ready = $false
    for ($i = 0; $i -lt 180; $i++) {
        Start-Sleep -Milliseconds 500
        if ($api.HasExited) {
            throw "A API encerrou antes de ficar pronta (codigo $($api.ExitCode)). Verifique portas, .env.local e as variaveis do Neon."
        }
        try {
            $r = Invoke-WebRequest -Uri 'http://localhost:5080/api/health/live' -UseBasicParsing -TimeoutSec 2
            if ($r.StatusCode -eq 200) { $ready = $true; break }
        } catch { }
    }
    if (-not $ready) { Write-Warning 'A API nao respondeu em 90s; o Vite vai iniciar mesmo assim.' }

    Write-Host '[NEXUS] Dashboard: http://localhost:5173  (Ctrl+C encerra API e frontend)' -ForegroundColor Green
    Push-Location $frontend
    try { & npm.cmd run dev } finally { Pop-Location }
} finally {
    if ($api -and -not $api.HasExited) {
        & taskkill /PID $api.Id /T /F | Out-Null
    }
    if ($null -eq $oldEnv) { Remove-Item Env:ASPNETCORE_ENVIRONMENT -ErrorAction SilentlyContinue }
    else { $env:ASPNETCORE_ENVIRONMENT = $oldEnv }
}
