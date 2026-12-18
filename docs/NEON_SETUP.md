# Neon PostgreSQL — configuração do NEXUS

O NEXUS usa **exclusivamente Neon PostgreSQL**. Não há SQLite, InMemory, Supabase ou qualquer fallback local: sem `DATABASE_URL` válida de um host `*.neon.tech`, a API não inicia (ou os testes de integração são ignorados).

## 1. Pré-requisitos

- Conta Neon e um projeto (ex.: `autumn-bird-53877926`).
- Branch de produção (padrão do projeto) e, recomendado, uma branch separada para testes.
- .NET SDK 10, `dotnet-ef` (opcional para migrações manuais) e, se quiser usar o CLI, o Neon CLI (`neon`/`neonctl`).

> O repositório inclui `.neon`, `neon.ts` e os pacotes `@neon/config`/`@neon/env` apenas para ferramentas do Neon. Eles **não** são usados em runtime pela API.

## 2. Criar projeto e branch de produção

1. No console da Neon, crie um projeto (região mais próxima dos usuários).
2. A branch `production` (ou `main`) é a padrão. O NEXUS aplica a migração inicial nela na primeira inicialização.
3. Opcional: crie roles separadas para aplicação e migração (princípio do menor privilégio).

## 3. Obter as duas connection strings

No console da Neon: **Connect** → selecione a branch → copie a string. Você precisa de duas variantes:

| Variável | Pooler | Uso no NEXUS |
|---|---|---|
| `DATABASE_URL` | **Pooled** (host contém `-pooler`) | Tráfego da API/workers (muitas conexões curtas). |
| `DATABASE_URL_UNPOOLED` | **Direta** (sem `-pooler`) | Migrações EF Core e ferramentas (DDL). |

Ambas devem usar `sslmode=require`. Exemplo de formato (valores fictícios):

```
DATABASE_URL=postgresql://usuario:senha@ep-exemplo-123456-pooler.sa-east-1.aws.neon.tech/neondb?sslmode=require
DATABASE_URL_UNPOOLED=postgresql://usuario:senha@ep-exemplo-123456.sa-east-1.aws.neon.tech/neondb?sslmode=require
```

> Nunca cole essas URLs em issues, prints, chat ou commits. Elas contêm usuário/senha.

### Via Neon CLI (Windows)

```powershell
neon.cmd projects list
neon.cmd connection-string production --pooled --ssl require
neon.cmd connection-string production --ssl require
```

No Linux/macOS use `neon` (ou `npx neonctl`) conforme a instalação. No Windows, se o shim `.ps1` for bloqueado por ExecutionPolicy, invoque `neon.cmd`.

## 4. Configurar `.env.local`

```powershell
Copy-Item .env.example .env.local
```

Edite `.env.local` e preencha no mínimo:

- `DATABASE_URL`, `DATABASE_URL_UNPOOLED`
- `JWT_SECRET` (≥ 32 caracteres)
- `TOKEN_ENCRYPTION_KEY` (≥ 16 caracteres; ideal 32+)
- `ADMIN_EMAIL`, `ADMIN_PASSWORD` (bootstrap do primeiro administrador)
- `FRONTEND_URL` (`http://localhost:5173` em dev)
- `PUBLIC_API_BASE_URL` (`http://localhost:5080` em dev)
- `FFMPEG_PATH`/`FFPROBE_PATH` se o FFmpeg não estiver no `PATH`

O backend carrega `.env` e `.env.local` automaticamente (procura na pasta atual e acima até 7 níveis), **sem sobrescrever** variáveis já definidas no ambiente do processo. O frontend nunca lê esses arquivos.

## 5. Migrações e semeadura

Na inicialização, `DatabaseBootstrapper.MigrateAndSeedAsync`:

1. usa `DATABASE_URL_UNPOOLED` (ou `DATABASE_URL`, se a primeira não existir) para aplicar migrações pendentes;
2. usa o contexto pooled para semear (idempotente): admin (se o e-mail ainda não existir), 9 agentes, 16 configurações, canal padrão `nexus-misterios` e agenda demo inativa.

Controle:

- `SKIP_MIGRATIONS=true` pula migração **e** semeadura (útil para rodar a API contra um banco já preparado).
- `DatabaseBootstrapper` falha com log crítico se a migração não puder ser aplicada.

Migração manual (opcional), a partir de `backend`:

```powershell
$env:DATABASE_URL_UNPOOLED = '<url direta>'
dotnet ef database update --project src/Nexus.Infrastructure --startup-project src/Nexus.Api
```

O `DesignTimeDbContextFactory` usa `DATABASE_URL_UNPOOLED`/`DATABASE_URL` e recusa hosts que não sejam Neon.

Migração existente: `20261218010011_InitialCreate` (24 tabelas de aplicação + histórico de migrações).

## 6. Branch dedicada de testes (obrigatória para testes de integração)

Os testes de integração **nunca** devem apontar para a branch de produção.

1. No console da Neon: **Branches** → **New branch** → origem `production` → nome `test` (ou outro). Alternativa via CLI (`neon branches create --help` para a sintaxe da sua versão).
2. Copie as URLs pooled e direta **da branch de testes**.
3. Exporte apenas no processo que rodará os testes (não grave em `.env.local`):

```powershell
# PowerShell — carregue de um arquivo fora do repositório, sem imprimir os valores
Get-Content 'C:\caminho\seguro\nexus-test-db.env' | ForEach-Object {
  if ($_ -match '^([^=]+)=(.*)$') { [Environment]::SetEnvironmentVariable($Matches[1], $Matches[2], 'Process') }
}
```

```bash
# bash
set -a
. /caminho/seguro/nexus-test-db.env
set +a
```

Variáveis esperadas:

- `NEXUS_TEST_DATABASE_URL` (pooled)
- `NEXUS_TEST_DATABASE_URL_UNPOOLED` (direta)
- `NEXUS_TEST_RUN_PIPELINE=true` (opcional; habilita o teste pesado do pipeline demo com FFmpeg)

A fixture (`NeonTestFixture`):

- recusa executar se o endpoint normalizado da URL de teste for o mesmo do `DATABASE_URL` do `.env.local` (proteção contra rodar na branch errada);
- exige host Neon (`*.neon.tech`);
- desliga workers (`WORKERS_ENABLED=false`), aponta `STORAGE_ROOT` para uma pasta temporária, define segredos efêmeros de teste e cria um admin exclusivo (`integration-admin@nexus.test`);
- roda migração + semeadura idempotentes na branch de testes;
- limpa os dados sintéticos dos testes (best-effort).

Executar:

```powershell
dotnet test backend/tests/Nexus.UnitTests/Nexus.UnitTests.csproj --nologo -v minimal
dotnet test backend/tests/Nexus.IntegrationTests/Nexus.IntegrationTests.csproj --nologo -v minimal --filter "FullyQualifiedName!~DemoPipelineIntegrationTests"
$env:NEXUS_TEST_RUN_PIPELINE='true'
dotnet test backend/tests/Nexus.IntegrationTests/Nexus.IntegrationTests.csproj --nologo -v minimal --filter "FullyQualifiedName~DemoPipelineIntegrationTests"
```

Sem as variáveis, os testes de integração aparecem como **ignorados** (skip), não como aprovados.

> A branch `test` criada neste projeto (`br-damp-pond-b6wvayfp`) é uma cópia da produção e contém dados demo. Ela pode ser excluída quando não for mais necessária (console da Neon → Branches → Delete, ou `neon branches delete test`), após remover as variáveis do processo.

## 7. Cuidados e solução de problemas

- **Pooled x direto**: migrações/DDL na URL pooled podem falhar ou ficar presas. Use sempre `DATABASE_URL_UNPOOLED` para migrações.
- **SSL**: mantenha `sslmode=require`. A fábrica de conexão rejeita host que não seja Neon e mapeia `sslmode`/`channel_binding` para as opções do Npgsql.
- **Branch adormecida/quota**: a primeira conexão após suspensão pode demorar; verifique o estado da branch e os limites do plano.
- **Limite de conexões**: ajuste `DATABASE_MAX_POOL_SIZE` (padrão do Npgsql) e `WORKER_CONCURRENCY` para não esgotar conexões.
- **Senha exposta**: rotacione a credencial na Neon e atualize `.env.local`/segredos do deploy.
- **Teste apontando para produção**: a fixture lança erro explicitamente. Nunca contorne essa proteção.
- **`SKIP_MIGRATIONS`**: em produção, mantenha `false` na primeira subida e em deploys com migração nova; use `true` apenas quando as migrações forem aplicadas em etapa separada.

## 8. Backup e recuperação

- Use os recursos da Neon (histórico/restore por branch, PITR conforme o plano) antes de operações destrutivas.
- Para mudanças de schema, crie uma branch de ensaio a partir da produção, rode a migração nela, valide e só então aplique na produção.
- Nunca rode os testes de integração na branch de produção: eles criam e apagam dados sintéticos.
