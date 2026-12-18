#Requires -Version 5.1
# NEXUS - instalacao de dependencias (backend .NET 10 + frontend Node + checagem de FFmpeg)
param([switch]$SkipFrontend)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    foreach ($cmd in @('dotnet', 'node', 'npm')) {
        if (-not (Get-Command $cmd -ErrorAction SilentlyContinue)) {
            throw "Comando '$cmd' nao encontrado no PATH. Instale .NET SDK 10, Node.js 20+ e npm."
        }
    }
    Write-Host '[NEXUS] Versoes:' -ForegroundColor Cyan
    dotnet --version
    node --version
    & npm.cmd --version

    if (Get-Command ffmpeg -ErrorAction SilentlyContinue) {
        Write-Host '[NEXUS] FFmpeg encontrado no PATH.' -ForegroundColor Green
    } else {
        Write-Warning 'FFmpeg nao encontrado no PATH. Defina FFMPEG_PATH e FFPROBE_PATH no .env.local ou instale o FFmpeg.'
    }

    Write-Host '[NEXUS] Restaurando backend (dotnet restore)...' -ForegroundColor Cyan
    dotnet restore backend/NEXUS.slnx
    if ($LASTEXITCODE -ne 0) { throw 'Falha ao restaurar o backend.' }

    if (-not $SkipFrontend) {
        Write-Host '[NEXUS] Instalando dependencias do frontend (npm ci)...' -ForegroundColor Cyan
        Push-Location frontend
        try { & npm.cmd ci } finally { Pop-Location }
        if ($LASTEXITCODE -ne 0) { throw 'Falha ao instalar dependencias do frontend.' }
    }

    if (-not (Test-Path (Join-Path $root '.env.local'))) {
        Write-Warning 'Arquivo .env.local nao encontrado. Copie .env.example para .env.local e preencha as variaveis do Neon.'
    }
    Write-Host '[NEXUS] Instalacao concluida.' -ForegroundColor Green
} finally {
    Pop-Location
}
