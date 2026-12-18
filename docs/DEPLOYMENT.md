# Implantação do NEXUS

O NEXUS tem dois processos de aplicação (API + dashboard) e **nenhum serviço de banco**: o banco é uma branch Neon PostgreSQL externa. O FFmpeg/FFprobe precisa existir no host (ou na imagem Docker, que já os instala).

## 1. Requisitos

- .NET SDK 10 (para build local) **ou** Docker com acesso ao Docker Hub/MCR.
- Node.js 20+ e npm (para build local do frontend).
- FFmpeg/FFprobe (Docker: já incluídos; host: instale e/ou defina `FFMPEG_PATH`/`FFPROBE_PATH`).
- Projeto/branch Neon com as duas URLs (`DATABASE_URL` pooled e `DATABASE_URL_UNPOOLED` direta).
- Segredos fortes: `JWT_SECRET` (≥32), `TOKEN_ENCRYPTION_KEY` (≥16, ideal 32+), senha do admin.

## 2. Variáveis de produção

Copie `.env.example` para `.env` e ajuste:

```ini
ASPNETCORE_ENVIRONMENT=Production
DATABASE_URL=postgresql://...-pooler.../neondb?sslmode=require
DATABASE_URL_UNPOOLED=postgresql://.../neondb?sslmode=require
JWT_SECRET=<aleatorio-32+>
TOKEN_ENCRYPTION_KEY=<aleatorio-32+>
ADMIN_EMAIL=admin@seudominio.com
ADMIN_PASSWORD=<senha-forte-inicial>
FRONTEND_URL=https://nexus.seudominio.com
PUBLIC_API_BASE_URL=https://nexus.seudominio.com
STORAGE_ROOT=/app/storage
WORKERS_ENABLED=true
```

Observações:
- `FRONTEND_URL` e `PUBLIC_API_BASE_URL` devem ser as URLs públicas reais (HTTPS) usadas pelos navegadores e pelos callbacks OAuth.
- Para Instagram, configure também `PUBLIC_VIDEO_URL_TEMPLATE` apontando para uma URL pública HTTPS do arquivo de vídeo (CDN/bucket/proxy). O storage local não é público.
- Não versione `.env`. Em produção, prefira segredos do provedor (Docker secrets/Vault/SSM).
- `SKIP_MIGRATIONS` deve ficar `false` no primeiro deploy. Para migrações em etapa separada, veja a seção 5.

## 3. Docker Compose (API + web, sem banco)

O `docker-compose.yml` sobe:

| Serviço | Imagem | Porta local | Função |
|---|---|---|---|
| `api` | `nexus-api:local` (build `backend/`) | `127.0.0.1:5080 → 8080` | API, workers, FFmpeg, volume `nexus_storage:/app/storage`. |
| `web` | `nexus-web:local` (build `frontend/`) | `127.0.0.1:5173 → 80` | nginx servindo o SPA e fazendo proxy de `/api` para `api:8080`. |

```powershell
Copy-Item .env.example .env
# edite .env com Neon + segredos
docker compose build
docker compose up -d
docker compose ps
docker compose logs -f api
```

Acesse `http://localhost:5173` (dashboard) e `http://localhost:5080/api/health` (API). A API só é publicada em `127.0.0.1`; para expor publicamente, coloque um proxy reverso com TLS na frente do serviço `web` (ou mude o mapeamento conscientemente).

> **Importante:** o build das imagens Docker **não foi executado** no ambiente onde o projeto foi gerado (não havia daemon Docker). O Compose e os Dockerfiles foram escritos para .NET 10/Node 22/nginx 1.27, mas valide `docker compose build` no seu host antes de usar em produção.

### Detalhes da imagem da API

- Build multi-stage: SDK 10 compila/publica `Nexus.Api`; runtime `aspnet:10.0`.
- Instala `ffmpeg`, `fonts-dejavu-core`, `fontconfig`, `curl`; define `FFMPEG_PATH=/usr/bin/ffmpeg`, `FFPROBE_PATH=/usr/bin/ffprobe` e `SUBTITLE_FONT="DejaVu Sans"`.
- Executa como usuário sem privilégios (`$APP_UID`) e expõe `8080`.
- `HEALTHCHECK` em `/api/health/live`.
- `STORAGE_ROOT=/app/storage` com volume nomeado; sem esse volume, os vídeos/imagens se perdem ao recriar o container.

### nginx do dashboard

- SPA com fallback para `index.html`.
- Cache longo para `/assets/` (nomes com hash do Vite).
- Proxy de `/api/` para `http://api:8080` com timeouts de até 900s e `client_max_body_size 200m`.
- Healthcheck HTTP na raiz.

## 4. Deploy sem Docker

Backend:

```powershell
dotnet publish backend/src/Nexus.Api/Nexus.Api.csproj -c Release -o ./publish
$env:ASPNETCORE_ENVIRONMENT='Production'
$env:ASPNETCORE_URLS='http://0.0.0.0:5080'
# Defina as variáveis de .env no ambiente/serviço (ou mantenha .env ao lado do processo)
dotnet ./publish/Nexus.Api.dll
```

Frontend:

```powershell
cd frontend
npm ci
npm run build
# publique frontend/dist em um servidor estático e faça proxy de /api para a API
```

- Em produção, mantenha o Swagger desabilitado (padrão fora de Development).
- Use HTTPS e um proxy reverso (Caddy/Nginx/Traefik) para o dashboard e para `/api`.
- O processo da API precisa de FFmpeg/FFprobe e de uma pasta de storage gravável e persistente.
- Em Windows, defina `SUBTITLE_FONT=Arial` (ou outra fonte instalada); no Linux, uma fonte disponível (ex.: `DejaVu Sans`).

## 5. Migrações e atualizações

Fluxo padrão (recomendado para simplicidade): a API aplica migrações na inicialização (`SKIP_MIGRATIONS=false`). Faça deploy de uma instância por vez e acompanhe `docker compose logs -f api`.

Fluxo com migração separada (zero surpresa):

1. Faça backup/branch de segurança na Neon.
2. Rode a migração com a URL direta:

```powershell
$env:DATABASE_URL_UNPOOLED='<url direta>'
dotnet ef database update --project backend/src/Nexus.Infrastructure --startup-project backend/src/Nexus.Api
```

3. Suba a aplicação com `SKIP_MIGRATIONS=true`.

Nunca use a URL pooled para DDL e nunca aponte migrações/testes para uma branch errada.

## 6. Escala, workers e storage

- Os workers rodam **dentro** do processo da API. Várias réplicas podem coexistir: a reivindicação de produções usa `FOR UPDATE SKIP LOCKED` no banco, evitando processamento duplicado.
- Porém, o `IStorageService` é **local**: com múltiplas réplicas, use um volume compartilhado (NFS/EFS) ou evolua para um storage de objetos. Para uma única instância, o volume Docker é suficiente.
- `WORKER_CONCURRENCY` controla quantas produções cada instância processa em paralelo; ajuste junto com `DATABASE_MAX_POOL_SIZE` para não esgotar conexões da Neon.
- Renderização é intensiva em CPU/RAM. Dimensione o host (FFmpeg + SkiaSharp) e limite a concorrência.
- Publicação real exige rede de saída para Google/Meta/TikTok e, no Instagram, uma URL pública HTTPS do vídeo.

## 7. Segurança operacional

- Termine TLS no proxy reverso; redirecione HTTP → HTTPS.
- Restrinja o painel por rede/VPN ou adicione autenticação no proxy, se aplicável.
- Troque a senha inicial do administrador no primeiro login (Configurações → Segurança e senha).
- Não exponha `/api/config/status` sem autenticação? Ele é público por design e **não** revela segredos (apenas status). Ainda assim, limite o acesso ao dashboard.
- Rotacione `JWT_SECRET` (invalida sessões), `TOKEN_ENCRYPTION_KEY` (exige reconectar contas, pois os tokens antigos não serão decifráveis) e credenciais Neon periodicamente.
- Mantenha `WORKERS_ENABLED=false` em ambientes de teste/homologação que não devem consumir APIs pagas.
- Monitore orçamento diário/mensal e a pausa automática (`/api/settings/pause`).

## 8. Verificação pós-deploy

```powershell
# API viva e banco/storage saudáveis
Invoke-RestMethod http://localhost:5080/api/health | ConvertTo-Json -Depth 6

# Login e criação de uma produção demo (sem custo)
$login = Invoke-RestMethod -Method Post http://localhost:5080/api/auth/login `
  -ContentType 'application/json' -Body (@{ email='admin@seudominio.com'; password='<senha>' } | ConvertTo-Json)
$headers = @{ Authorization = "Bearer $($login.token)" }
Invoke-RestMethod -Method Post http://localhost:5080/api/productions -Headers $headers `
  -ContentType 'application/json' -Body (@{ isDemo=$true; topicHint='Teste pos-deploy' } | ConvertTo-Json)
```

Acompanhe em **Produção** ou **Fila** até `Published`; confira o vídeo em **Biblioteca de vídeos**, os custos demo (zero real) em **Financeiro** e os logs em **Logs e monitoramento**.

Checklist completo: `docs/CHECKLIST.md`.
