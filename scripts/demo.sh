#!/usr/bin/env bash
# NEXUS - enfileira uma producao de DEMONSTRACAO (IsDemo=true, custo real zero, sem chamadas externas)
# e acompanha o pipeline ate a publicacao simulada.
# Uso: scripts/demo.sh   (variaveis: API_BASE, TOPIC_HINT, TIMEOUT_SECONDS, NO_WAIT=1, ADMIN_EMAIL, ADMIN_PASSWORD)
set -euo pipefail

API_BASE="${API_BASE:-http://localhost:5080}"
API_BASE="${API_BASE%/}"
TOPIC_HINT="${TOPIC_HINT:-Misterios da historia: demonstracao NEXUS}"
TIMEOUT_SECONDS="${TIMEOUT_SECONDS:-300}"
NO_WAIT="${NO_WAIT:-0}"

EMAIL="${ADMIN_EMAIL:-}"
PASSWORD="${ADMIN_PASSWORD:-}"
if [ -z "$EMAIL" ]; then read -r -p "E-mail do administrador: " EMAIL; fi
if [ -z "$PASSWORD" ]; then read -r -s -p "Senha do administrador: " PASSWORD; echo; fi

if ! command -v node >/dev/null 2>&1; then
  echo "[NEXUS] Node.js e necessario para este script (leitura/escrita de JSON)." >&2
  exit 1
fi

TMP_DIR="$(mktemp -d)"
cleanup() { rm -rf "$TMP_DIR"; }
trap cleanup EXIT

node -e 'process.stdout.write(JSON.stringify({email:process.argv[1],password:process.argv[2]}))' "$EMAIL" "$PASSWORD" > "$TMP_DIR/login.json"
unset PASSWORD

curl -fsS -X POST "$API_BASE/api/auth/login" \
  -H 'Content-Type: application/json; charset=utf-8' \
  --data-binary @"$TMP_DIR/login.json" -o "$TMP_DIR/login-resp.json"

TOKEN="$(node -e 'const fs=require("fs");console.log(JSON.parse(fs.readFileSync(process.argv[1],"utf8")).token)' "$TMP_DIR/login-resp.json")"
KEY="demo-$(node -e 'console.log(require("crypto").randomUUID().replace(/-/g,""))')"

node -e 'process.stdout.write(JSON.stringify({isDemo:true,topicHint:process.argv[1],idempotencyKey:process.argv[2]}))' "$TOPIC_HINT" "$KEY" > "$TMP_DIR/prod.json"

curl -fsS -X POST "$API_BASE/api/productions" \
  -H 'Content-Type: application/json; charset=utf-8' \
  -H "Authorization: Bearer $TOKEN" \
  --data-binary @"$TMP_DIR/prod.json" -o "$TMP_DIR/prod-resp.json"

ID="$(node -e 'const fs=require("fs");console.log(JSON.parse(fs.readFileSync(process.argv[1],"utf8")).production.id)' "$TMP_DIR/prod-resp.json")"
REF="$(node -e 'const fs=require("fs");console.log(JSON.parse(fs.readFileSync(process.argv[1],"utf8")).production.referenceCode)' "$TMP_DIR/prod-resp.json")"
echo "[NEXUS] Producao de demonstracao criada: $REF ($ID)"

if [ "$NO_WAIT" = "1" ]; then
  echo "[NEXUS] Acompanhe em http://localhost:5173/producao (id $ID)"
  exit 0
fi

STATUS="Pending"
DEADLINE=$(( $(date +%s) + TIMEOUT_SECONDS ))
while [ "$(date +%s)" -lt "$DEADLINE" ]; do
  sleep 3
  curl -fsS "$API_BASE/api/productions/$ID" -H "Authorization: Bearer $TOKEN" -o "$TMP_DIR/detail.json"
  read -r STATUS PROGRESS LABEL < <(node -e 'const fs=require("fs");const p=JSON.parse(fs.readFileSync(process.argv[1],"utf8")).production;console.log([p.status,p.progress,String(p.statusLabel||"").replace(/\s+/g,"_")].join(" "))' "$TMP_DIR/detail.json")
  echo "[NEXUS] $STATUS ${PROGRESS}% ($LABEL)"
  case "$STATUS" in Published|Failed|Cancelled) break;; esac
done

if [ "$STATUS" = "Failed" ] || [ "$STATUS" = "Cancelled" ]; then
  echo "[NEXUS] Producao demo terminou com status $STATUS. Detalhes em http://localhost:5173/fila" >&2
  exit 1
fi
if [ "$STATUS" != "Published" ]; then
  echo "[NEXUS] Tempo esgotado aguardando a publicacao simulada (status atual: $STATUS)." >&2
  exit 1
fi

echo "[NEXUS] Producao demo publicada nas 3 plataformas simuladas (YouTubeShorts, InstagramReels, TikTok)."
echo "[NEXUS] Abra o dashboard em http://localhost:5173 para ver o video, custos e logs."
