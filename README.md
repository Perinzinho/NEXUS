# NEXUS — fábrica de vídeos curtos operada por IA

O NEXUS é uma aplicação completa para produzir, controlar e publicar vídeos curtos (YouTube Shorts, Instagram Reels e TikTok) com agentes de IA. O backend em **ASP.NET Core (.NET 10)** executa o pipeline de ponta a ponta — pesquisa, roteiro, storyboard, narração TTS, imagens, renderização com FFmpeg, controle de qualidade, publicação e analytics — e o dashboard em **React + TypeScript + Vite** opera tudo em português.

O banco de dados é **exclusivamente Neon PostgreSQL** (branch por ambiente, conexão pooled para a aplicação e direta para migrações). Não há SQLite/InMemory/Supabase nem fallback local.

> **Status:** aplicação funcional e validada em modo demonstração, com build do frontend, testes unitários, testes de integração reais contra uma branch Neon de testes e pipeline completo de vídeo (FFmpeg). Integrações reais de IA e publicação dependem de credenciais e aprovações externas. O build Docker não pôde ser executado neste ambiente (sem daemon). Veja **Limitações** no fim.

---

## 1. O que está pronto

- **14 páginas** no dashboard (dark/tech com acento verde), todas alimentadas pela API:
  - Dashboard, Produção (lista + detalhe com etapas, roteiro, cenas, vídeo, publicações, custos e logs), Fila (ativa/falhas/publicadas recentemente/canceladas), Biblioteca de vídeos (player/download), Pesquisas e pautas, Roteiros (editor + histórico de versões), Storyboards, Agentes de IA (configuração + execuções), Canais e redes sociais (contas/OAuth), Calendário de publicações, Analytics (métricas reais), Financeiro (custos + receitas), Configurações (parâmetros, integrações, segurança) e Logs e monitoramento.
- **Pipeline completo**: `Pending → Researching → ScriptGeneration → Storyboarding → AudioGeneration → VisualGeneration → Rendering → QualityCheck → ReadyToPublish → Publishing → Published`, com `Failed`/`Cancelled`, retentativas limitadas, timeout, cancelamento, recuperação de execuções órfãs, concorrência via `FOR UPDATE SKIP LOCKED` e limite diário de produções.
- **Pesquisa com fontes verificáveis** (Wikipédia sem chave; Tavily/Brave opcionais), classificação de fatos/hipóteses/lendas/especulações e registro de fontes/confiabilidade.
- **Roteiro + storyboard + TTS + imagens + FFmpeg** com legendas, zoom/pan, música gerada e QC (integridade, duração, resolução, áudio, legendas, direitos, duplicidade, consistência).
- **Publicação** com contas OAuth oficiais (YouTube Data API v3, Instagram API, TikTok Content Posting API), idempotência, backoff exponencial, histórico de tentativas e bloqueio de vídeo reprovado no QC.
- **Analytics** somente com métricas reais coletadas pelas APIs; recomendações; **Financeiro** com custos estimados por provedor e receitas.
- **Segurança**: JWT de administrador, PBKDF2-SHA256, tokens OAuth cifrados (AES-256-GCM), CORS restrito, segredos só no backend, `.env` fora do versionamento.
- **Modo demonstração** integral: arquivos locais, provedores demo, títulos `[DEMO]`, URLs `demo.nexus.local`, custo real zero e analytics sem dados fabricados.
- **Entregáveis**: migração EF Core, seed idempotente, Dockerfiles (API e web), `docker-compose.yml` sem serviço de banco, scripts de instalação/execução/teste/demo, documentação e testes.

## 2. Stack

| Camada | Tecnologia |
|---|---|
| Backend | C# / ASP.NET Core .NET 10, EF Core 10 + Npgsql, JWT Bearer, Swashbuckle (dev), BackgroundServices |
| Banco | Neon PostgreSQL (pooled + direto), migrações EF Core |
| Mídia | FFmpeg/FFprobe, SkiaSharp (imagens procedurais demo) |
| Frontend | React 18, TypeScript, Vite 6, React Router 6, TanStack Query 5, Recharts, Lucide |
| Deploy | Docker multi-stage (API + nginx), Docker Compose (sem banco) |

## 3. Estrutura do repositório

```
NEXUS/
├─ backend/
│  ├─ NEXUS.slnx
│  ├─ Directory.Build.props
│  ├─ Dockerfile / .dockerignore
│  ├─ src/
│  │  ├─ Nexus.Domain/          # entidades, enums, regras
│  │  ├─ Nexus.Application/     # agentes, pipeline, QC, publicação, analytics, settings
│  │  ├─ Nexus.Infrastructure/  # EF/Npgsql, Neon, provedores, FFmpeg, segurança, workers
│  │  └─ Nexus.Api/             # controllers, contratos, JWT, CORS, health, Swagger
│  └─ tests/
│     ├─ Nexus.UnitTests/       # lógica pura (240 testes)
│     └─ Nexus.IntegrationTests/# API + Neon de testes (15 testes + pipeline opt-in)
├─ frontend/                    # React + TS + Vite (14 páginas + Login)
│  ├─ Dockerfile / nginx.conf
├─ docs/                        # arquitetura, Neon, deploy, credenciais, checklist
├─ scripts/                     # install, run-dev, demo, test (PowerShell + bash)
├─ n8n/                         # exemplo opcional de automação externa
├─ docker-compose.yml           # API + web (sem banco)
├─ .env.example
└─ README.md
```

## 4. Início rápido (desenvolvimento)

### 4.1 Pré-requisitos

- .NET SDK 10
- Node.js 20+ e npm
- FFmpeg/FFprobe (no `PATH` ou via `FFMPEG_PATH`/`FFPROBE_PATH`)
- Conta Neon com uma branch de produção e (recomendado) uma branch de testes

### 4.2 Configurar o Neon

1. No console da Neon, copie a connection string **pooled** (`-pooler`) e a **direta** da branch de produção.
2. Crie `.env.local` a partir de `.env.example` e preencha:
   - `DATABASE_URL`, `DATABASE_URL_UNPOOLED`
   - `JWT_SECRET`, `TOKEN_ENCRYPTION_KEY`
   - `ADMIN_EMAIL`, `ADMIN_PASSWORD`
   - `FRONTEND_URL=http://localhost:5173`, `PUBLIC_API_BASE_URL=http://localhost:5080`
3. Detalhes, branch de testes e solução de problemas: [`docs/NEON_SETUP.md`](docs/NEON_SETUP.md).

Na primeira subida a API aplica a migração `20261218010011_InitialCreate` e semeia admin, 9 agentes, configurações, canal padrão e agenda demo inativa (idempotente).

### 4.3 Instalar e rodar

Windows (PowerShell):

```powershell
.\scripts\install.ps1
.\scripts\run-dev.ps1
```

Linux/macOS:

```bash
chmod +x scripts/*.sh
./scripts/install.sh
./scripts/run-dev.sh
```

Manual:

```powershell
dotnet restore backend/NEXUS.slnx
cd frontend; npm ci; cd ..

# terminal 1 — API
cd backend
$env:ASPNETCORE_ENVIRONMENT='Development'
dotnet run --project src/Nexus.Api --no-launch-profile --urls http://localhost:5080

# terminal 2 — dashboard
cd frontend
npm run dev
```

- Dashboard: <http://localhost:5173>
- API: <http://localhost:5080> (Swagger em <http://localhost:5080/swagger> em Development)
- Login: use `ADMIN_EMAIL`/`ADMIN_PASSWORD` do `.env.local`. Troque a senha em **Configurações → Segurança e senha**.

### 4.4 Rodar uma demonstração (sem custo)

Pelo dashboard: **Produção → Demonstração [DEMO]**.

Ou pela linha de comando:

```powershell
.\scripts\demo.ps1
```

```bash
./scripts/demo.sh
```

O script autentica na API, enfileira uma produção `IsDemo=true` e acompanha até a publicação simulada nas 3 plataformas. Nada é enviado a serviços externos e o custo real é zero.

## 5. Testes

```powershell
# unitários
dotnet test backend/tests/Nexus.UnitTests/Nexus.UnitTests.csproj --nologo -v minimal

# integração (exige NEXUS_TEST_DATABASE_URL / NEXUS_TEST_DATABASE_URL_UNPOOLED de uma branch Neon de testes)
dotnet test backend/tests/Nexus.IntegrationTests/Nexus.IntegrationTests.csproj --nologo -v minimal --filter "FullyQualifiedName!~DemoPipelineIntegrationTests"

# pipeline demo completo com FFmpeg (opt-in, ~3,5 min)
$env:NEXUS_TEST_RUN_PIPELINE='true'
dotnet test backend/tests/Nexus.IntegrationTests/Nexus.IntegrationTests.csproj --nologo -v minimal --filter "FullyQualifiedName~DemoPipelineIntegrationTests"
```

Sem as variáveis de teste, os testes de integração são **ignorados** (skip) — nunca aprovados por omissão. A fixture recusa rodar se a URL de teste apontar para o mesmo endpoint do `DATABASE_URL` de desenvolvimento.

**Resultados observados neste repositório:**
- Unitários: **240 aprovados, 0 falhas**.
- Integração (branch Neon `test`): **15 aprovados, 0 falhas**.
- Pipeline demo completo: **aprovado** (202,9 s na primeira execução; 236,6 s na execução final com a API de desenvolvimento ativa), produção `Published`, vídeo MP4 vertical gerado, 3 publicações demo `Published`.
- Frontend: `npm run build` concluiu (2061 módulos).
- UI headless: 14 rotas/páginas exercitadas sem falhas de interação.

## 6. Modo demonstração x modo real

| | Demonstração (`IsDemo=true`) | Real |
|---|---|---|
| Pesquisa/roteiro | provedores demo locais | LLM configurado (OpenAI/Anthropic/Ollama) |
| Voz | WAV sintetizado | OpenAI TTS / ElevenLabs |
| Imagens | procedurais (SkiaSharp) | OpenAI / Stability |
| Publicação | 3 publicações simuladas (`demo.nexus.local`) | APIs oficiais com contas OAuth conectadas |
| Custos | registrados com `IsDemo=true`, valor real zero | custos estimados por preço configurado |
| Analytics | nenhum dado fabricado | métricas reais coletadas |

Produções reais exigem orçamento disponível, sistema não pausado, canal configurado e (para publicar) contas conectadas. Vídeo reprovado no QC nunca é publicado.

## 7. Implantação

Com Docker (API + nginx, **sem** serviço de banco):

```powershell
Copy-Item .env.example .env
# edite .env (Neon, JWT_SECRET, TOKEN_ENCRYPTION_KEY, admin, URLs públicas)
docker compose build
docker compose up -d
```

- Dashboard: `http://localhost:5173`
- API: `http://localhost:5080`
- Volume persistente: `nexus_storage` → `/app/storage`
- Em produção, coloque HTTPS/proxy reverso na frente do serviço `web` e ajuste `FRONTEND_URL`/`PUBLIC_API_BASE_URL`.

Guia completo: [`docs/DEPLOYMENT.md`](docs/DEPLOYMENT.md). Checklist: [`docs/CHECKLIST.md`](docs/CHECKLIST.md).

## 8. Configuração e credenciais

Todas as variáveis estão documentadas em [`.env.example`](.env.example) e em [`docs/CREDENTIALS.md`](docs/CREDENTIALS.md), incluindo:

- Neon (`DATABASE_URL`, `DATABASE_URL_UNPOOLED`, `DATABASE_MAX_POOL_SIZE`)
- Segurança (`JWT_SECRET`, `TOKEN_ENCRYPTION_KEY`, admin)
- LLM/TTS/imagem/busca (OpenAI, Anthropic, Ollama, ElevenLabs, Stability, Tavily, Brave, Wikipédia)
- Publicação (YouTube, Instagram, TikTok) e requisitos de aprovação
- Workers, FFmpeg, storage e URLs públicas

**Nunca** faça commit de `.env`/`.env.local` nem imprima URLs do Neon, chaves ou senhas. O `/api/config/status` informa apenas se cada integração está configurada e o que falta.

## 9. Documentação

- [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) — camadas, entidades, pipeline, workers, segurança, frontend e testes.
- [`docs/NEON_SETUP.md`](docs/NEON_SETUP.md) — projeto/branches, conexões pooled/diretas, migrações, branch de testes e troubleshooting.
- [`docs/DEPLOYMENT.md`](docs/DEPLOYMENT.md) — Docker Compose, deploy sem Docker, migrações, escala e verificação.
- [`docs/CREDENTIALS.md`](docs/CREDENTIALS.md) — cada credencial, onde obter e aprovações externas.
- [`docs/CHECKLIST.md`](docs/CHECKLIST.md) — checklist de instalação, testes e produção.
- [`n8n/README.md`](n8n/README.md) — automação externa opcional (exemplo).

## 10. Limitações e pendências

- **Docker não validado**: os Dockerfiles e o Compose foram entregues, mas não foram buildados/executados aqui (sem daemon Docker). Valide `docker compose build` no seu host.
- **Integrações reais não exercitadas**: sem credenciais externas, não houve chamadas reais a LLM/TTS/imagem/busca nem OAuth/publicação no YouTube/Instagram/TikTok. O modo demo foi validado ponta a ponta.
- **Aprovações externas necessárias**: Google Cloud/YouTube Data API (verificação para uso público), Meta/Instagram (App Review, conta profissional, URL pública HTTPS do vídeo) e TikTok (auditoria e redirect URI verificada). Veja `docs/CREDENTIALS.md`.
- **Storage local**: o armazenamento de mídia é em disco. Para múltiplas réplicas, use volume compartilhado ou evolua para storage de objetos.
- **Branch Neon de testes**: a branch `test` (`br-damp-pond-b6wvayfp`) foi criada para os testes de integração e pode ser excluída quando não for mais necessária (console da Neon ou `neon branches delete test`).
- **Sem licença definida** neste repositório.

---

NEXUS — pesquisa, roteiro, voz, imagem, vídeo, qualidade, publicação e análise em um único fluxo, com demonstração segura e produção sob controle.
