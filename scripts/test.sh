#!/usr/bin/env bash
# NEXUS - executa build + testes unitarios e, opcionalmente, testes de integracao contra a branch Neon de testes.
# Uso: scripts/test.sh [--integration | --all | --pipeline]
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

echo "[NEXUS] Build da solucao..."
dotnet build backend/NEXUS.slnx --nologo -v minimal

echo "[NEXUS] Testes unitarios..."
dotnet test backend/tests/Nexus.UnitTests/Nexus.UnitTests.csproj --no-build --nologo -v minimal

MODE="${1:-}"
if [ "$MODE" = "--integration" ] || [ "$MODE" = "--all" ] || [ "$MODE" = "--pipeline" ]; then
  if [ -z "${NEXUS_TEST_DATABASE_URL:-}" ]; then
    echo "[NEXUS] Aviso: NEXUS_TEST_DATABASE_URL nao definido; os testes de integracao serao ignorados." >&2
  elif [ "$MODE" = "--pipeline" ]; then
    echo "[NEXUS] Testes de integracao + pipeline demo completo (FFmpeg)..."
    NEXUS_TEST_RUN_PIPELINE=true dotnet test backend/tests/Nexus.IntegrationTests/Nexus.IntegrationTests.csproj --no-build --nologo -v minimal
  else
    echo "[NEXUS] Testes de integracao (Neon)..."
    dotnet test backend/tests/Nexus.IntegrationTests/Nexus.IntegrationTests.csproj --no-build --nologo -v minimal --filter 'FullyQualifiedName!~DemoPipelineIntegrationTests'
  fi
fi

echo "[NEXUS] Testes concluidos."
