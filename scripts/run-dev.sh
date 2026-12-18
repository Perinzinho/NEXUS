#!/usr/bin/env bash
# NEXUS - inicia a API (http://localhost:5080) e o dashboard Vite (http://localhost:5173) em modo desenvolvimento.
# Ctrl+C encerra os dois processos.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
if [ ! -f "$ROOT/.env.local" ]; then
  echo "[NEXUS] Arquivo .env.local nao encontrado. Copie .env.example para .env.local e configure o Neon." >&2
  exit 1
fi

API_PID=""
cleanup() {
  if [ -n "$API_PID" ] && kill -0 "$API_PID" 2>/dev/null; then
    kill "$API_PID" 2>/dev/null || true
    wait "$API_PID" 2>/dev/null || true
  fi
}
trap cleanup EXIT INT TERM

echo "[NEXUS] Iniciando API em http://localhost:5080 ..."
(cd "$ROOT/backend" && ASPNETCORE_ENVIRONMENT=Development exec dotnet run --project src/Nexus.Api -c Debug --no-launch-profile --urls http://localhost:5080) &
API_PID=$!

READY=0
for _ in $(seq 1 90); do
  if ! kill -0 "$API_PID" 2>/dev/null; then
    echo "[NEXUS] A API encerrou antes de ficar pronta. Verifique portas, .env.local e as variaveis do Neon." >&2
    exit 1
  fi
  if curl -fsS --max-time 2 http://localhost:5080/api/health/live >/dev/null 2>&1; then
    READY=1
    break
  fi
  sleep 0.5
done
if [ "$READY" != "1" ]; then
  echo "[NEXUS] Aviso: a API nao respondeu em 45s; o Vite vai iniciar mesmo assim." >&2
fi

echo "[NEXUS] Dashboard: http://localhost:5173  (Ctrl+C encerra API e frontend)"
cd "$ROOT/frontend"
npm run dev
