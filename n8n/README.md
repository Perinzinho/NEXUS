# n8n (opcional) — automação externa do NEXUS

Esta pasta contém um exemplo **opcional** de workflow do n8n para disparar produções de demonstração em horários definidos, chamando a API do NEXUS. O NEXUS **não depende** do n8n: ele já possui agenda própria (`SchedulerWorker`) e pode ser operado pelo dashboard.

> O workflow de exemplo **não foi importado/executado** em uma instância n8n neste ambiente. Use-o como ponto de partida e valide antes de produção.

## Como usar

1. No n8n, habilite o acesso a variáveis de ambiente (`N8N_BLOCK_ENV_ACCESS_IN_NODE=false` ou equivalente) e defina:
   - `NEXUS_API_BASE_URL` (ex.: `http://host.docker.internal:5080` se o n8n roda em container no mesmo host)
   - `NEXUS_ADMIN_EMAIL`
   - `NEXUS_ADMIN_PASSWORD`
2. Importe `nexus-demo-production.workflow.json`.
3. Ajuste o intervalo do **Schedule Trigger** e o `topicHint`.
4. Execute manualmente uma vez e confira a produção em **Produção/Fila** no dashboard.

## O que o workflow faz

1. Dispara em um intervalo configurado.
2. Faz `POST /api/auth/login` e obtém o JWT.
3. Faz `POST /api/productions` com `isDemo=true`, um `topicHint` e uma `idempotencyKey` única (evita duplicidade em retentativas).
4. (Opcional) consulta `GET /api/productions/{id}` para acompanhar o status.

## Chamadas equivalentes (sem n8n)

```bash
# login
curl -s -X POST "$NEXUS_API_BASE_URL/api/auth/login" \
  -H 'Content-Type: application/json' \
  -d '{"email":"admin@exemplo.com","password":"SUA_SENHA"}'

# produção demo (use o token retornado)
curl -s -X POST "$NEXUS_API_BASE_URL/api/productions" \
  -H 'Content-Type: application/json' \
  -H "Authorization: Bearer $TOKEN" \
  -d '{"isDemo":true,"topicHint":"Misterios da historia","idempotencyKey":"demo-001"}'
```

## Segurança

- Prefira credenciais do n8n (Header Auth/Credentials) em vez de variáveis de ambiente expostas.
- Nunca use uma conta de produção real para testes; o modo demo não gera custo nem publica externamente.
- Restrinja o acesso à instância n8n e use HTTPS.
- O NEXUS bloqueia produções reais quando o sistema está pausado ou o orçamento foi atingido; o modo demo continua permitido para validação.
