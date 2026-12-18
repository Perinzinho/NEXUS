# Credenciais, integrações e aprovações

Este documento lista **o que cada variável faz**, onde obter e quais aprovações externas são necessárias. Nenhum valor real deve ser versionado: use `.env.local` (desenvolvimento) ou o gerenciador de segredos do seu deploy.

> **Modo demonstração não precisa de nenhuma credencial externa.** Ele usa pesquisa/roteiro locais, TTS sintetizado, imagens procedurais (SkiaSharp) e publicadores demo — custo real zero, sem chamadas a APIs externas.

## 1. Obrigatórias para qualquer execução

| Variável | Para que serve | Como obter |
|---|---|---|
| `DATABASE_URL` | Conexão pooled com a branch Neon (tráfego da API/workers). | Neon Console → Connect → pooled. `sslmode=require`. |
| `DATABASE_URL_UNPOOLED` | Conexão direta para migrações EF Core. | Neon Console → Connect → direta (sem `-pooler`). |
| `JWT_SECRET` | Assina os JWT do dashboard. Mínimo 32 caracteres em produção. | Gere aleatoriamente (ex.: `openssl rand -base64 48`). |
| `TOKEN_ENCRYPTION_KEY` | Cifra tokens OAuth no banco (AES-256-GCM). Mínimo 16 caracteres; ideal 32+. | Gere aleatoriamente, **diferente** do JWT. |
| `ADMIN_EMAIL` / `ADMIN_PASSWORD` / `ADMIN_NAME` | Criam o primeiro administrador na semeadura (a senha só é usada ao criar; depois troque em Configurações → Segurança). | Defina você mesmo. |
| `FRONTEND_URL` | Origem(ns) liberadas no CORS (separe por vírgula). | Ex.: `https://nexus.seudominio.com`. |
| `PUBLIC_API_BASE_URL` | Base pública da API para callbacks OAuth quando não há redirect explícito. | Ex.: `https://api.seudominio.com`. |

> Em produção (`ASPNETCORE_ENVIRONMENT=Production`), a API **não inicia** sem `JWT_SECRET` com 32+ caracteres. Em Development, sem segredo, é usada uma chave efêmera (sessões caem ao reiniciar).

## 2. Provedores de IA e busca (opcionais; modo demo funciona sem eles)

### LLM (roteiro, pesquisa, storyboard, recomendações)

| Variável | Observações |
|---|---|
| `LLM_PROVIDER` | `auto` (padrão), `openai`, `anthropic`, `ollama` ou `demo`. Em `auto`, tenta OpenAI → Anthropic → Ollama. |
| `OPENAI_API_KEY` | Chave da OpenAI **ou** de serviço compatível (Groq, Together, OpenRouter, LM Studio etc.). |
| `OPENAI_BASE_URL` / `OPENAI_MODEL` | Base compatível (padrão `https://api.openai.com/v1`) e modelo (padrão `gpt-4o-mini`). |
| `ANTHROPIC_API_KEY` / `ANTHROPIC_MODEL` | Claude via API Anthropic. |
| `OLLAMA_ENABLED=true` / `OLLAMA_BASE_URL` / `OLLAMA_MODEL` | LLM local via Ollama (sem custo por token). |
| `LLM_PRICE_INPUT_PER_1M` / `LLM_PRICE_OUTPUT_PER_1M` | Preços em USD por 1M de tokens para estimativa de custo (ajuste ao modelo). |

### Voz (TTS)

| Variável | Observações |
|---|---|
| `TTS_PROVIDER` | `auto`, `openai`, `elevenlabs` ou `demo`. Em `auto`, prefere ElevenLabs e depois OpenAI. |
| `OPENAI_API_KEY`, `OPENAI_TTS_MODEL`, `OPENAI_TTS_VOICE` | TTS da OpenAI (usa a mesma chave do LLM). |
| `ELEVENLABS_API_KEY`, `ELEVENLABS_VOICE_ID`, `ELEVENLABS_MODEL_ID` | Voz pt-BR de alta qualidade. |
| `TTS_PRICE_PER_1K_CHARS`, `ELEVENLABS_PRICE_PER_1K_CHARS` | Preços para estimativa de custo. |

### Imagens

| Variável | Observações |
|---|---|
| `IMAGE_PROVIDER` | `auto`, `openai`, `stability` ou `demo`. Em `auto`, OpenAI → Stability. |
| `OPENAI_API_KEY`, `OPENAI_IMAGE_MODEL`, `OPENAI_IMAGE_SIZE` | Geração de imagens verticais (padrão `1024x1536`). |
| `STABILITY_API_KEY`, `STABILITY_IMAGE_MODEL` | Alternativa Stability AI. |
| `OPENAI_IMAGE_PRICE_USD`, `STABILITY_IMAGE_PRICE_USD` | Custo por imagem para o financeiro. |

### Busca de fontes

| Variável | Observações |
|---|---|
| `SEARCH_PROVIDER` | `auto`, `wikipedia`, `tavily` ou `brave`. |
| `WIKIPEDIA_LANGUAGE` | Padrão `pt`; a Wikipédia funciona sem chave. |
| `TAVILY_API_KEY` | Busca com extração de conteúdo (tavily.com). |
| `BRAVE_SEARCH_API_KEY` | Brave Search API (brave.com/search/api). |

## 3. Publicação real (requer aprovação das plataformas)

O NEXUS publica **somente pelas APIs oficiais**, sem scraping. Enquanto não houver contas conectadas, produções reais não geram publicações (o sistema informa que não há contas conectadas; nada é inventado). Produções demo usam publicadores simulados.

### YouTube Shorts — YouTube Data API v3

| Variável | Observações |
|---|---|
| `YOUTUBE_CLIENT_ID`, `YOUTUBE_CLIENT_SECRET` | Credenciais OAuth do Google Cloud. |
| `YOUTUBE_REDIRECT_URI` | Opcional; padrão `PUBLIC_API_BASE_URL/api/accounts/oauth/youtube/callback`. |
| `YOUTUBE_REFRESH_TOKEN` | Opcional para conta única (obtido manualmente). |
| `YOUTUBE_PRIVACY_STATUS` | `private` (padrão), `unlisted` ou `public`. |
| `YOUTUBE_CATEGORY_ID` | Categoria do YouTube (padrão `24` — Entertainment). |

**Aprovações/configuração necessárias:**
- Projeto no Google Cloud com **YouTube Data API v3** ativada.
- Tela de consentimento OAuth configurada; em modo de teste, adicione as contas como usuários de teste.
- Para uso público por terceiros: **verificação do Google** (app verification).
- Escopos usados: `youtube.upload` e `youtube.readonly` (o segundo para métricas).
- Respeite as políticas do YouTube (conteúdo, direitos autorais, duração de Shorts, limites de quota).

### Instagram Reels — Instagram API (Meta)

| Variável | Observações |
|---|---|
| `INSTAGRAM_APP_ID`, `INSTAGRAM_APP_SECRET` | App no Meta for Developers (Instagram API). |
| `INSTAGRAM_REDIRECT_URI` | Opcional; padrão `PUBLIC_API_BASE_URL/api/accounts/oauth/instagram/callback`. |
| `INSTAGRAM_GRAPH_VERSION` | Padrão `v23.0`. |
| `PUBLIC_VIDEO_URL_TEMPLATE` | **Obrigatória para publicar**: a Meta baixa o vídeo por URL pública HTTPS. Ex.: `https://cdn.seudominio.com/nexus/{videoFile}` (placeholders `{videoFile}`, `{videoId}` ou `{relativePath}`). |

**Aprovações/configuração necessárias:**
- App no **Meta for Developers** com produto Instagram e **Login do Instagram/Instagram API**.
- Conta **profissional** do Instagram (Creator/Business) vinculada a uma Página.
- Permissões de publicação e insights aprovadas no **App Review** (para uso por terceiros).
- URL pública HTTPS do vídeo (CDN/bucket ou proxy de mídia) — o storage local do NEXUS não é público por si só.
- Domínio de redirecionamento HTTPS válido configurado no app.

### TikTok — Content Posting API

| Variável | Observações |
|---|---|
| `TIKTOK_CLIENT_KEY`, `TIKTOK_CLIENT_SECRET` | App no TikTok for Developers. |
| `TIKTOK_REDIRECT_URI` | Opcional; padrão `PUBLIC_API_BASE_URL/api/accounts/oauth/tiktok/callback`. |
| `TIKTOK_PRIVACY_LEVEL` | `SELF_ONLY` (padrão para app não auditado), `MUTUAL_FOLLOW_FRIENDS` ou `PUBLIC_TO_EVERYONE`. |

**Aprovações/configuração necessárias:**
- App no **TikTok for Developers** com **Content Posting API**.
- Escopos `video.publish`/`video.upload` aprovados na **auditoria** do TikTok.
- **URI de redirecionamento verificada** (HTTPS, domínio comprovado).
- Apps não auditados publicam apenas como rascunho/privado (`SELF_ONLY`), conforme regra da plataforma.

### Contas e OAuth no NEXUS

- Conecte contas em **Canais e redes sociais → contas** (ou `POST /api/accounts/platforms/{platform}/authorize`), conclua o OAuth no navegador; o callback é tratado pela API.
- Tokens de acesso/refresh são cifrados no banco; a API expõe apenas status, escopos e validade.
- `POST /api/accounts/{id}/refresh` renova o token; `DELETE /api/accounts/{id}` desconecta.
- Publicações reais exigem conta `Connected` (ou renovável); vídeo com QC reprovado é bloqueado; `AutoPublish` do canal pode ser desligado.

## 4. Infraestrutura e mídia

| Variável | Observações |
|---|---|
| `FFMPEG_PATH`, `FFPROBE_PATH` | Binários de renderização/QC. Vazio = usa o `PATH`. |
| `SUBTITLE_FONT` | Fonte para legendas queimadas (ex.: `Arial` no Windows, `DejaVu Sans` no Linux/Docker). |
| `STORAGE_ROOT` | Pasta de mídia. Padrão `storage` na pasta da API. Em Docker: `/app/storage` (volume). |
| `WORKERS_ENABLED` | `true` (padrão) liga produção, publicação, analytics e agenda. |
| `WORKER_CONCURRENCY`, `WORKER_POLL_MS` | Concorrência (1–8) e polling (250–60000 ms). |
| `ANALYTICS_WORKER_ENABLED`, `ANALYTICS_INTERVAL_MINUTES` | Coleta periódica de métricas reais (5–1440 min). |
| `DEFAULT_CHANNEL_AUTOPUBLISH` | Publicação automática do canal semeado. |
| `DEMO_MODE_ENABLED` | Apenas informativo na tela de integrações (o modo real/demo é por produção). |

## 5. Segurança e higiene de segredos

- Nunca faça commit de `.env`, `.env.local`, dumps, logs com URLs ou chaves. O `.gitignore` já cobre esses arquivos.
- Não imprima `DATABASE_URL`/`DATABASE_URL_UNPOOLED` (contêm senha), `JWT_SECRET`, `TOKEN_ENCRYPTION_KEY`, `ADMIN_PASSWORD` nem chaves de API em prints/chat/issue.
- `/api/config/status` informa **se** cada integração está configurada e o que falta — nunca o valor do segredo.
- Rotacione chaves periodicamente e imediatamente após qualquer exposição.
- Use credenciais diferentes por ambiente (produção, testes, desenvolvimento). Os testes de integração usam segredos efêmeros e uma branch Neon separada.
- Em produção, use o gerenciador de segredos do provedor (Docker secrets, Vault, SSM etc.) em vez de arquivo `.env` quando possível.
- Restrinja o acesso ao dashboard (JWT), use HTTPS e mantenha o Swagger desabilitado fora de Development (comportamento padrão).
- Respeite direitos autorais: o QC bloqueia conteúdo reprovado; fontes de pesquisa são registradas com URL e confiabilidade.

## 6. O que não foi validado neste ambiente

Não havia credenciais externas reais disponíveis durante o desenvolvimento. Portanto:
- chamadas reais de LLM/TTS/imagem/busca não foram exercitadas;
- OAuth e publicação reais no YouTube/Instagram/TikTok não foram executados;
- as aprovações acima precisam ser obtidas pelos responsáveis de cada conta;
- o pipeline completo foi validado em **modo demonstração** (sem chamadas externas), inclusive renderização FFmpeg e publicação simulada.
