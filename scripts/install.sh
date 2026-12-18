#!/usr/bin/env bash
# NEXUS - instalacao de dependencias (backend .NET 10 + frontend Node + checagem de FFmpeg)
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

for cmd in dotnet node npm; do
  if ! command -v "$cmd" >/dev/null 2>&1; then
    echo "[NEXUS] Comando '$cmd' nao encontrado no PATH. Instale .NET SDK 10, Node.js 20+ e npm." >&2
    exit 1
  fi
done

echo "[NEXUS] Versoes:"
dotnet --version
node --version
npm --version

if command -v ffmpeg >/dev/null 2>&1; then
  echo "[NEXUS] FFmpeg encontrado no PATH."
else
  echo "[NEXUS] Aviso: FFmpeg nao encontrado no PATH. Defina FFMPEG_PATH e FFPROBE_PATH no .env.local ou instale o FFmpeg." >&2
fi

echo "[NEXUS] Restaurando backend (dotnet restore)..."
dotnet restore backend/NEXUS.slnx

if [ "${1:-}" != "--skip-frontend" ]; then
  echo "[NEXUS] Instalando dependencias do frontend (npm ci)..."
  (cd frontend && npm ci)
fi

if [ ! -f .env.local ]; then
  echo "[NEXUS] Aviso: .env.local nao encontrado. Copie .env.example para .env.local e preencha as variaveis do Neon." >&2
fi

echo "[NEXUS] Instalacao concluida."
