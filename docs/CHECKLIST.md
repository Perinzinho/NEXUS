# Checklist do NEXUS

Use este checklist para instalar, validar e colocar o NEXUS em produção. Itens marcados com **(validado neste repositório)** foram executados durante o desenvolvimento; os demais dependem do seu ambiente/credenciais.

## A. Ambiente de desenvolvimento

- [ ] .NET SDK 10 instalado (`dotnet --version`).
- [ ] Node.js 20+ e npm instalados (`node --version`, `npm --version`).
- [ ] FFmpeg e FFprobe disponíveis (`ffmpeg -version`) **ou** `FFMPEG_PATH`/`FFPROBE_PATH` definidos.
- [ ] Repositório clonado/copiado e dependências instaladas: `scripts/install.ps1` (Windows) ou `scripts/install.sh`.
- [ ] `.env.local` criado a partir de `.env.example` (nunca versionado).

## B. Neon PostgreSQL

- [ ] Projeto Neon criado e branch de produção definida.
- [ ] `DATABASE_URL` **pooled** (`-pooler`, `sslmode=require`) configurada.
- [ ] `DATABASE_URL_UNPOOLED` **direta** configurada (migrações).
- [ ] `JWT_SECRET` (≥32) e `TOKEN_ENCRYPTION_KEY` (≥16, ideal 32+) definidos.
- [ ] `ADMIN_EMAIL`/`ADMIN_PASSWORD` definidos para o primeiro administrador.
- [ ] Migração aplicada (automática na primeira subida ou `dotnet ef database update`).
- [ ] Semeadura conferida: admin, 9 agentes, configurações, canal `nexus-misterios`, agenda demo inativa. **(validado neste repositório na branch de produção)**
- [ ] Branch `test` (ou equivalente) criada para testes de integração; URLs **não** gravadas no repositório.

## C. Build

- [ ] Backend compila sem erros: `dotnet build backend/NEXUS.slnx`. **(validado: 0 erros)**
- [ ] Frontend compila: `cd frontend && npm run build`. **(validado)**
- [ ] Migração `20261218010011_InitialCreate` presente (24 tabelas de aplicação). **(validado)**
- [ ] `docker compose build` executado no seu host. **(NÃO validado neste ambiente: sem daemon Docker)**

## D. Testes

- [ ] Unitários: `dotnet test backend/tests/Nexus.UnitTests/Nexus.UnitTests.csproj`. **(validado: 240 aprovados, 0 falhas)**
- [ ] Integração (com branch Neon de testes): 15 testes de API/publicação/analytics. **(validado: 15 aprovados)**
- [ ] Sem variáveis de teste, os testes de integração aparecem como ignorados (skip), nunca como aprovados. **(validado)**
- [ ] Pipeline demo completo com FFmpeg (opt-in): `NEXUS_TEST_RUN_PIPELINE=true`. **(validado: 202,9 s na 1ª execução e 236,6 s na execução final, status Published, 3 publicações demo)**
- [ ] Nenhum teste rodou contra a branch de produção (guarda da fixture). **(validado por design/execução)**

## E. Primeira execução

- [ ] API sobe em `http://localhost:5080` e `/api/health/live` responde 200. **(validado)**
- [ ] `/api/health` reporta banco e storage saudáveis. **(validado)**
- [ ] Dashboard sobe em `http://localhost:5173` (`scripts/run-dev.ps1`/`run-dev.sh`). **(validado)**
- [ ] Login com `ADMIN_EMAIL`/`ADMIN_PASSWORD` funciona. **(validado)**
- [ ] Senha inicial trocada em Configurações → Segurança e senha.
- [ ] Todas as 14 páginas abrem e carregam dados reais da API. **(validado com navegador headless; 0 falhas de interação)**

## F. Fluxo de demonstração (sem custo)

- [ ] Produção demo criada por `scripts/demo.ps1`/`demo.sh` ou pela tela **Produção → Demonstração [DEMO]**.
- [ ] Pipeline conclui: pesquisa → roteiro → storyboard → voz → imagens → render → QC → publicação.
- [ ] Vídeo MP4 vertical gerado e reproduzível na Biblioteca de vídeos. **(validado)**
- [ ] Três publicações `[DEMO]` com URLs `https://demo.nexus.local/...`. **(validado)**
- [ ] Custos demo com valor real zero; analytics não contabiliza demo. **(validado)**
- [ ] Logs e execuções de agentes registrados. **(validado)**

## G. Integrações reais (opcional)

- [ ] Provedor de LLM configurado (`OPENAI_API_KEY` ou `ANTHROPIC_API_KEY` ou `OLLAMA_ENABLED=true`) e testado.
- [ ] TTS configurado (OpenAI ou ElevenLabs).
- [ ] Imagens configuradas (OpenAI ou Stability).
- [ ] Busca configurada (Wikipédia sem chave; Tavily/Brave opcionais).
- [ ] Custo por token/imagem/áudio revisado (`*_PRICE_*`).
- [ ] Produção real de teste executada com orçamento baixo e revisão humana do conteúdo.
- [ ] Direitos autorais/uso de fontes revisados; QC bloqueando conteúdo reprovado.

## H. Publicação real (requer aprovações externas)

- [ ] **YouTube**: projeto Google Cloud + YouTube Data API v3 + tela de consentimento + contas de teste/verificação; credenciais no ambiente.
- [ ] **Instagram**: app Meta + conta profissional + permissões/App Review; `PUBLIC_VIDEO_URL_TEMPLATE` público HTTPS.
- [ ] **TikTok**: app + Content Posting API + escopos auditados + redirect URI verificada.
- [ ] Contas conectadas em **Canais e redes sociais** (OAuth concluído) e status `Connected`.
- [ ] `AutoPublish` do canal revisado.
- [ ] Publicação real de teste concluída e métricas coletadas (somente dados reais).
- [ ] Políticas de privacidade/termos das plataformas respeitadas.

## I. Produção / operação

- [ ] `.env` de produção com segredos fortes e fora do versionamento.
- [ ] HTTPS no proxy reverso; portas internas não expostas publicamente.
- [ ] `FRONTEND_URL` e `PUBLIC_API_BASE_URL` com as URLs públicas corretas.
- [ ] Volume persistente para `STORAGE_ROOT` (ou storage compartilhado).
- [ ] `WORKERS_ENABLED=true` somente onde deve processar produção/publicação.
- [ ] `WORKER_CONCURRENCY`/`DATABASE_MAX_POOL_SIZE` ajustados à Neon.
- [ ] Backup/restore da Neon definido e testado.
- [ ] Monitoramento de saúde (`/api/health`), logs e alertas de falha/orçamento.
- [ ] Orçamento diário/mensal e limite diário de produções configurados.
- [ ] Pausa automática por erros/orçamento validada.
- [ ] Rotação de segredos planejada (JWT, criptografia de tokens, Neon).
- [ ] Swagger desabilitado fora de Development.
- [ ] Branch de testes removida/limpa quando não for mais necessária.

## J. Pendências conhecidas neste ambiente

- [ ] Build/execução dos containers Docker (sem daemon disponível).
- [ ] Chamadas reais a LLM/TTS/imagem/busca (sem credenciais).
- [ ] OAuth/publicação reais no YouTube/Instagram/TikTok (sem apps/aprovações).
- [ ] Remoção da branch Neon de testes `test` (`br-damp-pond-b6wvayfp`) após o encerramento dos testes.
