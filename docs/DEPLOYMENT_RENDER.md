# Deploy da API NEXUS no Render (Docker + Neon PostgreSQL)

Este guia publica a API ASP.NET Core (.NET 10) no Render como um **Web Service** executado por **Docker**, conectada ao **Neon PostgreSQL**. O frontend é hospedado separadamente.

Não é necessário manter seu computador ligado; o Render executa o container na nuvem.

## Pré-requisitos

- Conta no [Render](https://render.com).
- Repositório do NEXUS em um GitHub acessível pelo Render.
- Projeto/branch no [Neon](https://neon.tech) com PostgreSQL.
- Docker instalado localmente apenas para validar a imagem (opcional, recomendado).

## 1. Preparar o Neon (banco de dados)

No console da Neon:

1. Crie um projeto e defina a branch de produção.
2. Vá em **Connect** → selecione a branch → copie as duas connection strings:
   - **Pooled** (host com `-pooler`, `sslmode=require`): tráfego da aplicação → `DATABASE_URL`.
   - **Direta** (sem `-pooler`, `sslmode=require`): migrações EF Core → `DATABASE_URL_UNPOOLED`.
3. Não cole essas URLs em nenhum lugar público nem as commit no Git.

Exemplo de formato (valores fictícios):

```
DATABASE_URL=postgresql://usuario:senha@ep-xxxx-pooler.regiao.aws.neon.tech/neondb?sslmode=require
DATABASE_URL_UNPOOLED=postgresql://usuario:senha@ep-xxxx.regiao.aws.neon.tech/neondb?sslmode=require
```

## 2. Conectar o repositório no Render

1. Acesse o painel do Render → **New +** → **Web Service**.
2. Conecte sua conta GitHub e selecione o repositório do NEXUS.
3. Em **Environment**, selecione **Docker** (o Render usará `./backend/Dockerfile` e o `render.yaml` na raiz).
4. Nome do serviço: `nexus-api` (ou outro).
5. Região: escolha a mais próxima do seu frontend e do Neon.
6. Plano: **free** para testar (suspende após inatividade) ou **starter** para produção/workers.

## 3. Configurar as variáveis de ambiente

No painel do serviço, em **Environment Variables**, adicione (Nunca insira a connection string do Neon no `render.yaml`; cadastre-a aqui):

| Variável | Valor | Obrigatório |
|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Production` | Sim |
| `DATABASE_URL` | URL pooled do Neon (`...-pooler...?sslmode=require`) | Sim* |
| `DATABASE_URL_UNPOOLED` | URL direta do Neon (`...?sslmode=require`) | Sim* |
| `ConnectionStrings__DefaultConnection` | URL do Neon (alternativa ao `DATABASE_URL`) | Sim* |
| `JWT_SECRET` | Chave aleatória com 32+ caracteres | Sim |
| `TOKEN_ENCRYPTION_KEY` | Chave aleatória com 16+ caracteres (ideal 32+) | Sim |
| `ADMIN_EMAIL` | E-mail do administrador inicial | Sim |
| `ADMIN_PASSWORD` | Senha inicial do administrador | Sim |
| `FRONTEND_URL` | URL pública do seu frontend (ex.: `https://nexus.seudominio.com`) | Não (padrão localhost) |
| `PUBLIC_API_BASE_URL` | URL pública desta API (ex.: `https://nexus-api.onrender.com`) | Não |
| `SKIP_MIGRATIONS` | `false` | Não (padrão false) |
| `WORKERS_ENABLED` | `true` | Não (padrão true) |
| `DATABASE_MAX_POOL_SIZE` | `20` | Não |

\* Configure pelo menos `DATABASE_URL` ou `ConnectionStrings__DefaultConnection`. `DATABASE_URL_UNPOOLED` é usada para migrações; se ausente, cai de volta para `DATABASE_URL` (preferir a URL direta do Neon para DDL).

## 4. Porta e Health Check

- O `Dockerfile` já faz a API escutar em `0.0.0.0:${PORT}`, onde `PORT` é injetada pelo Render. Não defina `PORT` manualmente.
- Endpoint de saúde: `GET /health` (retorna status do banco, sem segredos).
- No Render, configure o **Health Check Path** do serviço como `/health` (já definido no `render.yaml`).
- O Render encerra o TLS na carga balanceadora; a API recebe HTTP internamente.

## 5. Primeiro deploy

1. Salve as variáveis de ambiente e clique em **Create Web Service**.
2. O Render fará o build da imagem Docker e iniciará o serviço.
3. Acompanhe os logs em **Logs** do serviço. Na primeira subida a API aplica as migrações EF Core no Neon e semeia dados iniciais (admin, agentes, canal padrão).
4. Aguarde o status **Live** e o health check passar.

## 6. URL pública da API

Após o deploy, o Render exibe a URL pública, por exemplo:

```
https://nexus-api.onrender.com
```

Teste:

```
curl https://nexus-api.onrender.com/health
```

Resposta esperada (banco conectado):

```json
{ "status": "healthy", "service": "nexus-api", "time": "...", "components": { "database": { "ok": true, ... } } }
```

O painel do dashboard acessa a API por `FRONTEND_URL` + `/api/...` (CORS restrito à origem configurada).

## 7. Atualizar após novos commits no GitHub

Com `autoDeploy: true` (definido no `render.yaml`), todo push na branch conectada dispara um novo build e deploy automático. Você também pode disparar manualmente em **Deploys** → **Deploy latest commit**.

## 8. Migrações no Neon (procedimento seguro)

- Por padrão (`SKIP_MIGRATIONS=false`), a API aplica migrações pendentes na inicialização, usando um advisory lock do PostgreSQL para evitar execuções concorrentes entre instâncias.
- A semeadura é idempotente (não duplica admin, agentes nem configurações).
- Para aplicar migrações em etapa separada: defina `SKIP_MIGRATIONS=true`, rode `dotnet ef database update` com `DATABASE_URL_UNPOOLED` (URL direta), e só então volte `SKIP_MIGRATIONS=false`.
- Nunca execute migrações destrutivas nem aponte para a branch errada. Faça backup/branch de segurança na Neon antes de mudanças de esquema.

## 9. Storage de mídia

O `IStorageService` grava em disco local (`/app/storage`). No Render, o disco efêmero é redefinido ao reiniciar/reimplantar o serviço. Se precisar preservar vídeos e imagens, anexe um **Disk persistente** no painel do serviço (Render → serviço → Disks → montar em `/app/storage`). Isso exige um plano pago.

## 10. Workers e plano gratuito

Os workers de produção, publicação, analytics e agenda rodam dentro do processo da API. No plano gratuito do Render, o serviço suspende após inatividade, então os workers não rodam continuamente. Para processamento audiovisual real e pipelines longos, use um plano compatível ou hospede o worker separadamente. Não implemente requisições periódicas artificiais para evitar a suspensão.

## 11. Segurança

- Swagger está desabilitado fora de `Development` (não exposto no Render).
- CORS é restrito à(s) origem(ões) de `FRONTEND_URL`; nunca `AllowAnyOrigin` em produção.
- Segredos (`JWT_SECRET`, `TOKEN_ENCRYPTION_KEY`, `ADMIN_PASSWORD`, connection strings) vivem apenas nas variáveis de ambiente do Render.
- Troque a senha inicial do administrador no primeiro login (Configurações → Segurança e senha).
- Não commit `.env`, `.env.local` nem arquivos com senhas (já ignorados pelo `.gitignore`).

## 12. Logs

Use os **Logs** do serviço no Render. A API registra inicialização, erros de conexão com o Neon, falhas internas e erros de requisição. Nenhuma senha ou connection string é gravada nos logs.

## Checklist rápido

- [ ] Conta Render criada e repositório GitHub conectado
- [ ] Projeto Neon com branch de produção e as duas URLs (pooled + direta)
- [ ] Variáveis de ambiente configuradas no Render (sem commitar segredos)
- [ ] Health Check Path = `/health`
- [ ] Primeiro deploy concluído e serviço em **Live**
- [ ] `GET /health` responde `healthy`
- [ ] Login no dashboard com `ADMIN_EMAIL`/`ADMIN_PASSWORD` funciona
- [ ] (Produção) Disk persistente anexado em `/app/storage`, se necessário
