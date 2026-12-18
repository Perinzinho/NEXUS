# Arquitetura do NEXUS

O NEXUS é uma fábrica de vídeos curtos operada por agentes de IA: um backend **ASP.NET Core (.NET 10)** executa o pipeline de produção (pesquisa → roteiro → storyboard → narração TTS → imagens → renderização FFmpeg → controle de qualidade → publicação → analytics), usando **Neon PostgreSQL como único banco de dados**, e um dashboard **React + TypeScript + Vite** consome a API.

```
┌────────────────────────────┐        HTTPS/JSON + JWT        ┌──────────────────────────────┐
│  Dashboard React (Vite)    │ ─────────────────────────────▶ │  Nexus.Api (ASP.NET Core 10) │
│  14 páginas + Login        │ ◀───────────────────────────── │  Controllers / Swagger (dev) │
└────────────────────────────┘                                └──────────────┬───────────────┘
                                                                               │
                             ┌─────────────────────────────────────────────────┼──────────────────────────────┐
                             ▼                                                 ▼                              ▼
                 ┌───────────────────────┐                       ┌──────────────────────────┐    ┌───────────────────────┐
                 │ Nexus.Application     │                       │ Nexus.Infrastructure     │    │ Workers (Background)  │
                 │ Agentes, pipeline,    │                       │ EF Core/Npgsql, provedores│    │ ProductionWorker      │
                 │ QC, publicação, custos│                       │ FFmpeg, OAuth, storage   │    │ PublicationWorker     │
                 └───────────┬───────────┘                       └────────────┬─────────────┘    │ AnalyticsWorker       │
                             │                                                │                  │ SchedulerWorker       │
                             ▼                                                ▼                  └───────────┬───────────┘
                 ┌───────────────────────┐                       ┌──────────────────────────┐                │
                 │ Nexus.Domain          │                       │ Neon PostgreSQL           │ ◀──────────────┘
                 │ Entidades e regras    │                       │ 1 branch por ambiente     │
                 └───────────────────────┘                       │ pooled (app) + direta    │
                                                               │ (migrações)               │
                                                               └──────────────────────────┘
```

## 1. Solução backend (`backend/NEXUS.slnx`)

| Projeto | Responsabilidade |
|---|---|
| `src/Nexus.Domain` | Entidades, enums e regras de domínio (status de produção, workflow, plataformas, categorias). |
| `src/Nexus.Application` | Abstrações (`ILlmRouter`, `ITtsRouter`, `IImageRouter`, `ISearchRouter`, `IPublisherRouter`, `INexusDbContext`, `IClock`, `IPasswordHasher`, `ICredentialProtector`, `IStorageService`), agentes de IA (`Agents/`), serviços (`Services/`: pipeline, publicação, qualidade, analytics, financeiro, settings). |
| `src/Nexus.Infrastructure` | Persistência EF Core + Npgsql (`Persistence/`), fábrica de conexão Neon (`Neon/`), provedores de IA/TTS/imagem/busca (`Providers/`), publicadores oficiais (`Publishing/`), mídia/FFmpeg/SkiaSharp (`Media/`), segurança (`Security/`), storage local (`Storage/`), carregador de `.env` (`Configuration/`), workers (`Workers/`) e `BackgroundServices/`. |
| `src/Nexus.Api` | API HTTP: controllers, contratos, JWT, CORS, tratamento global de exceções (`ProblemDetails`), Swagger em Development, health checks e `IntegrationCatalog` (status de integrações sem vazar segredos). |
| `tests/Nexus.UnitTests` | Testes puros de lógica (roteiro, texto, QC, analytics, publicação, env, segurança, SQL/FFmpeg args, conexão Neon). |
| `tests/Nexus.IntegrationTests` | Testes de integração reais contra uma **branch Neon dedicada de testes** (`WebApplicationFactory<Program>` + banco), com skip automático quando as variáveis de teste não estão definidas. |

### Convenções da API
- JSON em `camelCase`; enums serializados como texto (`JsonStringEnumConverter`).
- Autenticação JWT Bearer (`issuer=nexus-api`, `audience=nexus-dashboard`, validade 12h) para todas as rotas, exceto `POST /api/auth/login`, `GET /api/health/live`, `GET /api/health`, `GET /api/config/status` e mídia pública (`GET /api/videos/{id}/stream`, `/download`, `GET /api/assets/{id}/content`).
- Erros no formato `ProblemDetails` via `ExceptionHandlingMiddleware`; regras de negócio lançam `NexusException`/`ContentPolicyException`/`ProviderNotConfiguredException`/`ConflictException`/`NotFoundException`.
- CORS restrito a `FRONTEND_URL` (em Development aceita também `localhost`/`127.0.0.1`).

### Endpoints principais
- **Auth**: `POST /api/auth/login`, `GET /api/auth/me`, `POST /api/auth/change-password`.
- **Saúde/config**: `GET /api/health/live`, `GET /api/health`, `GET /api/config/status`.
- **Produções**: `GET/POST /api/productions`, `GET /api/productions/{id}`, `POST /api/productions/{id}/cancel|retry|publish`.
- **Conteúdo**: `/api/researches`, `/api/scripts`, `/api/storyboards`, `/api/topics`, `/api/videos`, `/api/videos/{id}/stream|download`.
- **Publicação**: `/api/publications`, `/api/publications/{id}/retry|cancel|schedule`, `/api/accounts` (status, OAuth authorize/callback, refresh, disconnect), `/api/schedules`.
- **Inteligência**: `/api/agents` (+ execuções), `/api/analytics/overview|recommendations|collect`, `/api/dashboard/summary`.
- **Financeiro**: `/api/finance/summary|costs|revenues` (CRUD de receitas).
- **Configuração/observabilidade**: `/api/settings` (catálogo + update validado), `/api/settings/pause|resume`, `/api/settings/integrations`, `/api/logs`, `/api/assets/{id}/content`.

## 2. Banco de dados — Neon PostgreSQL

- **Único banco suportado** (sem SQLite/InMemory/Supabase ou fallback). O NEXUS recusa URLs que não sejam de hosts Neon (`*.neon.tech`) na fábrica de conexão.
- `DATABASE_URL` (pooled, `-pooler`, `sslmode=require`) atende o tráfego da aplicação; `DATABASE_URL_UNPOOLED` (direta) é usada nas migrações EF Core (`DatabaseBootstrapper`) e no `DesignTimeDbContextFactory`.
- `DatabaseBootstrapper.MigrateAndSeedAsync` roda na inicialização: aplica migração pendente (salvo `SKIP_MIGRATIONS=true`) e executa semeadura idempotente (admin inicial, 9 agentes, 16 configurações, canal padrão `nexus-misterios`, agenda de demonstração inativa).
- Migração inicial: `20261218010011_InitialCreate` — 24 tabelas de aplicação (+ `__EFMigrationsHistory`), chaves/índices/FKs, checks, colunas `jsonb` para relatórios, enumerações como texto quando necessário, `snake_case` em tabelas/colunas.

### Tabelas
`admin_users`, `agents`, `agent_executions`, `app_settings`, `assets`, `channels`, `costs`, `metrics`, `oauth_states`, `platform_accounts`, `productions`, `publications`, `publication_attempts`, `recommendations`, `researches`, `revenues`, `scenes`, `schedules`, `scripts`, `script_versions`, `sources`, `system_logs`, `topics`, `videos`.

Relações relevantes:
- `Production` 1:1 `Video` (um vídeo por produção), 1:N `AgentExecution`, `Cost` (opcional), `Research`/`Script`/`Topic` opcionais.
- `Video` N:1 `Channel`, 1:N `Publication`, 1:N `Metric`.
- `Publication` N:1 `Video`/`Channel`, N:1 `PlatformAccount` (opcional; `null` em publicações demo), 1:N `PublicationAttempt` e `Metric`; `idempotency_key` único.
- `Script` possui histórico (`ScriptVersion`); `Scene` pertence ao `Script` e referencia `Asset` de imagem/narração; `SystemLog` registra auditoria por produção.

### Isolamento de demonstração
- Produções `IsDemo=true` percorrem o mesmo pipeline, mas usam **provedores demo** (pesquisa/roteiro local, TTS com WAV sintetizado, imagens procedurais com SkiaSharp, publicadores demo que retornam `https://demo.nexus.local/...`).
- Títulos de vídeo/publicação demo começam com `[DEMO]`; custos demo têm `IsDemo=true` e valor real zero; nenhuma chamada externa é feita.
- Analytics ignora publicações demo e nunca fabrica métricas; custos demo não entram no orçamento real.

## 3. Pipeline de produção

`ProductionPipeline.RunAsync(productionId, ct)` executa as etapas e retorna `ProductionRunResult(Outcome, Status, Message)`:

1. **Pesquisa** (`Researching`): busca fontes verificáveis (Wikipédia sem chave; Tavily/Brave opcionais), registra `Research` + `Source`, classifica afirmações (fato, hipótese, lenda, especulação) e nunca inventa fontes.
2. **Roteiro** (`ScriptGeneration`): gera gancho, narração, título, descrição, hashtags e cenas; versões ficam em `ScriptVersion`.
3. **Storyboard** (`Storyboarding`): quebra o roteiro em cenas com prompts de imagem e duração.
4. **Narração** (`AudioGeneration`): TTS (OpenAI/ElevenLabs/demo) → asset de áudio WAV.
5. **Imagens** (`VisualGeneration`): geração por IA (OpenAI/Stability/demo procedural) → assets de imagem.
6. **Renderização** (`Rendering`): FFmpeg (`FfmpegArgBuilder`) compõe cenas, zoom/pan, narração, música gerada, legendas e renderiza MP4 vertical 1080×1920.
7. **Qualidade** (`QualityCheck`): `QualityEvaluator` valida integridade, duração, resolução, áudio, legendas, direitos, duplicidade e consistência; vídeo reprovado é bloqueado para publicação e pode ser corrigido (remediação na ordem Áudio → Visual → Renderização).
8. **Publicação** (`ReadyToPublish` → `Publishing` → `Published`): `PreparePublicationsAsync` cria publicações idempotentes (3 alvos demo; contas conectadas no modo real; bloqueia vídeo com QC reprovado e respeita `AutoPublish`/`bypassAutoPublish`), `PublishAllForProductionAsync` publica e registra tentativas (`PublicationAttempts`).

Estados possíveis: `Pending`, `Researching`, `ScriptGeneration`, `Storyboarding`, `AudioGeneration`, `VisualGeneration`, `Rendering`, `QualityCheck`, `ReadyToPublish`, `Publishing`, `Published`, `Failed`, `Cancelled`.

Resiliência e controle:
- Retentativas limitadas (`MaxRetries`, `RetryCount`), backoff exponencial de publicação (`NextBackoff`, teto 1h), idempotência de publicações por chave `pub:{videoId}:{platform}:{accountId|demo}`.
- Workers reivindicam produções com `FOR UPDATE SKIP LOCKED` (concorrência entre instâncias), recuperam execuções órfãs após queda e respeitam cancelamento (`CancelRequested`).
- `SystemLog`, `AgentExecution`, `Cost` registram cada passo, duração, tokens e custo estimado.
- Orçamento diário/mensal e limite diário de produções (via `AppSettings`); pausa automática/manual (`/api/settings/pause`), bloqueando novas produções reais (demo continua permitido).

## 4. Camada de provedores (agnósticos de fornecedor)

Routers escolhem o provedor por variável de ambiente (`LLM_PROVIDER`, `TTS_PROVIDER`, `IMAGE_PROVIDER`, `SEARCH_PROVIDER`, `PUBLISH_PROVIDER` implícito nos publicadores):
- `auto` prefere provedores reais configurados (ex.: LLM OpenAI → Anthropic → Ollama; TTS ElevenLabs → OpenAI; imagens OpenAI → Stability; busca Wikipédia → Tavily → Brave).
- Um provedor explícito sem credencial lança `ProviderNotConfiguredException`; provedores demo só são usados em produções `IsDemo` ou quando pedido explicitamente.
- Erros HTTP 429/5xx/408 são encapsulados em `ExternalServiceException(retryable: true)`; custos são estimados por preços configuráveis em USD.
- Publicadores oficiais (sem scraping): YouTube Shorts (YouTube Data API v3), Instagram Reels (Instagram API/Graph), TikTok (Content Posting API); OAuth com PKCE/state e tokens cifrados com AES-256-GCM (`ICredentialProtector`). `PUBLIC_VIDEO_URL_TEMPLATE` monta a URL pública HTTPS exigida pelo Instagram.

## 5. Workers em segundo plano (`Nexus.Infrastructure.Workers`)

| Worker | Função |
|---|---|
| `ProductionWorker` | Reivindica produções `Pending`, executa `ProductionPipeline`, recupera produções presas/órfãs. |
| `PublicationWorker` | Publica publicações pendentes/agendadas, aplica backoff e recalcula estado da produção. |
| `AnalyticsWorker` | Coleta métricas reais das publicações (ignora demo), registra recomendações; intervalo `ANALYTICS_INTERVAL_MINUTES`. |
| `SchedulerWorker` | Cria produções agendadas e dispara publicações agendadas (`ScheduleCalculator`). |

Todos podem ser desligados com `WORKERS_ENABLED=false`; `WORKER_CONCURRENCY` (1–8) e `WORKER_POLL_MS` controlam paralelismo e polling.

## 6. Segurança

- Senhas de administrador com PBKDF2-SHA256 (210.000 iterações, sal aleatório). Bootstrap do admin por `ADMIN_EMAIL`/`ADMIN_PASSWORD` (senha usada apenas na criação; troca disponível em Configurações → Segurança e senha).
- JWT com segredo mínimo de 32 caracteres em produção (em Development, sem segredo, chave efêmera). Senha do admin nunca é exposta em endpoints.
- Tokens OAuth cifrados com AES-256-GCM usando `TOKEN_ENCRYPTION_KEY` (ou `JWT_SECRET`); chaves nunca vão para o frontend (`/api/config/status` só informa se estão configuradas).
- `.env`/`.env.local` fora do controle de versão (`.gitignore`), `EnvFileLoader` não sobrescreve variáveis já definidas no processo.
- Demonstração identificada por `IsDemo` em entidades, títulos `[DEMO]` e URLs `demo.nexus.local`; analytics e orçamento real não contam dados demo.

## 7. Frontend (`frontend/`)

- React 18 + TypeScript + Vite 6, React Router 6, TanStack Query 5, Recharts, Lucide; tema escuro com acento verde; CSS manual em `src/styles.css`.
- Autenticação: token JWT em `localStorage` (`nexus_token`); em `401`, limpa o token e emite `nexus:unauthorized`, redirecionando ao login.
- `API_BASE = VITE_API_BASE_URL || '/api'`; em dev, o Vite faz proxy de `/api` para `http://localhost:5080` (`VITE_API_PROXY_TARGET`).
- Páginas: Login, Dashboard, Produção (lista + detalhe), Fila (ativa/falhas/publicadas recentemente/canceladas), Biblioteca de vídeos (player em modal), Pesquisas, Roteiros (editor + histórico/restauração), Storyboards, Agentes, Canais e redes sociais, Calendário, Analytics, Financeiro (custos/receitas), Configurações (parâmetros/integrações/segurança) e Logs.

## 8. Testes

- **Unitários** (`Nexus.UnitTests`): lógica pura de workflow, texto, QC, analytics, idempotência/backoff de publicação, conexão Neon/SSL, segurança (AES/PBKDF2), env loader, agendamento, args FFmpeg, helpers de roteiro/pesquisa/demo e URL pública do Instagram.
- **Integração** (`Nexus.IntegrationTests`): sobem a API real via `WebApplicationFactory<Program>` contra a branch Neon de testes; cobrem health, vazamento de segredos, JWT/401, login, endpoints autenticados, settings/validação, pausa/retomada, criação idempotente/cancelamento de produção demo, publicação demo idempotente (3 alvos), bloqueio de vídeo reprovado, contagem apenas de métricas reais no analytics, e (opcional) pipeline demo completo com FFmpeg. Sem `NEXUS_TEST_DATABASE_URL`, todos são marcados como ignorados.

Detalhes de configuração e operação: `docs/NEON_SETUP.md`, `docs/DEPLOYMENT.md`, `docs/CREDENTIALS.md`, `docs/CHECKLIST.md`.
