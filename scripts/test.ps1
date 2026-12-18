#Requires -Version 5.1
# NEXUS - executa build + testes unitarios e, opcionalmente, testes de integracao contra a branch Neon de testes.
# Os testes de integracao so rodam se NEXUS_TEST_DATABASE_URL (e NEXUS_TEST_DATABASE_URL_UNPOOLED) estiverem definidos.
param(
    [switch]$Integration,
    [switch]$All,
    [switch]$Pipeline
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    Write-Host '[NEXUS] Build da solucao...' -ForegroundColor Cyan
    dotnet build backend/NEXUS.slnx --nologo -v minimal
    if ($LASTEXITCODE -ne 0) { throw 'Falha no build do backend.' }

    Write-Host '[NEXUS] Testes unitarios...' -ForegroundColor Cyan
    dotnet test backend/tests/Nexus.UnitTests/Nexus.UnitTests.csproj --no-build --nologo -v minimal
    if ($LASTEXITCODE -ne 0) { throw 'Falha nos testes unitarios.' }

    if ($Integration -or $All -or $Pipeline) {
        if (-not $env:NEXUS_TEST_DATABASE_URL) {
            Write-Warning 'NEXUS_TEST_DATABASE_URL nao definido: os testes de integracao serao ignorados. Use uma branch Neon dedicada de testes.'
        } else {
            if ($Pipeline) {
                Write-Host '[NEXUS] Testes de integracao + pipeline demo completo (FFmpeg)...' -ForegroundColor Cyan
                $env:NEXUS_TEST_RUN_PIPELINE = 'true'
                dotnet test backend/tests/Nexus.IntegrationTests/Nexus.IntegrationTests.csproj --no-build --nologo -v minimal
            } else {
                Write-Host '[NEXUS] Testes de integracao (Neon)...' -ForegroundColor Cyan
                dotnet test backend/tests/Nexus.IntegrationTests/Nexus.IntegrationTests.csproj --no-build --nologo -v minimal --filter 'FullyQualifiedName!~DemoPipelineIntegrationTests'
            }
            if ($LASTEXITCODE -ne 0) { throw 'Falha nos testes de integracao.' }
        }
    }
    Write-Host '[NEXUS] Testes concluidos.' -ForegroundColor Green
} finally {
    Pop-Location
}
