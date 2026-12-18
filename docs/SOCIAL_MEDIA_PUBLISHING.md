# Integração com Redes Sociais — NEXUS

Este documento descreve a arquitetura de publicação automática do NEXUS nas redes sociais: **YouTube Shorts, Instagram Reels, TikTok e Facebook Reels**.

Todas as integrações usam **APIs oficiais** com OAuth 2.0. Nenhuma senha de usuário é armazenada. Tokens de acesso são cifrados com AES-256-GCM (chave derivada de `TOKEN_ENCRYPTION_KEY`).

## Arquitetura aproveitada

O projeto já possuía uma base sólida de publicação, mantida e estendida:

| Camada | Arquivo | Responsabilidade |
|--------|---------|------------------|
| Abstração | `Nexus.Application/Abstractions/Providers.cs` | `IPublisher`, `IPublisherRouter`, `OAuthTokens`, `PublishResult`, `MetricsResult` |
| Adaptadores | `Nexus.Infrastructure/Publishing/Publishers.cs` | YouTube, Instagram, TikTok, Facebook (reais) + Demo (simulado) |
| Roteador | `PublisherRouter` | Resolve adaptador por `Platform` |
| Orquestração | `Nexus.Application/Services/PublishingService` | Idempotência, retry com backoff, QC obrigatório, refresh de token |
| Contas | `Nexus.Api/Controllers/AccountsController` | OAuth connect/disconnect/refresh |
| Publicações | `Nexus.Api/Controllers/PublicationsController` | Listagem, detalhamento, retry, cancelar, reagendar, editar, agendamento |
| Worker | `Nexus.Infrastructure/Workers/ScheduledPublicationWorker` | Publica itens agendados e processa agendamento automático por frequência |

## Provedores suportados

| Plataforma | API oficial | OAuth | Limitações notáveis |
|------------|-------------|-------|---------------------|
| **YouTube Shorts** | YouTube Data API v3 | Sim | Requer projeto no Google Cloud, YouTube Data API v3 ativada, tela de consentimento OAuth. Contas de teste precisam ser cadastradas como usuários de teste até a verificação pública. |
| **Instagram Reels** | Instagram Graph API | Sim | Requer app Meta aprovado, conta profissional (Business/Creator), URL pública HTTPS do vídeo (`INSTAGRAM_VIDEO_URL_TEMPLATE`). O vídeo precisa estar hospedado em CDN público. |
| **TikTok** | Content Posting API | Sim | Requer app auditado/aprovado no TikTok for Developers, domínio de redirecionamento verificado. Upload direto via `FILE_UPLOAD`. |
| **Facebook Reels** | Meta Graph API | Sim | Requer app Meta aprovado, página do Facebook, URL pública HTTPS do vídeo (`FACEBOOK_VIDEO_URL_TEMPLATE`). |

### Plataformas que exigem aprovação de aplicativo

- **YouTube**: verificação do Google para uso público por terceiros (modo teste disponível com usuários de teste cadastrados).
- **Instagram/Facebook**: app Meta precisa passar por revisão para permissões como `pages_manage_posts`, `instagram_business_content_publish`.
- **TikTok**: app precisa ser auditado e aprovado antes de permitir publicação em contas reais.

## Variáveis de ambiente

Adicione ao `.env` (não commitar valores reais):

```env
# YouTube
YOUTUBE_CLIENT_ID=
YOUTUBE_CLIENT_SECRET=
YOUTUBE_REDIRECT_URI=
YOUTUBE_PRIVACY_STATUS=private
YOUTUBE_CATEGORY_ID=24

# Instagram
INSTAGRAM_APP_ID=
INSTAGRAM_APP_SECRET=
INSTAGRAM_REDIRECT_URI=
INSTAGRAM_VIDEO_URL_TEMPLATE=https://cdn.seudominio.com/nexus/{videoFile}

# TikTok
TIKTOK_CLIENT_KEY=
TIKTOK_CLIENT_SECRET=
TIKTOK_REDIRECT_URI=
TIKTOK_PRIVACY_LEVEL=SELF_ONLY

# Facebook
FACEBOOK_APP_ID=
FACEBOOK_APP_SECRET=
FACEBOOK_REDIRECT_URI=
FACEBOOK_VIDEO_URL_TEMPLATE=https://cdn.seudominio.com/nexus/{videoFile}

# Segurança (obrigatório para cifrar tokens)
TOKEN_ENCRYPTION_KEY=chave-aleatoria-com-16-ou-mais-caracteres

# API pública (para callbacks OAuth)
PUBLIC_API_BASE_URL=https://nexus-api.onrender.com
```

## Endpoints da API

### Contas conectadas

| Método | Caminho | Descrição |
|--------|---------|-----------|
| GET | `/api/accounts` | Lista contas conectadas por canal |
| POST | `/api/accounts/authorize/{platform}` | Inicia fluxo OAuth (YouTube, Instagram, TikTok, Facebook) |
| GET | `/api/accounts/oauth/{platform}/callback` | Callback OAuth (chamado pela plataforma) |
| POST | `/api/accounts/{id}/refresh` | Renova token de acesso |
| POST | `/api/accounts/{id}/disconnect` | Desconecta e revoga a conta |

### Central de publicações

| Método | Caminho | Descrição |
|--------|---------|-----------|
| GET | `/api/publications` | Lista publicações com filtros (status, plataforma, canal, vídeo) |
| GET | `/api/publications/{id}` | Detalhe de uma publicação com tentativas e métricas |
| POST | `/api/publications/{id}/retry` | Reenfileira publicação falhada/pendente |
| POST | `/api/publications/{id}/cancel` | Cancela publicação pendente ou agendada |
| POST | `/api/publications/{id}/schedule` | Define/remove horário de agendamento |
| PATCH | `/api/publications/{id}` | Edita título e descrição (pendente/agendado) |
| GET | `/api/publications/schedule-settings/{channelId}` | Configurações de agendamento do canal |
| PUT | `/api/publications/schedule-settings/{channelId}` | Atualiza frequência (1-3 vídeos/dia), horários, auto-publicar |

### Status de publicação

`Aguardando` (Pending), `Agendada` (Scheduled), `Enviando` (Uploading), `Processando` (Processing), `Publicada` (Published), `Falhou` (Failed), `Cancelada` (Cancelled).

## Agendamento automático

O worker `ScheduledPublicationWorker` roda a cada 30 segundos (configurável via `SCHEDULE_POLL_MS`) e:

1. Publica itens com `ScheduledAt <= agora` e status `Scheduled`.
2. Para canais com `AutoPublish = true`, agenda novos vídeos aprovados no QC com base na frequência configurada (1-3 vídeos por dia).

O fuso horário usado é **America/Sao_Paulo** (`E. South America Standard Time` no Windows).

## Segurança

- Tokens OAuth são armazenados cifrados (AES-256-GCM) no banco (`PlatformAccount.AccessTokenEncrypted`, `RefreshTokenEncrypted`).
- Nenhuma senha de usuário é armazenada.
- Tokens expirados são renovados automaticamente via `RefreshAsync` antes de cada publicação.
- Ao desconectar, os tokens são removidos e o status da conta passa para `Disconnected`.
- Idempotência: um vídeo só é publicado uma vez por conta em cada plataforma (`IdempotencyKey`).
- Logs não expõem credenciais nem tokens.

## Limitações conhecidas

1. **Instagram e Facebook exigem URL pública HTTPS** do vídeo. Se `PUBLIC_VIDEO_URL_TEMPLATE` não estiver configurado, a publicação é bloqueada com mensagem clara.
2. **TikTok processa vídeos de forma assíncrona** — o `publish_id` é retornado imediatamente, mas o vídeo pode não estar visível imediatamente.
3. **YouTube Shorts** exige que o título contenha `#Shorts` (adicionado automaticamente se ausente).
4. **Modo demonstração** (`DemoPublisher`) não chama APIs externas e não gera dados reais. É usado apenas para desenvolvimento/testes.

## Fluxo completo

1. Vídeo é produzido pelo pipeline e aprovado no controle de qualidade (QC).
2. `PublishingService.PreparePublicationsAsync` cria registros de publicação idempotentes para cada conta conectada do canal.
3. Se `AutoPublish` estiver ativado, `PublicationSchedulingService` distribui os vídeos nos próximos slots disponíveis conforme frequência (1-3/dia).
4. `ScheduledPublicationWorker` dispara a publicação no horário agendado.
5. `PublishingService.PublishTrackedAsync` renova token se necessário, chama o adaptador da plataforma e registra o resultado.
6. Métricas podem ser coletadas posteriormente via `GetMetricsAsync`.

## Próximos passos (frontend)

O painel frontend deve consumir estes endpoints para exibir:
- **Contas Conectadas**: lista de `PlatformAccount` com status, nome, foto, última sincronização.
- **Central de Publicações**: lista de `Publication` com plataforma, vídeo, título, descrição, status, data.
- **Calendário**: visualização de `ScheduledAt` por canal.
- **Histórico**: lista completa de publicações com tentativas, métricas e URLs externas.
