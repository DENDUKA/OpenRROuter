# SUB-002 (этап 1): учёт расхода подписки MiniMax — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Страница `/admin/subscriptions` показывает по подписке MiniMax фактически израсходованные токены (только ключи ORR), % израсходованного окна и оценку полной ёмкости подписки в токенах. Архитектура — общий интерфейс адаптеров, реализован пока один адаптер (MiniMax).

**Architecture:** Нода OmniRoute отдаёт `usage_history` за окно времени, отфильтрованный по `api_keys.machine_id = 'orr-node'`. CollectorService периодически тянет окно с перекрытием и передаёт в BillingService. BillingService хранит строки с PK по `usage_history.id` (дедупликация) и watermark «до какого момента данные полны». Квоты ноды Collector пересылает как снапшоты; BillingService интерпретирует их через `ISubscriptionQuotaAdapter` — реализован `MiniMaxQuotaAdapter` (проценты, `total: 100` ≠ токены) и `UnknownQuotaAdapter` (заглушка для остальных подписок).

**Tech Stack:** .NET 8, ASP.NET Core, gRPC, Dapper + Npgsql, PostgreSQL, xUnit + FluentAssertions + Moq, TypeScript/Next.js (форк OmniRoute).

## Global Constraints

- **Источник расхода — только `usage_history` ноды.** `call_logs` не использовать: по Antigravity показывает 0 токенов при фактических 1.70 млрд.
- **Только наш трафик:** `api_keys.machine_id = 'orr-node'`, фильтр на стороне ноды.
- **Watermark по datetime с перекрытием 2 минуты.** Запись usage на ноде отложенная: `USAGE_RETRY_DELAYS_MS = [1000,2000,4000,8000,16000]` — до 31 с. Строка с `timestamp = T` может появиться в `T + 31 с`.
- **Watermark двигать только на `max(timestamp) − overlap`, никогда на «сейчас».**
- **Верхняя граница запроса `until = now − 1 мин`** — не забирать строки, которые нода дописывает.
- **Неполная страница (`fullPage: true`) → watermark не двигать.**
- **Дедупликация — PK `billing.subscription_usage(usage_history_id)`** + `ON CONFLICT DO NOTHING`.
- **Квота MiniMax — проценты.** `used`/`total` из ответа ноды не считать токенами.
- **Оценка ёмкости не публикуется при израсходованном окне < 5%** — `remainingPercentage` округлён до целых.
- **Оценка не публикуется, если окно сбросилось между замерами.**
- **Поддержка только OmniRoute.** f9router ручку не отдаёт → Collector молча пропускает (404).
- **Деньги — строки в proto**, `numeric(18,6)` в БД.
- **Время в proto — строки ISO-8601 round-trip (`"O"`, InvariantCulture)**, `*_at_utc`.
- **Proto-поля только additive.**
- **Новый мутирующий RPC = четыре правки**: `.proto`, `ProtectedMethods`, `MethodPolicies`, Theory-кейс в `GrpcBillingServiceIntegrationTests`.
- **Секреты только env.** Шитый `appsettings.json` держит токены пустыми.
- **Никакого Entity Framework.** Dapper + Npgsql.
- **Никаких prompt/response bodies** в БД, логах, ответе ручки.
- **`TreatWarningsAsErrors=true`.** Причину warning'а чинить, не глушить `#pragma`.
- **Сборка:** `dotnet build OpenRussiaRouter.sln --no-restore -nr:false -m:1`.
- **Миграции неизменяемы.** Следующий свободный префикс в billing — `035`.
- **Форк OmniRoute**: ветка `release/v3.8.56`; сборка локально (`--target runner-web`, `OMNIROUTE_BUILD_WORKERS=1`, `OMNIROUTE_BUILD_MEMORY_MB=4096`); заливка `docker save | gzip -1 | pscp | gunzip -c | docker load` + `docker tag` под имя из compose + `compose up -d`. Перед свапом — `docker tag <работающий> omniroute:rollback-<версия>`.

## File Structure

**Форк OmniRoute (`/opt/omniroute/repo`):**

| Файл | Ответственность |
|---|---|
| `src/lib/integrations/orrSubscriptionUsage.ts` | Выборка `usage_history` за окно с фильтром `orr-node` + проекция |
| `src/app/api/integrations/usage/route.ts` | `GET /api/integrations/usage?since&until&limit` под node-token |

**ORR:**

| Файл | Ответственность |
|---|---|
| `db/migrations/billing/035_subscription_usage.sql` | `subscription_usage`, `subscription_quota_snapshots`, `usage_collection_cursor`, `subscriptions`, `subscription_connections` |
| `src/OpenRussiaRouter.Contracts/Protos/billing.proto` | RPC `IngestSubscriptionUsage`, `RecordQuotaSnapshots`, `GetUsageWatermark`, `SaveUsageWatermark`, `ListSubscriptions`, `UpsertSubscription` |
| `src/OpenRussiaRouter.BillingService/Application/Services/SubscriptionUsageModels.cs` | DTO |
| `src/OpenRussiaRouter.BillingService/Application/Subscriptions/ISubscriptionQuotaAdapter.cs` | **Общий интерфейс адаптеров** |
| `src/OpenRussiaRouter.BillingService/Application/Subscriptions/MiniMaxQuotaAdapter.cs` | Адаптер MiniMax (проценты) |
| `src/OpenRussiaRouter.BillingService/Application/Subscriptions/UnknownQuotaAdapter.cs` | Заглушка: адаптера нет |
| `src/OpenRussiaRouter.BillingService/Application/Subscriptions/SubscriptionQuotaAdapterRegistry.cs` | Выбор адаптера по провайдеру |
| `src/OpenRussiaRouter.BillingService/Application/Subscriptions/CapacityEstimate.cs` | Результат оценки ёмкости |
| `src/OpenRussiaRouter.BillingService/Application/Services/BillingApplicationService.cs` | Фасад |
| `src/OpenRussiaRouter.BillingService/Infrastructure/Repository/BillingRepository.Usage.cs` | Вставка, watermark, агрегаты |
| `src/OpenRussiaRouter.BillingService/Infrastructure/Repository/InMemoryBillingRepository.cs` | Те же методы |
| `src/OpenRussiaRouter.BillingService/Infrastructure/Grpc/GrpcBillingService.cs` | Адаптеры RPC |
| `src/OpenRussiaRouter.BillingService/Infrastructure/Startup/Startup.cs` | Регистрация адаптеров |
| `src/OpenRussiaRouter.CollectorService/Application/Usage/*` | Сборщик, воркер, опции |
| `src/OpenRussiaRouter.CollectorService/Application/Billing/*` | Sink в Billing |
| `src/OpenRussiaRouter.WebApp/Pages/Admin/Subscriptions.cshtml(.cs)` | Страница |

---

### Task 1: Эндпоинт `/api/integrations/usage` в форке

**Files:**
- Create: `/opt/omniroute/repo/src/lib/integrations/orrSubscriptionUsage.ts`
- Create: `/opt/omniroute/repo/src/app/api/integrations/usage/route.ts`
- Test: `/opt/omniroute/repo/tests/integrations/orrSubscriptionUsage.test.ts`

**Interfaces:**
- Consumes: `requireOrrNodeToken`; таблицы `usage_history`, `api_keys`.
- Produces: `GET /api/integrations/usage?since=<ISO>&until=<ISO>&limit=<n>` → `{ rows: OrrUsageRow[], nextSince: string|null, fullPage: boolean }`.

- [ ] **Step 1: Написать падающий тест проекции**

```ts
import { describe, expect, it } from "vitest";
import { projectUsageRow } from "@/lib/integrations/orrSubscriptionUsage";

describe("projectUsageRow", () => {
  it("maps a usage_history row to the ORR contract", () => {
    const row = {
      id: 6742,
      connection_id: "f6934940-0aec-423b-9cff-4b394cfd27ec",
      provider: "minimax",
      model: "MiniMax-M4",
      account_label: "MiniMax Platform (sk-cp)",
      api_key_id: "1bb8c913-eca3-4cf5-8c59-9a25f7f9df2f",
      api_key_name: "2",
      tokens_input: 1716,
      tokens_output: 645,
      tokens_cache_read: 124160,
      tokens_cache_creation: null,
      tokens_reasoning: null,
      success: 1,
      status: "200",
      usage_provenance: "reported",
      timestamp: "2026-12-08T22:25:55.874Z",
    };

    expect(projectUsageRow(row)).toEqual({
      id: 6742,
      connectionId: "f6934940-0aec-423b-9cff-4b394cfd27ec",
      provider: "minimax",
      model: "MiniMax-M4",
      accountLabel: "MiniMax Platform (sk-cp)",
      apiKeyId: "1bb8c913-eca3-4cf5-8c59-9a25f7f9df2f",
      apiKeyName: "2",
      tokensInput: 1716,
      tokensOutput: 645,
      tokensCacheRead: 124160,
      tokensCacheCreation: 0,
      tokensReasoning: 0,
      success: true,
      status: "200",
      usageProvenance: "reported",
      timestamp: "2026-12-08T22:25:55.874Z",
    });
  });

  it("drops rows without a connection id", () => {
    expect(projectUsageRow({ id: 1, connection_id: null })).toBeNull();
  });

  it("keeps failed rows so subscription load stays honest", () => {
    const row = projectUsageRow({
      id: 2, connection_id: "c1", provider: "minimax", model: "m",
      account_label: "a", api_key_id: "k", api_key_name: "n",
      tokens_input: 348521, tokens_output: 7922, tokens_cache_read: 0,
      tokens_cache_creation: null, tokens_reasoning: null,
      success: 0, status: "499", usage_provenance: "reported",
      timestamp: "2026-12-04T11:29:36.555Z",
    });
    expect(row?.success).toBe(false);
    expect(row?.tokensInput).toBe(348521);
  });
});
```

- [ ] **Step 2: Запустить — убедиться, что падает**

Run: `cd /opt/omniroute/repo && npx vitest run tests/integrations/orrSubscriptionUsage.test.ts`
Expected: FAIL — `Failed to resolve import`.

- [ ] **Step 3: Реализовать проекцию и выборку**

```ts
// src/lib/integrations/orrSubscriptionUsage.ts
export interface OrrUsageRow {
  id: number;
  connectionId: string;
  provider: string;
  model: string;
  accountLabel: string;
  apiKeyId: string;
  apiKeyName: string;
  tokensInput: number;
  tokensOutput: number;
  tokensCacheRead: number;
  tokensCacheCreation: number;
  tokensReasoning: number;
  success: boolean;
  status: string;
  usageProvenance: string;
  timestamp: string;
}

const int = (value: unknown): number => {
  const parsed = Number(value);
  return Number.isFinite(parsed) ? parsed : 0;
};

const text = (value: unknown): string => (typeof value === "string" ? value : "");

/**
 * Projects one `usage_history` row onto the ORR contract.
 *
 * `usage_history` is the node's complete usage ledger. `call_logs` is a request
 * log that loses token counts (Antigravity shows 0 tokens there against 1.7B in
 * `usage_history`), so it must never be used for spend accounting.
 *
 * Failed rows are kept: a 499 with 348k input tokens really did load the
 * subscription even though nothing was billed. ORR splits "consumed" from
 * "billed" itself and cannot do that if the row is dropped here.
 */
export function projectUsageRow(row: Record<string, unknown>): OrrUsageRow | null {
  const connectionId = text(row.connection_id);
  if (!connectionId) return null;

  return {
    id: int(row.id),
    connectionId,
    provider: text(row.provider),
    model: text(row.model),
    accountLabel: text(row.account_label),
    apiKeyId: text(row.api_key_id),
    apiKeyName: text(row.api_key_name),
    tokensInput: int(row.tokens_input),
    tokensOutput: int(row.tokens_output),
    tokensCacheRead: int(row.tokens_cache_read),
    tokensCacheCreation: int(row.tokens_cache_creation),
    tokensReasoning: int(row.tokens_reasoning),
    success: int(row.success) === 1,
    status: text(row.status),
    usageProvenance: text(row.usage_provenance),
    timestamp: text(row.timestamp),
  };
}

/**
 * Reads `usage_history` rows in a half-open window, restricted to keys ORR synced.
 *
 * `api_keys.machine_id = 'orr-node'` is the marker ORR's IntegrationKeySyncWorker
 * writes. Without this filter the result counts foreign traffic on the same
 * subscription: the `opencode` key alone accounts for 3.31B tokens on Antigravity
 * against 73.6M from ORR keys.
 *
 * The window is half-open `(since, until]` because ORR advances a watermark with
 * a deliberate overlap and relies on `usage_history.id` as the primary key to
 * discard the rows it re-reads.
 */
export function selectUsageWindow(
  since: string,
  until: string,
  limit: number
): Array<Record<string, unknown>> {
  const db = getDbInstance();
  return db
    .prepare(
      `SELECT u.id, u.connection_id, u.provider, u.model, u.account_label,
              u.api_key_id, u.api_key_name,
              u.tokens_input, u.tokens_output, u.tokens_cache_read,
              u.tokens_cache_creation, u.tokens_reasoning,
              u.success, u.status, u.usage_provenance, u.timestamp
         FROM usage_history u
         JOIN api_keys k ON k.id = u.api_key_id
        WHERE k.machine_id = 'orr-node'
          AND u.timestamp > ?
          AND u.timestamp <= ?
        ORDER BY u.timestamp
        LIMIT ?`
    )
    .all(since, until, limit) as Array<Record<string, unknown>>;
}
```

Экспорт подключения к БД — `getDbInstance()` из `src/lib/db/core.ts` (проверено: `usageHistory.ts:11` импортирует именно его: `import { getDbInstance } from "../db/core"`). Добавить import в начале файла:

```ts
import { getDbInstance } from "@/lib/db/core";
```

- [ ] **Step 4: Запустить тест — убедиться, что проходит**

Run: `cd /opt/omniroute/repo && npx vitest run tests/integrations/orrSubscriptionUsage.test.ts`
Expected: PASS (3 tests).

- [ ] **Step 5: Реализовать роут**

```ts
// src/app/api/integrations/usage/route.ts
import { requireOrrNodeToken } from "@/lib/integrations/orrNodeToken";
import { projectUsageRow, selectUsageWindow } from "@/lib/integrations/orrSubscriptionUsage";

/**
 * GET /api/integrations/usage?since=<ISO>&until=<ISO>&limit=<n>
 *
 * Feeds ORR's subscription accounting. Rows come from `usage_history` and are
 * already filtered to keys ORR synced, so ORR never has to guess which traffic
 * is its own.
 *
 * Node-token auth only — the central management policy would reject ORR before
 * the handler runs (see orrNodeToken.ts).
 */
export const dynamic = "force-dynamic";
export const runtime = "nodejs";

const DEFAULT_LIMIT = 1000;
const MAX_LIMIT = 10000;

export async function GET(request: Request) {
  const authError = requireOrrNodeToken(request);
  if (authError) return authError;

  const params = new URL(request.url).searchParams;
  const since = params.get("since");
  const until = params.get("until");

  if (!since || !until) {
    return Response.json(
      { error: { message: "since and until are required", type: "invalid_request" } },
      { status: 400 }
    );
  }

  const requestedLimit = Number.parseInt(params.get("limit") ?? "", 10);
  const limit = Number.isFinite(requestedLimit)
    ? Math.min(Math.max(requestedLimit, 1), MAX_LIMIT)
    : DEFAULT_LIMIT;

  const rows = selectUsageWindow(since, until, limit);
  const projected = rows
    .map((row) => projectUsageRow(row))
    .filter((row): row is NonNullable<typeof row> => row !== null);

  // The watermark advances to the newest timestamp actually read, never to "now":
  // a usage write is deferred on this node and may land up to ~31s after its own
  // timestamp, so a row the caller has not seen yet would be skipped forever.
  const nextSince = projected.length > 0 ? projected[projected.length - 1].timestamp : null;

  return Response.json({ rows: projected, nextSince, fullPage: rows.length === limit });
}
```

⚠️ `fullPage: true` означает «страница неполная» — Collector не должен двигать watermark.

- [ ] **Step 6: Проверить типы и линт**

Run: `cd /opt/omniroute/repo && npm run typecheck && npm run lint`
Expected: no errors.

- [ ] **Step 7: Проверить ручку на ноде**

```bash
TOK=$(grep -h ORR_NODE_TOKEN /opt/omniroute/repo/.env | head -1 | sed 's/^[^=]*=//' | tr -d '"'"'"' \r\n')
curl -s -o /tmp/u.json -w '%{http_code}\n' --max-time 15 \
  -H "Authorization: Bearer $TOK" -H "X-ORR-Node-Token: $TOK" \
  "http://127.0.0.1:20131/api/integrations/usage?since=2026-12-08T00:00:00.000Z&until=2026-12-09T00:00:00.000Z&limit=5"
head -c 900 /tmp/u.json
```
Expected: `200`; у каждой строки есть `connectionId`, `id`, `success`; `nextSince` не null; `fullPage: false`.

- [ ] **Step 8: Сверить сумму с БД ноды**

```bash
python3 - <<'PYEOF'
import sqlite3
c = sqlite3.connect('file:/opt/omniroute/repo/data/storage.sqlite?mode=ro', uri=True)
row = c.execute("""
  select count(*),
         sum(coalesce(u.tokens_input,0)+coalesce(u.tokens_output,0)+coalesce(u.tokens_cache_read,0)
             +coalesce(u.tokens_cache_creation,0)+coalesce(u.tokens_reasoning,0))
  from usage_history u join api_keys k on k.id=u.api_key_id
  where k.machine_id='orr-node' and u.connection_id='f6934940-0aec-423b-9cff-4b394cfd27ec'""").fetchone()
print("minimax orr-node:", row[0], "строк,", row[1], "токенов")
PYEOF
```
Expected: 179 строк, 32 441 235 токенов — совпадает с тем, что отдаёт ручка за то же окно.

- [ ] **Step 9: Commit**

```bash
cd /opt/omniroute/repo
git add src/lib/integrations/orrSubscriptionUsage.ts src/app/api/integrations/usage/route.ts tests/integrations/
git commit -m "feat(integrations): add node-token subscription usage endpoint over usage_history window"
```

---

### Task 2: Деплой форка на ноду

**Files:** нет исходников — операционный шаг.

**Interfaces:**
- Consumes: образ из Task 1.
- Produces: нода отдаёт `/api/integrations/usage`; тег откката `omniroute:rollback-3.8.56`.

- [ ] **Step 1: Проверить чистоту дерева**

```bash
ssh root@31.76.49.2 "cd /opt/omniroute/repo && git status --short && git rev-parse --abbrev-ref HEAD"
```
Expected: пустой `git status`, ветка `release/v3.8.56`.

- [ ] **Step 2: Собрать образ локально**

```powershell
docker build --target runner-web -t omniroute:sub002 `
  --build-arg OMNIROUTE_BUILD_WORKERS=1 `
  --build-arg OMNIROUTE_BUILD_MEMORY_MB=4096 .
```
Expected: `Successfully tagged omniroute:sub002`. При `JavaScript heap out of memory` — поднять `OMNIROUTE_BUILD_MEMORY_MB`, не уменьшать.

- [ ] **Step 3: Пометить текущий образ тегом откката**

```bash
ssh root@31.76.49.2 "docker tag omniroute:v3.8.56 omniroute:rollback-3.8.56 && docker images | grep rollback"
```
Expected: строка `omniroute:rollback-3.8.56`.

- [ ] **Step 4: Передать образ**

```powershell
docker save omniroute:sub002 | gzip -1 | pscp -i "$env:USERPROFILE\.ssh\id_ed25519_opencode" - root@31.76.49.2:/tmp/omni.tar.gz
ssh root@31.76.49.2 "gunzip -c /tmp/omni.tar.gz | docker load && rm /tmp/omni.tar.gz"
```
Expected: `Loaded image: omniroute:sub002`.

- [ ] **Step 5: Взять имя образа из compose**

```bash
ssh root@31.76.49.2 "grep -n 'image:' /opt/omniroute/repo/docker-compose.selfhost.yml | head -5"
```
Expected: увидеть имя (напр. `cheaperinference/omniroute:latest`). **Не полагаться на память.**

- [ ] **Step 6: Тегировать и поднять**

```bash
ssh root@31.76.49.2 "docker tag omniroute:sub002 cheaperinference/omniroute:latest && cd /opt/omniroute/repo && docker compose -f docker-compose.selfhost.yml up -d && sleep 15 && docker ps --format '{{.Names}}|{{.Status}}' | grep omni"
```
Expected: `omniroute|Up ... (healthy)`.

- [ ] **Step 7: Проверить ручку и health**

```bash
TOK=$(grep -h ORR_NODE_TOKEN /opt/omniroute/repo/.env | head -1 | sed 's/^[^=]*=//' | tr -d '"'"'"' \r\n')
curl -s -o /tmp/u.json -w 'usage=%{http_code}\n' --max-time 15 \
  -H "Authorization: Bearer $TOK" -H "X-ORR-Node-Token: $TOK" \
  "http://127.0.0.1:20131/api/integrations/usage?since=2026-12-08T00:00:00.000Z&until=2026-12-09T00:00:00.000Z&limit=2"
curl -s -o /dev/null -w 'health=%{http_code}\n' http://127.0.0.1:20131/api/health
```
Expected: `usage=200`, `health=200`.

- [ ] **Step 8: Проверить, что старый контракт цел**

```bash
TOK=$(grep -h ORR_NODE_TOKEN /opt/omniroute/repo/.env | head -1 | sed 's/^[^=]*=//' | tr -d '"'"'"' \r\n')
curl -s -o /dev/null -w 'with-models=%{http_code}\n' -H "Authorization: Bearer $TOK" http://127.0.0.1:20131/api/integrations/providers/with-models
curl -s -o /dev/null -w 'quota=%{http_code}\n' -H "Authorization: Bearer $TOK" http://127.0.0.1:20131/api/integrations/providers/quota
```
Expected: оба `200`. Любой не-200 → откат.

- [ ] **Step 9: Откат при проблеме**

```bash
ssh root@31.76.49.2 "docker tag omniroute:rollback-3.8.56 cheaperinference/omniroute:latest && cd /opt/omniroute/repo && docker compose -f docker-compose.selfhost.yml up -d && sleep 15 && docker ps --format '{{.Names}}|{{.Status}}' | grep omni"
```
Expected: `omniroute|Up ... (healthy)`.

---

### Task 3: Миграция БД

**Files:**
- Create: `db/migrations/billing/035_subscription_usage.sql`
- Test: `tests/OpenRussiaRouter.BillingService.Tests/Infrastructure/Persistence/BillingRepositoryPostgresTests.cs`

**Interfaces:**
- Consumes: ничего.
- Produces: `billing.subscription_usage`, `billing.subscription_quota_snapshots`, `billing.usage_collection_cursor`, `billing.subscriptions`, `billing.subscription_connections`.

- [ ] **Step 1: Написать падающие тесты**

```csharp
[Fact]
public async Task SubscriptionUsage_DeduplicatesByNodeRowId()
{
    await using var db = await PostgresTestDatabase.StartAsync();
    if (db is null) return;

    await using var connection = await db.OpenConnectionAsync();
    const string insert = """
        insert into billing.subscription_usage
            (usage_history_id, node_id, connection_id, provider, model, account_label,
             tokens_input, tokens_output, tokens_cache_read, tokens_cache_creation,
             tokens_reasoning, success, status, usage_provenance, timestamp_utc)
        values
            (1, 'node-1', 'conn-1', 'minimax', 'MiniMax-M4', 'acc',
             10, 20, 30, 5, 7, true, '200', 'reported', now())
        on conflict (usage_history_id) do nothing;
        """;

    await connection.ExecuteAsync(insert);
    await connection.ExecuteAsync(insert);

    var count = await connection.ExecuteScalarAsync<int>(
        "select count(*) from billing.subscription_usage where usage_history_id = 1;");
    count.Should().Be(1);
}

[Fact]
public async Task SubscriptionUsage_RejectsUnknownProvenance()
{
    await using var db = await PostgresTestDatabase.StartAsync();
    if (db is null) return;

    await using var connection = await db.OpenConnectionAsync();
    var act = () => connection.ExecuteAsync("""
        insert into billing.subscription_usage
            (usage_history_id, node_id, connection_id, provider, model, account_label,
             tokens_input, tokens_output, tokens_cache_read, tokens_cache_creation,
             tokens_reasoning, success, status, usage_provenance, timestamp_utc)
        values
            (2, 'n', 'c', 'p', 'm', 'a', 0, 0, 0, 0, 0, true, '200', 'nonsense', now());
        """);

    await act.Should().ThrowAsync<PostgresException>();
}

[Fact]
public async Task QuotaSnapshots_RejectPercentOutsideRange()
{
    await using var db = await PostgresTestDatabase.StartAsync();
    if (db is null) return;

    await using var connection = await db.OpenConnectionAsync();
    var act = () => connection.ExecuteAsync("""
        insert into billing.subscription_quota_snapshots
            (connection_id, window_key, remaining_percent, reset_at_utc, collected_at_utc)
        values ('c', 'weekly (7d)', 150, now(), now());
        """);

    await act.Should().ThrowAsync<PostgresException>();
}
```

- [ ] **Step 2: Запустить — убедиться, что падает**

Run: `dotnet test tests/OpenRussiaRouter.BillingService.Tests --no-restore -nr:false -m:1 --filter "FullyQualifiedName~SubscriptionUsage|FullyQualifiedName~QuotaSnapshots"`
Expected: FAIL — `relation "billing.subscription_usage" does not exist`.

- [ ] **Step 3: Написать миграцию**

```sql
-- db/migrations/billing/035_subscription_usage.sql
-- SUB-002 (этап 1, MiniMax): фактический расход по подпискам OmniRoute.
-- Источник — usage_history ноды (полный учёт), только ключи machine_id='orr-node'.

-- Одна строка = одна строка usage_history ноды. PK по usage_history_id:
-- перекрытие окон при сборе не создаёт дубль, поэтому двойного учёта нет
-- по построению, без сверки по времени или по совпадению токенов.
create table if not exists billing.subscription_usage (
    usage_history_id      bigint primary key,
    node_id               varchar(64)  not null,
    connection_id         varchar(64)  not null,
    provider              varchar(64)  not null,
    model                 varchar(256) not null,
    account_label         varchar(256),
    api_key_id            varchar(64),
    api_key_name          varchar(256),
    tokens_input          bigint not null,
    tokens_output         bigint not null,
    tokens_cache_read     bigint not null,
    tokens_cache_creation bigint not null default 0,
    tokens_reasoning      bigint not null default 0,
    success               boolean not null,
    status                varchar(32),
    usage_provenance      varchar(32) not null,
    timestamp_utc         timestamptz not null,
    collected_at_utc      timestamptz not null default now(),
    constraint ck_billing_subscription_usage_provenance
        check (usage_provenance in ('reported', 'estimated', 'unknown')),
    constraint ck_billing_subscription_usage_tokens
        check (tokens_input >= 0 and tokens_output >= 0 and tokens_cache_read >= 0
               and tokens_cache_creation >= 0 and tokens_reasoning >= 0)
);

create index if not exists ix_billing_subscription_usage_connection_time
    on billing.subscription_usage (connection_id, timestamp_utc desc);

create index if not exists ix_billing_subscription_usage_connection_success
    on billing.subscription_usage (connection_id, success, timestamp_utc desc);

-- Watermark: до какого момента данные по ноде полны. Хранится в БД, а не в
-- памяти воркера, поэтому рестарт Collector не сбрасывает сбор на начало истории.
create table if not exists billing.usage_collection_cursor (
    node_id        varchar(64) primary key,
    watermark_utc  timestamptz not null,
    updated_at_utc timestamptz not null default now()
);

-- Снапшоты квот. Провайдер отдаёт процент остатка, а не токены: у MiniMax
-- used/total в ответе — это проценты (used 22, total 100), поэтому абсолютный
-- лимит здесь не хранится, а выводится адаптером из дельты.
create table if not exists billing.subscription_quota_snapshots (
    id                bigserial primary key,
    connection_id     varchar(64) not null,
    window_key        varchar(64) not null,
    remaining_percent numeric(6,3) not null,
    reset_at_utc      timestamptz,
    collected_at_utc  timestamptz not null default now(),
    constraint ck_billing_quota_snapshots_percent
        check (remaining_percent >= 0 and remaining_percent <= 100)
);

create index if not exists ix_billing_quota_snapshots_connection_window
    on billing.subscription_quota_snapshots (connection_id, window_key, collected_at_utc desc);

-- Справочник подписок. limit_kind расширяемый: у разных подписок лимит
-- считается по-разному, поэтому формулы в схеме нет.
create table if not exists billing.subscriptions (
    id                varchar(64) primary key,
    vendor            varchar(128) not null,
    plan              varchar(128) not null,
    monthly_price_usd numeric(18, 6) not null,
    limit_kind        varchar(32) not null,
    limit_unit        varchar(32) not null,
    limit_value       numeric(18, 6),
    reset_window      varchar(32),
    starts_at_utc     timestamptz,
    ends_at_utc       timestamptz,
    status            varchar(32) not null,
    created_at_utc    timestamptz not null default now(),
    updated_at_utc    timestamptz not null default now(),
    constraint ck_billing_subscriptions_limit_kind
        check (limit_kind in ('tokens', 'credits', 'usd_allowance', 'rate_limit_window', 'unmetered')),
    constraint ck_billing_subscriptions_status
        check (status in ('active', 'expired', 'disabled')),
    constraint ck_billing_subscriptions_price
        check (monthly_price_usd >= 0)
);

-- Связь connection → subscription отдельной таблицей: привязка может меняться,
-- а историю usage переписывать нельзя.
create table if not exists billing.subscription_connections (
    connection_id   varchar(64) primary key,
    subscription_id varchar(64) not null references billing.subscriptions (id) on delete cascade,
    created_at_utc  timestamptz not null default now(),
    updated_at_utc  timestamptz not null default now()
);

create index if not exists ix_billing_subscription_connections_subscription
    on billing.subscription_connections (subscription_id);
```

- [ ] **Step 4: Запустить тесты — убедиться, что проходят**

Run: `dotnet test tests/OpenRussiaRouter.BillingService.Tests --no-restore -nr:false -m:1 --filter "FullyQualifiedName~SubscriptionUsage|FullyQualifiedName~QuotaSnapshots"`
Expected: PASS (или скип без Docker).

- [ ] **Step 5: Commit**

```bash
git add db/migrations/billing/035_subscription_usage.sql tests/OpenRussiaRouter.BillingService.Tests/Infrastructure/Persistence/BillingRepositoryPostgresTests.cs
git commit -m "feat(billing): add subscription usage ledger, quota snapshots and watermark table"
```

---

### Task 4: Контракты proto

**Files:**
- Modify: `src/OpenRussiaRouter.Contracts/Protos/billing.proto` (RPC после строки 49, сообщения в конец)

**Interfaces:**
- Consumes: ничего.
- Produces: `SubscriptionUsageRow`, `QuotaSnapshot`, RPC `IngestSubscriptionUsage`, `RecordQuotaSnapshots`, `GetUsageWatermark`, `SaveUsageWatermark`, `ListSubscriptions`, `UpsertSubscription`.

- [ ] **Step 1: Добавить RPC**

После `rpc GetDailyStats (...)` (строка 49):

```proto
  rpc IngestSubscriptionUsage (IngestSubscriptionUsageRequest) returns (IngestSubscriptionUsageResponse);
  rpc RecordQuotaSnapshots (RecordQuotaSnapshotsRequest) returns (RecordQuotaSnapshotsResponse);
  rpc GetUsageWatermark (GetUsageWatermarkRequest) returns (GetUsageWatermarkResponse);
  rpc SaveUsageWatermark (SaveUsageWatermarkRequest) returns (SaveUsageWatermarkResponse);
  rpc ListSubscriptions (ListSubscriptionsRequest) returns (ListSubscriptionsResponse);
  rpc UpsertSubscription (UpsertSubscriptionRequest) returns (UpsertSubscriptionResponse);
```

- [ ] **Step 2: Добавить сообщения в конец**

```proto
// Одна строка usage_history ноды OmniRoute, спроецированная на ORR-контракт.
// usage_history_id — суррогатный ключ ноды и PK в billing.subscription_usage:
// перекрытие окон при сборе не создаёт дубль.
message SubscriptionUsageRow {
  int64 usage_history_id = 1;
  string connection_id = 2;
  string provider = 3;
  string model = 4;
  string account_label = 5;
  string api_key_id = 6;
  string api_key_name = 7;
  int64 tokens_input = 8;
  int64 tokens_output = 9;
  int64 tokens_cache_read = 10;
  int64 tokens_cache_creation = 11;
  int64 tokens_reasoning = 12;
  bool success = 13;
  string status = 14;
  string usage_provenance = 15;
  string timestamp_utc = 16;
}

message IngestSubscriptionUsageRequest {
  string node_id = 1;
  repeated SubscriptionUsageRow rows = 2;
}

message IngestSubscriptionUsageResponse {
  bool succeeded = 1;
  int32 inserted = 2;
  int32 duplicates = 3;
  string error_code = 4;
}

message QuotaSnapshot {
  string connection_id = 1;
  string window_key = 2;
  string remaining_percent = 3;
  string reset_at_utc = 4;
}

message RecordQuotaSnapshotsRequest {
  string node_id = 1;
  repeated QuotaSnapshot snapshots = 2;
}

message RecordQuotaSnapshotsResponse {
  bool succeeded = 1;
  int32 inserted = 2;
  string error_code = 3;
}

message GetUsageWatermarkRequest {
  string node_id = 1;
}

message GetUsageWatermarkResponse {
  // Пустая строка = сбор по этой ноде ещё не начинался.
  string watermark_utc = 1;
}

message SaveUsageWatermarkRequest {
  string node_id = 1;
  string watermark_utc = 2;
}

message SaveUsageWatermarkResponse {
  bool succeeded = 1;
  string error_code = 2;
}

message Subscription {
  string id = 1;
  string vendor = 2;
  string plan = 3;
  string monthly_price_usd = 4;
  string limit_kind = 5;
  string limit_unit = 6;
  string limit_value = 7;
  string reset_window = 8;
  string starts_at_utc = 9;
  string ends_at_utc = 10;
  string status = 11;
  repeated string connection_ids = 12;
  // Израсходовано из подписки: все строки наших ключей, включая неуспешные.
  int64 consumed_input = 13;
  int64 consumed_output = 14;
  int64 consumed_cache_read = 15;
  int64 consumed_cache_creation = 16;
  int64 consumed_reasoning = 17;
  int64 consumed_requests = 18;
  // Получено от клиентов: только success=true.
  int64 billed_input = 19;
  int64 billed_output = 20;
  int64 billed_cache_read = 21;
  int64 billed_cache_creation = 22;
  int64 billed_reasoning = 23;
  int64 billed_requests = 24;
  // Квота и оценка ёмкости — интерпретируются адаптером подписки.
  string window_key = 25;
  string remaining_percent = 26;
  string window_reset_at_utc = 27;
  string quota_collected_at_utc = 28;
  string estimated_capacity_tokens = 29;
  bool capacity_is_reliable = 30;
  string capacity_note = 31;
  string data_watermark_utc = 32;
  string last_used_at_utc = 33;
}

message ListSubscriptionsRequest {}

message ListSubscriptionsResponse {
  repeated Subscription subscriptions = 1;
  string error_code = 2;
}

message UpsertSubscriptionRequest {
  string id = 1;
  string vendor = 2;
  string plan = 3;
  string monthly_price_usd = 4;
  string limit_kind = 5;
  string limit_unit = 6;
  string limit_value = 7;
  string reset_window = 8;
  string starts_at_utc = 9;
  string ends_at_utc = 10;
  string status = 11;
  repeated string connection_ids = 12;
}

message UpsertSubscriptionResponse {
  bool succeeded = 1;
  string error_code = 2;
}
```

- [ ] **Step 3: Проверить сборку**

Run: `dotnet build OpenRussiaRouter.sln --no-restore -nr:false -m:1`
Expected: build succeeded.

- [ ] **Step 4: Commit**

```bash
git add src/OpenRussiaRouter.Contracts/Protos/billing.proto
git commit -m "feat(contracts): add subscription usage, quota snapshots and watermark RPCs"
```

---

### Task 5: Общий интерфейс адаптеров и адаптер MiniMax

**Files:**
- Create: `src/OpenRussiaRouter.BillingService/Application/Subscriptions/CapacityEstimate.cs`
- Create: `src/OpenRussiaRouter.BillingService/Application/Subscriptions/ISubscriptionQuotaAdapter.cs`
- Create: `src/OpenRussiaRouter.BillingService/Application/Subscriptions/MiniMaxQuotaAdapter.cs`
- Create: `src/OpenRussiaRouter.BillingService/Application/Subscriptions/UnknownQuotaAdapter.cs`
- Create: `src/OpenRussiaRouter.BillingService/Application/Subscriptions/SubscriptionQuotaAdapterRegistry.cs`
- Test: `tests/OpenRussiaRouter.BillingService.Tests/Application/Subscriptions/MiniMaxQuotaAdapterTests.cs`
- Test: `tests/OpenRussiaRouter.BillingService.Tests/Application/Subscriptions/SubscriptionQuotaAdapterRegistryTests.cs`

**Interfaces:**
- Consumes: `QuotaSnapshotInput` (Task 6), `SubscriptionUsageInput`.
- Produces: `ISubscriptionQuotaAdapter`, `CapacityEstimate`, `SubscriptionQuotaAdapterRegistry`.

⚠️ `QuotaSnapshotInput` определён в Task 6 (`SubscriptionUsageModels.cs`). Порядок: реализовать DTO из Task 6 Step 3 **до** этого шага либо перенести DTO в Task 5. **Не дублировать тип.**

- [ ] **Step 1: Написать падающие тесты адаптера MiniMax**

```csharp
[Fact]
public void CanHandle_AcceptsMiniMaxOnly()
{
    var adapter = new MiniMaxQuotaAdapter();

    adapter.CanHandle("minimax").Should().BeTrue();
    adapter.CanHandle("MiniMax").Should().BeTrue();
    adapter.CanHandle("minimax-code").Should().BeFalse();
    adapter.CanHandle("antigravity").Should().BeFalse();
}

[Fact]
public void Estimate_UsesTightestWindowAndReturnsCapacity()
{
    var adapter = new MiniMaxQuotaAdapter();
    var start = DateTimeOffset.Parse("2026-12-08T10:21:22Z", CultureInfo.InvariantCulture);

    var snapshots = new[]
    {
        new QuotaSnapshotInput("conn-1", "session (5h)", 99m, start.AddHours(3), start),
        new QuotaSnapshotInput("conn-1", "weekly (7d)", 99m, start.AddDays(7), start),
        new QuotaSnapshotInput("conn-1", "session (5h)", 100m, start.AddHours(8), start.AddHours(5)),
        new QuotaSnapshotInput("conn-1", "weekly (7d)", 78m, start.AddDays(7), start.AddHours(12)),
    };

    var estimate = adapter.Estimate("conn-1", snapshots, consumedTokens: 32_441_235);

    // weekly — самое узкое окно (78% против 100% у session).
    estimate.WindowKey.Should().Be("weekly (7d)");
    estimate.RemainingPercent.Should().Be(78m);
    estimate.CapacityIsReliable.Should().BeTrue();
    // 32.44 млн токенов за 21% окна.
    estimate.EstimatedCapacityTokens.Should().BeApproximately(32_441_235m / 0.21m, 1m);
}

[Fact]
public void Estimate_ReturnsNullWhenWindowBarelyUsed()
{
    var adapter = new MiniMaxQuotaAdapter();
    var start = DateTimeOffset.Parse("2026-12-08T10:00:00Z", CultureInfo.InvariantCulture);

    var snapshots = new[]
    {
        new QuotaSnapshotInput("conn-1", "weekly (7d)", 100m, start.AddDays(7), start),
        new QuotaSnapshotInput("conn-1", "weekly (7d)", 99m, start.AddDays(7), start.AddHours(1)),
    };

    var estimate = adapter.Estimate("conn-1", snapshots, consumedTokens: 1000);

    // 1% окна при целочисленном округлении — оценка бессмысленна.
    estimate.CapacityIsReliable.Should().BeFalse();
    estimate.EstimatedCapacityTokens.Should().BeNull();
    estimate.Note.Should().NotBeNullOrWhiteSpace();
}

[Fact]
public void Estimate_ReturnsNullWhenWindowResetBetweenSnapshots()
{
    var adapter = new MiniMaxQuotaAdapter();
    var start = DateTimeOffset.Parse("2026-12-08T10:00:00Z", CultureInfo.InvariantCulture);

    var snapshots = new[]
    {
        new QuotaSnapshotInput("conn-1", "weekly (7d)", 20m, start.AddHours(1), start),
        new QuotaSnapshotInput("conn-1", "weekly (7d)", 100m, start.AddDays(7), start.AddDays(7)),
    };

    var estimate = adapter.Estimate("conn-1", snapshots, consumedTokens: 1_000_000);

    // Окно обнулилось: остаток вырос, дельту считать нельзя.
    estimate.CapacityIsReliable.Should().BeFalse();
    estimate.EstimatedCapacityTokens.Should().BeNull();
}

[Fact]
public void Estimate_ReturnsNullWithoutSnapshots()
{
    var adapter = new MiniMaxQuotaAdapter();

    var estimate = adapter.Estimate("conn-1", [], consumedTokens: 1000);

    estimate.RemainingPercent.Should().BeNull();
    estimate.CapacityIsReliable.Should().BeFalse();
}
```

- [ ] **Step 2: Запустить — убедиться, что падает**

Run: `dotnet test tests/OpenRussiaRouter.BillingService.Tests --no-restore -nr:false -m:1 --filter "FullyQualifiedName~MiniMaxQuotaAdapter"`
Expected: FAIL — типы не существуют.

- [ ] **Step 3: Создать результат оценки и интерфейс**

```csharp
// Application/Subscriptions/CapacityEstimate.cs
namespace OpenRussiaRouter.BillingService.Application.Subscriptions;

/// <summary>
/// Результат интерпретации квоты подписки. Адаптер решает, какое окно
/// ограничивает подписку и можно ли из наблюдаемой дельты вывести ёмкость.
/// </summary>
public sealed record CapacityEstimate(
    string? WindowKey,
    decimal? RemainingPercent,
    DateTimeOffset? WindowResetAtUtc,
    DateTimeOffset? QuotaCollectedAtUtc,
    decimal? EstimatedCapacityTokens,
    bool CapacityIsReliable,
    string? Note);

public static class CapacityEstimates
{
    public static CapacityEstimate Unavailable(string note) =>
        new(null, null, null, null, null, false, note);
}
```

```csharp
// Application/Subscriptions/ISubscriptionQuotaAdapter.cs
using OpenRussiaRouter.BillingService.Application.Services;

namespace OpenRussiaRouter.BillingService.Application.Subscriptions;

/// <summary>
/// Интерпретация квоты одной подписки.
///
/// У разных подписок квота устроена по-разному, и общий код не может это знать:
/// у MiniMax <c>used</c>/<c>total</c> в ответе ноды — это проценты (used 22,
/// total 100), у Antigravity квота помечена <c>isPercentageOnly</c> с нулевыми
/// used/total, у Claude Code лимит — окно с rate limit. Поэтому всё, что
/// зависит от провайдера, живёт в адаптере, а сбор и хранение — общие.
/// </summary>
public interface ISubscriptionQuotaAdapter
{
    /// <summary>Ключ адаптера для диагностики и тестов.</summary>
    string Key { get; }

    /// <summary>Может ли адаптер интерпретировать квоту этого провайдера.</summary>
    bool CanHandle(string provider);

    /// <summary>
    /// Выбирает окно, ограничивающее подписку, и оценивает полную ёмкость
    /// в токенах по наблюдаемой дельте между снапшотами.
    /// </summary>
    CapacityEstimate Estimate(
        string connectionId,
        IReadOnlyList<QuotaSnapshotInput> snapshots,
        long consumedTokens);
}
```

- [ ] **Step 4: Реализовать адаптер MiniMax**

```csharp
// Application/Subscriptions/MiniMaxQuotaAdapter.cs
using OpenRussiaRouter.BillingService.Application.Services;

namespace OpenRussiaRouter.BillingService.Application.Subscriptions;

/// <summary>
/// Квота MiniMax Coding Plan.
///
/// Нода отдаёт <c>remainingPercentage</c> по окнам <c>session (5h)</c> и
/// <c>weekly (7d)</c>, причём <c>used</c>/<c>total</c> — это проценты, а не
/// токены (used 22, total 100). Абсолютный лимит подписки провайдер не отдаёт,
/// поэтому ёмкость выводится из наблюдаемой дельты.
/// </summary>
public sealed class MiniMaxQuotaAdapter : ISubscriptionQuotaAdapter
{
    public string Key => "minimax";

    /// <summary>
    /// Ниже этой доли израсходованного окна оценка не публикуется:
    /// remainingPercentage округлён до целых, и при 1% ошибка кратна самой оценке.
    /// </summary>
    private const decimal MinUsedFraction = 0.05m;

    public bool CanHandle(string provider) =>
        string.Equals(provider, "minimax", StringComparison.OrdinalIgnoreCase);

    public CapacityEstimate Estimate(
        string connectionId,
        IReadOnlyList<QuotaSnapshotInput> snapshots,
        long consumedTokens)
    {
        var mine = snapshots
            .Where(s => string.Equals(s.ConnectionId, connectionId, StringComparison.Ordinal))
            .OrderBy(s => s.CollectedAtUtc)
            .ToList();

        if (mine.Count == 0)
            return CapacityEstimates.Unavailable("Квота от ноды ещё не получена.");

        // Самое узкое окно ограничивает подписку: weekly при 78% против session при 100%.
        var tightest = mine
            .GroupBy(s => s.WindowKey, StringComparer.Ordinal)
            .Select(g => g.OrderBy(s => s.CollectedAtUtc).ToList())
            .OrderBy(g => g[^1].RemainingPercent)
            .First();

        var first = tightest[0];
        var last = tightest[^1];

        if (tightest.Count < 2)
            return new CapacityEstimate(
                last.WindowKey, last.RemainingPercent, last.ResetAtUtc, last.CollectedAtUtc,
                null, false, "Нужен минимум два замера окна.");

        // Окно обнулилось между замерами: остаток вырос, дельта не определена.
        if (last.RemainingPercent > first.RemainingPercent)
            return new CapacityEstimate(
                last.WindowKey, last.RemainingPercent, last.ResetAtUtc, last.CollectedAtUtc,
                null, false, "Окно сбросилось между замерами — ёмкость не выводится.");

        var usedFraction = (first.RemainingPercent - last.RemainingPercent) / 100m;
        if (usedFraction < MinUsedFraction)
            return new CapacityEstimate(
                last.WindowKey, last.RemainingPercent, last.ResetAtUtc, last.CollectedAtUtc,
                null, false,
                $"Окно израсходовано на {usedFraction * 100m:0.#}% — процент округлён до целых, оценка ненадёжна.");

        return new CapacityEstimate(
            last.WindowKey, last.RemainingPercent, last.ResetAtUtc, last.CollectedAtUtc,
            consumedTokens / usedFraction, true,
            $"Оценка по {usedFraction * 100m:0.#}% израсходованного окна {last.WindowKey}.");
    }
}
```

- [ ] **Step 5: Запустить тесты адаптера**

Run: `dotnet test tests/OpenRussiaRouter.BillingService.Tests --no-restore -nr:false -m:1 --filter "FullyQualifiedName~MiniMaxQuotaAdapter"`
Expected: PASS (5 tests).

- [ ] **Step 6: Написать падающий тест реестра**

```csharp
[Fact]
public void Resolve_PicksMiniMaxAdapterForMiniMaxProvider()
{
    var registry = new SubscriptionQuotaAdapterRegistry(
        [new MiniMaxQuotaAdapter(), new UnknownQuotaAdapter()]);

    registry.Resolve("minimax").Key.Should().Be("minimax");
}

[Fact]
public void Resolve_FallsBackToUnknownForUnsupportedProvider()
{
    var registry = new SubscriptionQuotaAdapterRegistry(
        [new MiniMaxQuotaAdapter(), new UnknownQuotaAdapter()]);

    registry.Resolve("antigravity").Key.Should().Be("unknown");
}
```

- [ ] **Step 7: Запустить — убедиться, что падает**

Run: `dotnet test tests/OpenRussiaRouter.BillingService.Tests --no-restore -nr:false -m:1 --filter "FullyQualifiedName~SubscriptionQuotaAdapterRegistry"`
Expected: FAIL — `SubscriptionQuotaAdapterRegistry` не существует.

- [ ] **Step 8: Реализовать заглушку и реестр**

```csharp
// Application/Subscriptions/UnknownQuotaAdapter.cs
using OpenRussiaRouter.BillingService.Application.Services;

namespace OpenRussiaRouter.BillingService.Application.Subscriptions;

/// <summary>
/// Заглушка для подписок, адаптер которых ещё не написан. Возвращает «данных нет»
/// и никогда не выдумывает ёмкость: до появления адаптера страница показывает
/// фактический расход, но не проценты и не оценку.
/// </summary>
public sealed class UnknownQuotaAdapter : ISubscriptionQuotaAdapter
{
    public string Key => "unknown";

    public bool CanHandle(string provider) => true;

    public CapacityEstimate Estimate(
        string connectionId, IReadOnlyList<QuotaSnapshotInput> snapshots, long consumedTokens) =>
        CapacityEstimates.Unavailable("Адаптер для этого провайдера не реализован.");
}
```

```csharp
// Application/Subscriptions/SubscriptionQuotaAdapterRegistry.cs
namespace OpenRussiaRouter.BillingService.Application.Subscriptions;

public sealed class SubscriptionQuotaAdapterRegistry
{
    private readonly IReadOnlyList<ISubscriptionQuotaAdapter> adapters;
    private readonly UnknownQuotaAdapter fallback = new();

    public SubscriptionQuotaAdapterRegistry(IEnumerable<ISubscriptionQuotaAdapter> adapters) =>
        this.adapters = adapters.ToList();

    public ISubscriptionQuotaAdapter Resolve(string provider) =>
        adapters.FirstOrDefault(a => a.CanHandle(provider)) ?? fallback;
}
```

⚠️ Порядок регистрации важен: `UnknownQuotaAdapter.CanHandle` всегда `true`, поэтому он должен быть последним. В DI регистрировать адаптеры **до** `UnknownQuotaAdapter`.

- [ ] **Step 9: Запустить тесты реестра**

Run: `dotnet test tests/OpenRussiaRouter.BillingService.Tests --no-restore -nr:false -m:1 --filter "FullyQualifiedName~SubscriptionQuotaAdapterRegistry"`
Expected: PASS (2 tests).

- [ ] **Step 10: Commit**

```bash
git add src/OpenRussiaRouter.BillingService/Application/Subscriptions tests/OpenRussiaRouter.BillingService.Tests/Application/Subscriptions
git commit -m "feat(billing): add subscription quota adapter interface with MiniMax implementation"
```

---

### Task 6: Billing — приём строк, watermark, агрегаты

**Files:**
- Create: `src/OpenRussiaRouter.BillingService/Application/Services/SubscriptionUsageModels.cs`
- Modify: `src/OpenRussiaRouter.BillingService/Application/Services/IBillingRepository.cs`
- Modify: `src/OpenRussiaRouter.BillingService/Application/Services/BillingApplicationService.cs`
- Modify: `src/OpenRussiaRouter.BillingService/Infrastructure/Repository/BillingRepository.Usage.cs`
- Modify: `src/OpenRussiaRouter.BillingService/Infrastructure/Repository/InMemoryBillingRepository.cs`
- Modify: `src/OpenRussiaRouter.BillingService/Infrastructure/Grpc/GrpcBillingService.cs`
- Modify: `src/OpenRussiaRouter.BillingService/Infrastructure/Auth/ServiceAuthInterceptor.cs`
- Modify: `src/OpenRussiaRouter.BillingService/Infrastructure/Startup/Startup.cs`
- Modify: `src/OpenRussiaRouter.BillingService/appsettings.json`
- Test: `tests/OpenRussiaRouter.BillingService.Tests/Application/BillingApplicationServiceTests.cs`
- Test: `tests/OpenRussiaRouter.BillingService.Tests/Application/GrpcBillingServiceIntegrationTests.cs`

**Interfaces:**
- Consumes: таблицы из Task 3; proto из Task 4; адаптеры из Task 5.
- Produces: `SubscriptionUsageInput`, `QuotaSnapshotInput`, `SubscriptionRawData`, `SubscriptionSummary`, `IngestSubscriptionUsageResult`.

- [ ] **Step 1: Написать падающие тесты**

```csharp
[Fact]
public async Task IngestSubscriptionUsageAsync_DeduplicatesRepeatedRows()
{
    var repository = new InMemoryBillingRepository();
    var service = CreateService(repository);

    var row = new SubscriptionUsageInput(
        UsageHistoryId: 1, ConnectionId: "conn-1", Provider: "minimax", Model: "MiniMax-M4",
        AccountLabel: "acc", ApiKeyId: "k", ApiKeyName: "n",
        TokensInput: 100, TokensOutput: 200, TokensCacheRead: 300,
        TokensCacheCreation: 0, TokensReasoning: 0,
        Success: true, Status: "200", UsageProvenance: "reported",
        TimestampUtc: DateTimeOffset.UtcNow);

    var first = await service.IngestSubscriptionUsageAsync("node-1", [row], CancellationToken.None);
    var second = await service.IngestSubscriptionUsageAsync("node-1", [row], CancellationToken.None);

    first.Inserted.Should().Be(1);
    second.Inserted.Should().Be(0);
    second.Duplicates.Should().Be(1);
}

[Fact]
public async Task Watermark_RoundTripsAndNeverMovesBackward()
{
    var repository = new InMemoryBillingRepository();
    var service = CreateService(repository);
    var start = DateTimeOffset.Parse("2026-12-08T10:00:00Z", CultureInfo.InvariantCulture);

    (await service.GetUsageWatermarkAsync("node-1", CancellationToken.None)).Should().BeNull();

    await service.SaveUsageWatermarkAsync("node-1", start, CancellationToken.None);
    await service.SaveUsageWatermarkAsync("node-1", start.AddHours(-5), CancellationToken.None);

    // Опоздавший воркер не должен уменьшать watermark.
    (await service.GetUsageWatermarkAsync("node-1", CancellationToken.None)).Should().Be(start);
}

[Fact]
public async Task ListSubscriptionsAsync_SplitsConsumedFromBilled()
{
    var repository = new InMemoryBillingRepository();
    var service = CreateService(repository);

    await service.UpsertSubscriptionAsync(new UpsertSubscriptionInput(
        "sub-minimax", "MiniMax", "Coding Plan", 0m, "rate_limit_window", "window", null, null,
        null, null, "active", ["conn-1"]), CancellationToken.None);

    await service.IngestSubscriptionUsageAsync("node-1",
    [
        new SubscriptionUsageInput(1, "conn-1", "minimax", "M", "a", "k", "n",
            100, 200, 300, 0, 0, Success: true, "200", "reported", DateTimeOffset.UtcNow),
        new SubscriptionUsageInput(2, "conn-1", "minimax", "M", "a", "k", "n",
            348521, 7922, 0, 0, 0, Success: false, "499", "reported", DateTimeOffset.UtcNow)
    ], CancellationToken.None);

    var sub = (await service.ListSubscriptionsAsync(CancellationToken.None)).Single();

    sub.ConsumedInput.Should().Be(100 + 348521);
    sub.ConsumedRequests.Should().Be(2);
    sub.BilledInput.Should().Be(100);
    sub.BilledRequests.Should().Be(1);
}

[Fact]
public async Task ListSubscriptionsAsync_UsesMiniMaxAdapterForMiniMaxProvider()
{
    var repository = new InMemoryBillingRepository();
    var service = CreateService(repository);
    var start = DateTimeOffset.Parse("2026-12-08T10:21:22Z", CultureInfo.InvariantCulture);

    await service.UpsertSubscriptionAsync(new UpsertSubscriptionInput(
        "sub-minimax", "MiniMax", "Coding Plan", 0m, "rate_limit_window", "window", null, null,
        null, null, "active", ["conn-1"]), CancellationToken.None);

    await service.RecordQuotaSnapshotsAsync("node-1",
    [
        new QuotaSnapshotInput("conn-1", "weekly (7d)", 99m, start.AddDays(7), start),
        new QuotaSnapshotInput("conn-1", "weekly (7d)", 78m, start.AddDays(7), start.AddHours(12))
    ], CancellationToken.None);

    await service.IngestSubscriptionUsageAsync("node-1",
    [
        new SubscriptionUsageInput(1, "conn-1", "minimax", "M", "a", "k", "n",
            1_000_000, 1_000_000, 1_000_000, 0, 0, true, "200", "reported", start.AddHours(1))
    ], CancellationToken.None);

    var sub = (await service.ListSubscriptionsAsync(CancellationToken.None)).Single();

    sub.WindowKey.Should().Be("weekly (7d)");
    sub.RemainingPercent.Should().Be(78m);
    sub.CapacityIsReliable.Should().BeTrue();
    sub.EstimatedCapacityTokens.Should().NotBeNull();
}

[Fact]
public async Task ListSubscriptionsAsync_ReportsUnavailableForUnsupportedProvider()
{
    var repository = new InMemoryBillingRepository();
    var service = CreateService(repository);

    await service.UpsertSubscriptionAsync(new UpsertSubscriptionInput(
        "sub-ag", "Google", "Antigravity Pro", 0m, "rate_limit_window", "window", null, null,
        null, null, "active", ["conn-ag"]), CancellationToken.None);

    await service.RecordQuotaSnapshotsAsync("node-1",
        [new QuotaSnapshotInput("conn-ag", "gemini_weekly", 50m, null, DateTimeOffset.UtcNow)],
        CancellationToken.None);

    await service.IngestSubscriptionUsageAsync("node-1",
    [
        new SubscriptionUsageInput(1, "conn-ag", "antigravity", "M", "a", "k", "n",
            10, 20, 30, 0, 0, true, "200", "reported", DateTimeOffset.UtcNow)
    ], CancellationToken.None);

    var sub = (await service.ListSubscriptionsAsync(CancellationToken.None)).Single();

    // Расход виден всегда; проценты и ёмкость — только когда есть адаптер.
    sub.ConsumedInput.Should().Be(10);
    sub.CapacityIsReliable.Should().BeFalse();
    sub.EstimatedCapacityTokens.Should().BeNull();
    sub.CapacityNote.Should().Contain("не реализован");
}
```

- [ ] **Step 2: Запустить — убедиться, что падает**

Run: `dotnet test tests/OpenRussiaRouter.BillingService.Tests --no-restore -nr:false -m:1 --filter "FullyQualifiedName~Subscription|FullyQualifiedName~Watermark"`
Expected: FAIL — типы не существуют.

- [ ] **Step 3: Создать DTO**

```csharp
// Application/Services/SubscriptionUsageModels.cs
namespace OpenRussiaRouter.BillingService.Application.Services;

public sealed record SubscriptionUsageInput(
    long UsageHistoryId,
    string ConnectionId,
    string Provider,
    string Model,
    string? AccountLabel,
    string? ApiKeyId,
    string? ApiKeyName,
    long TokensInput,
    long TokensOutput,
    long TokensCacheRead,
    long TokensCacheCreation,
    long TokensReasoning,
    bool Success,
    string? Status,
    string UsageProvenance,
    DateTimeOffset TimestampUtc);

public sealed record QuotaSnapshotInput(
    string ConnectionId,
    string WindowKey,
    decimal RemainingPercent,
    DateTimeOffset? ResetAtUtc,
    DateTimeOffset CollectedAtUtc);

public sealed record IngestSubscriptionUsageResult(int Inserted, int Duplicates);

public sealed record UpsertSubscriptionInput(
    string Id,
    string Vendor,
    string Plan,
    decimal MonthlyPriceUsd,
    string LimitKind,
    string LimitUnit,
    decimal? LimitValue,
    string? ResetWindow,
    DateTimeOffset? StartsAtUtc,
    DateTimeOffset? EndsAtUtc,
    string Status,
    IReadOnlyList<string> ConnectionIds);

/// <summary>Сырые данные подписки; интерпретацию квоты делает фасад через адаптер.</summary>
public sealed record SubscriptionRawData(
    string Id, string Vendor, string Plan, decimal MonthlyPriceUsd, string LimitKind,
    string LimitUnit, decimal? LimitValue, string? ResetWindow, DateTimeOffset? StartsAtUtc,
    DateTimeOffset? EndsAtUtc, string Status, IReadOnlyList<string> ConnectionIds,
    string Provider,
    long ConsumedInput, long ConsumedOutput, long ConsumedCacheRead, long ConsumedCacheCreation,
    long ConsumedReasoning, long ConsumedRequests,
    long BilledInput, long BilledOutput, long BilledCacheRead, long BilledCacheCreation,
    long BilledReasoning, long BilledRequests,
    IReadOnlyList<QuotaSnapshotInput> Snapshots,
    DateTimeOffset? DataWatermarkUtc, DateTimeOffset? LastUsedAtUtc);

public sealed record SubscriptionSummary(
    string Id,
    string Vendor,
    string Plan,
    decimal MonthlyPriceUsd,
    string LimitKind,
    string LimitUnit,
    decimal? LimitValue,
    string? ResetWindow,
    DateTimeOffset? StartsAtUtc,
    DateTimeOffset? EndsAtUtc,
    string Status,
    IReadOnlyList<string> ConnectionIds,
    string Provider,
    long ConsumedInput,
    long ConsumedOutput,
    long ConsumedCacheRead,
    long ConsumedCacheCreation,
    long ConsumedReasoning,
    long ConsumedRequests,
    long BilledInput,
    long BilledOutput,
    long BilledCacheRead,
    long BilledCacheCreation,
    long BilledReasoning,
    long BilledRequests,
    string? WindowKey,
    decimal? RemainingPercent,
    DateTimeOffset? WindowResetAtUtc,
    DateTimeOffset? QuotaCollectedAtUtc,
    decimal? EstimatedCapacityTokens,
    bool CapacityIsReliable,
    string? CapacityNote,
    DateTimeOffset? DataWatermarkUtc,
    DateTimeOffset? LastUsedAtUtc);

public static class SubscriptionLimitKinds
{
    public const string Tokens = "tokens";
    public const string Credits = "credits";
    public const string UsdAllowance = "usd_allowance";
    public const string RateLimitWindow = "rate_limit_window";
    public const string Unmetered = "unmetered";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    { Tokens, Credits, UsdAllowance, RateLimitWindow, Unmetered };
}

public static class SubscriptionStatuses
{
    public const string Active = "active";
    public const string Expired = "expired";
    public const string Disabled = "disabled";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    { Active, Expired, Disabled };
}
```

⚠️ `SubscriptionUsageModels.cs` — в namespace `Application.Services`, адаптеры — в `Application.Subscriptions` (с `using ...Application.Services;`). Циклической зависимости нет: адаптеры зависят от DTO, DTO ни от чего.

- [ ] **Step 4: Добавить сигнатуры в `IBillingRepository`**

```csharp
Task<(int Inserted, int Duplicates)> InsertSubscriptionUsageAsync(
    string nodeId, IReadOnlyList<SubscriptionUsageInput> rows, CancellationToken ct);

Task<int> InsertQuotaSnapshotsAsync(IReadOnlyList<QuotaSnapshotInput> snapshots, CancellationToken ct);

Task<DateTimeOffset?> GetUsageWatermarkAsync(string nodeId, CancellationToken ct);

Task SaveUsageWatermarkAsync(string nodeId, DateTimeOffset watermarkUtc, CancellationToken ct);

Task UpsertSubscriptionAsync(UpsertSubscriptionInput input, CancellationToken ct);

Task<IReadOnlyList<SubscriptionRawData>> ListSubscriptionsRawAsync(CancellationToken ct);
```

- [ ] **Step 5: Реализовать вставку и watermark в PG-репозитории**

```csharp
public async Task<(int Inserted, int Duplicates)> InsertSubscriptionUsageAsync(
    string nodeId, IReadOnlyList<SubscriptionUsageInput> rows, CancellationToken ct)
{
    if (rows.Count == 0) return (0, 0);

    await using var connection = await connectionFactory.OpenAsync(ct).ConfigureAwait(false);
    await using var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

    var inserted = 0;
    var duplicates = 0;

    foreach (var row in rows)
    {
        // ON CONFLICT DO NOTHING по PK usage_history_id: перекрытие окон при сборе
        // не создаёт дубль, поэтому двойного учёта нет по построению.
        var id = await connection.ExecuteScalarAsync<long?>(new CommandDefinition(
            """
            insert into billing.subscription_usage
                (usage_history_id, node_id, connection_id, provider, model, account_label,
                 api_key_id, api_key_name, tokens_input, tokens_output, tokens_cache_read,
                 tokens_cache_creation, tokens_reasoning, success, status, usage_provenance,
                 timestamp_utc)
            values
                (@UsageHistoryId, @NodeId, @ConnectionId, @Provider, @Model, @AccountLabel,
                 @ApiKeyId, @ApiKeyName, @TokensInput, @TokensOutput, @TokensCacheRead,
                 @TokensCacheCreation, @TokensReasoning, @Success, @Status, @UsageProvenance,
                 @TimestampUtc)
            on conflict (usage_history_id) do nothing
            returning usage_history_id;
            """,
            new
            {
                row.UsageHistoryId, NodeId = nodeId, row.ConnectionId, row.Provider, row.Model,
                row.AccountLabel, row.ApiKeyId, row.ApiKeyName, row.TokensInput, row.TokensOutput,
                row.TokensCacheRead, row.TokensCacheCreation, row.TokensReasoning, row.Success,
                row.Status, row.UsageProvenance, row.TimestampUtc
            },
            transaction, cancellationToken: ct)).ConfigureAwait(false);

        if (id is not null) inserted++; else duplicates++;
    }

    await transaction.CommitAsync(ct).ConfigureAwait(false);
    return (inserted, duplicates);
}

public async Task<int> InsertQuotaSnapshotsAsync(
    IReadOnlyList<QuotaSnapshotInput> snapshots, CancellationToken ct)
{
    if (snapshots.Count == 0) return 0;

    await using var connection = await connectionFactory.OpenAsync(ct).ConfigureAwait(false);
    var inserted = 0;

    foreach (var snapshot in snapshots)
    {
        // Снапшот пишется только если такого же значения не было последнюю минуту:
        // повторный цикл сбора иначе накапливал бы дубли и путал оценку ёмкости.
        inserted += await connection.ExecuteAsync(new CommandDefinition(
            """
            insert into billing.subscription_quota_snapshots
                (connection_id, window_key, remaining_percent, reset_at_utc, collected_at_utc)
            select @ConnectionId, @WindowKey, @RemainingPercent, @ResetAtUtc, @CollectedAtUtc
            where not exists (
                select 1 from billing.subscription_quota_snapshots s
                where s.connection_id = @ConnectionId
                  and s.window_key = @WindowKey
                  and s.remaining_percent = @RemainingPercent
                  and s.collected_at_utc > @CollectedAtUtc - interval '1 minute'
            );
            """,
            new
            {
                snapshot.ConnectionId, snapshot.WindowKey, snapshot.RemainingPercent,
                snapshot.ResetAtUtc, snapshot.CollectedAtUtc
            },
            cancellationToken: ct)).ConfigureAwait(false);
    }

    return inserted;
}

public async Task<DateTimeOffset?> GetUsageWatermarkAsync(string nodeId, CancellationToken ct)
{
    await using var connection = await connectionFactory.OpenAsync(ct).ConfigureAwait(false);
    return await connection.ExecuteScalarAsync<DateTimeOffset?>(new CommandDefinition(
        "select watermark_utc from billing.usage_collection_cursor where node_id = @nodeId;",
        new { nodeId }, cancellationToken: ct)).ConfigureAwait(false);
}

public async Task SaveUsageWatermarkAsync(string nodeId, DateTimeOffset watermarkUtc, CancellationToken ct)
{
    await using var connection = await connectionFactory.OpenAsync(ct).ConfigureAwait(false);
    await connection.ExecuteAsync(new CommandDefinition(
        """
        insert into billing.usage_collection_cursor (node_id, watermark_utc, updated_at_utc)
        values (@nodeId, @watermarkUtc, now())
        on conflict (node_id) do update set
            watermark_utc  = greatest(billing.usage_collection_cursor.watermark_utc, excluded.watermark_utc),
            updated_at_utc = now();
        """,
        new { nodeId, watermarkUtc }, cancellationToken: ct)).ConfigureAwait(false);
}
```

⚠️ `greatest(...)` — опоздавший воркер не уменьшает watermark.

- [ ] **Step 6: Реализовать сырые данные подписки**

```csharp
public async Task<IReadOnlyList<SubscriptionRawData>> ListSubscriptionsRawAsync(CancellationToken ct)
{
    await using var connection = await connectionFactory.OpenAsync(ct).ConfigureAwait(false);

    var subs = await connection.QueryAsync<SubscriptionRow>(new CommandDefinition(
        """
        select id as Id, vendor as Vendor, plan as Plan, monthly_price_usd as MonthlyPriceUsd,
               limit_kind as LimitKind, limit_unit as LimitUnit, limit_value as LimitValue,
               reset_window as ResetWindow, starts_at_utc as StartsAtUtc, ends_at_utc as EndsAtUtc,
               status as Status
        from billing.subscriptions order by vendor, plan, id;
        """, cancellationToken: ct)).ConfigureAwait(false);

    var connections = (await connection.QueryAsync<(string ConnectionId, string SubscriptionId)>(
        new CommandDefinition(
            "select connection_id as ConnectionId, subscription_id as SubscriptionId from billing.subscription_connections;",
            cancellationToken: ct)).ConfigureAwait(false))
        .GroupBy(c => c.SubscriptionId, StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => g.Select(c => c.ConnectionId).ToList(), StringComparer.Ordinal);

    var watermarks = (await connection.QueryAsync<(string NodeId, DateTimeOffset WatermarkUtc)>(
        new CommandDefinition(
            "select node_id as NodeId, watermark_utc as WatermarkUtc from billing.usage_collection_cursor;",
            cancellationToken: ct)).ConfigureAwait(false))
        .ToDictionary(w => w.NodeId, w => w.WatermarkUtc, StringComparer.Ordinal);

    DateTimeOffset? watermark = watermarks.Count > 0 ? watermarks.Values.Min() : null;
    var result = new List<SubscriptionRawData>();

    foreach (var sub in subs)
    {
        var ids = connections.TryGetValue(sub.Id, out var list) ? list : [];
        if (ids.Count == 0)
        {
            result.Add(EmptyRaw(sub, [], watermark));
            continue;
        }

        var usage = await connection.QuerySingleAsync<UsageAggregateRow>(new CommandDefinition(
            """
            select coalesce(sum(tokens_input), 0)          as ConsumedInput,
                   coalesce(sum(tokens_output), 0)         as ConsumedOutput,
                   coalesce(sum(tokens_cache_read), 0)     as ConsumedCacheRead,
                   coalesce(sum(tokens_cache_creation), 0) as ConsumedCacheCreation,
                   coalesce(sum(tokens_reasoning), 0)      as ConsumedReasoning,
                   count(*)                                 as ConsumedRequests,
                   coalesce(sum(tokens_input) filter (where success), 0)          as BilledInput,
                   coalesce(sum(tokens_output) filter (where success), 0)         as BilledOutput,
                   coalesce(sum(tokens_cache_read) filter (where success), 0)     as BilledCacheRead,
                   coalesce(sum(tokens_cache_creation) filter (where success), 0) as BilledCacheCreation,
                   coalesce(sum(tokens_reasoning) filter (where success), 0)      as BilledReasoning,
                   count(*) filter (where success)                               as BilledRequests,
                   max(timestamp_utc)                                            as LastUsedAtUtc,
                   (array_agg(distinct provider))[1]                             as Provider
            from billing.subscription_usage
            where connection_id = any(@ids);
            """, new { ids }, cancellationToken: ct)).ConfigureAwait(false);

        var snapshots = (await connection.QueryAsync<QuotaSnapshotRow>(new CommandDefinition(
            """
            select connection_id as ConnectionId, window_key as WindowKey,
                   remaining_percent as RemainingPercent, reset_at_utc as ResetAtUtc,
                   collected_at_utc as CollectedAtUtc
            from billing.subscription_quota_snapshots
            where connection_id = any(@ids)
            order by collected_at_utc;
            """, new { ids }, cancellationToken: ct)).ConfigureAwait(false))
            .Select(s => new QuotaSnapshotInput(
                s.ConnectionId, s.WindowKey, s.RemainingPercent, s.ResetAtUtc, s.CollectedAtUtc))
            .ToList();

        result.Add(new SubscriptionRawData(
            sub.Id, sub.Vendor, sub.Plan, sub.MonthlyPriceUsd, sub.LimitKind, sub.LimitUnit,
            sub.LimitValue, sub.ResetWindow, sub.StartsAtUtc, sub.EndsAtUtc, sub.Status,
            ids, usage.Provider ?? "unknown",
            usage.ConsumedInput, usage.ConsumedOutput, usage.ConsumedCacheRead,
            usage.ConsumedCacheCreation, usage.ConsumedReasoning, usage.ConsumedRequests,
            usage.BilledInput, usage.BilledOutput, usage.BilledCacheRead,
            usage.BilledCacheCreation, usage.BilledReasoning, usage.BilledRequests,
            snapshots, watermark, usage.LastUsedAtUtc));
    }

    return result;
}
```

⚠️ Dapper **не** мапит snake_case автоматически: в проекте нет `DefaultTypeMap.MatchNamesWithUnderscores`. Маппинг делается **SQL-алиасами** (`request_id as RequestId` — см. `UsageSelectSql` в `BillingRepository.cs:64`), поэтому все SELECT'ы выше уже с PascalCase-алиасами. Row-классы `SubscriptionRow`, `UsageAggregateRow`, `QuotaSnapshotRow` — **PascalCase-свойства**, положить в `Infrastructure/Persistence/` рядом с существующими `*Entity` (паттерн: entity-классы там, `BillingPersistenceMapper` переводит entity ↔ domain; для read-only агрегатов можно без mapper'а, если использовать row-классы напрямую).

- [ ] **Step 7: Реализовать фасад с адаптерами**

```csharp
// BillingApplicationService.cs
private readonly SubscriptionQuotaAdapterRegistry quotaAdapters;

public async Task<IngestSubscriptionUsageResult> IngestSubscriptionUsageAsync(
    string nodeId, IReadOnlyList<SubscriptionUsageInput> rows, CancellationToken ct = default)
{
    if (string.IsNullOrWhiteSpace(nodeId)) throw new ArgumentException("Node id is required.", nameof(nodeId));
    ArgumentNullException.ThrowIfNull(rows);

    var (inserted, duplicates) = await repository
        .InsertSubscriptionUsageAsync(nodeId, rows, ct).ConfigureAwait(false);

    logger.LogInformation(
        "Ingested subscription usage from {NodeId}: {Inserted} inserted, {Duplicates} duplicates",
        nodeId, inserted, duplicates);

    return new IngestSubscriptionUsageResult(inserted, duplicates);
}

public Task<int> RecordQuotaSnapshotsAsync(
    string nodeId, IReadOnlyList<QuotaSnapshotInput> snapshots, CancellationToken ct = default)
{
    if (string.IsNullOrWhiteSpace(nodeId)) throw new ArgumentException("Node id is required.", nameof(nodeId));
    return repository.InsertQuotaSnapshotsAsync(snapshots, ct);
}

public Task<DateTimeOffset?> GetUsageWatermarkAsync(string nodeId, CancellationToken ct = default) =>
    repository.GetUsageWatermarkAsync(nodeId, ct);

public Task SaveUsageWatermarkAsync(string nodeId, DateTimeOffset watermarkUtc, CancellationToken ct = default) =>
    repository.SaveUsageWatermarkAsync(nodeId, watermarkUtc, ct);

public async Task UpsertSubscriptionAsync(UpsertSubscriptionInput input, CancellationToken ct = default)
{
    ArgumentNullException.ThrowIfNull(input);
    if (string.IsNullOrWhiteSpace(input.Id)) throw new ArgumentException("Subscription id is required.", nameof(input));
    if (string.IsNullOrWhiteSpace(input.Vendor)) throw new ArgumentException("Vendor is required.", nameof(input));
    if (string.IsNullOrWhiteSpace(input.Plan)) throw new ArgumentException("Plan is required.", nameof(input));
    if (input.MonthlyPriceUsd < 0) throw new ArgumentException("Subscription price must be >= 0.", nameof(input));
    if (!SubscriptionLimitKinds.All.Contains(input.LimitKind))
        throw new ArgumentException($"Unknown limit_kind '{input.LimitKind}'.", nameof(input));
    if (!SubscriptionStatuses.All.Contains(input.Status))
        throw new ArgumentException($"Unknown status '{input.Status}'.", nameof(input));

    await repository.UpsertSubscriptionAsync(input, ct).ConfigureAwait(false);
}

public async Task<IReadOnlyList<SubscriptionSummary>> ListSubscriptionsAsync(CancellationToken ct = default)
{
    var raw = await repository.ListSubscriptionsRawAsync(ct).ConfigureAwait(false);

    return raw.Select(r =>
    {
        var adapter = quotaAdapters.Resolve(r.Provider);
        var consumedTotal = r.ConsumedInput + r.ConsumedOutput + r.ConsumedCacheRead
                            + r.ConsumedCacheCreation + r.ConsumedReasoning;
        var estimate = adapter.Estimate(
            r.ConnectionIds.FirstOrDefault() ?? string.Empty, r.Snapshots, consumedTotal);

        return new SubscriptionSummary(
            r.Id, r.Vendor, r.Plan, r.MonthlyPriceUsd, r.LimitKind, r.LimitUnit, r.LimitValue,
            r.ResetWindow, r.StartsAtUtc, r.EndsAtUtc, r.Status, r.ConnectionIds, r.Provider,
            r.ConsumedInput, r.ConsumedOutput, r.ConsumedCacheRead, r.ConsumedCacheCreation,
            r.ConsumedReasoning, r.ConsumedRequests,
            r.BilledInput, r.BilledOutput, r.BilledCacheRead, r.BilledCacheCreation,
            r.BilledReasoning, r.BilledRequests,
            estimate.WindowKey, estimate.RemainingPercent, estimate.WindowResetAtUtc,
            estimate.QuotaCollectedAtUtc, estimate.EstimatedCapacityTokens,
            estimate.CapacityIsReliable, estimate.Note,
            r.DataWatermarkUtc, r.LastUsedAtUtc);
    }).ToList();
}
```

⚠️ Конструктор `BillingApplicationService` уже принимает 8 параметров (последние 4 опциональные). В тестах 18 мест `new BillingApplicationService(...)` (5 файлов: `GrpcBillingServiceTests` 11, `BillingApplicationServiceTests` 3, `ProductAnalyticsEmissionTests` 2, `PaymentRecoveryTests` 1, `PaymentApplicationServiceTests` 1). Чтобы **не трогать эти 18 мест**, сделать `quotaAdapters` опциональным девятым параметром с fallback на `UnknownQuotaAdapter`:

```csharp
public sealed partial class BillingApplicationService(
    IBillingRepository repository,
    IUsageCostCalculator usageCostCalculator,
    IOptions<BillingPaginationOptions> paginationOptions,
    ILogger<BillingApplicationService> logger,
    FxQuoteService? fxQuoteService = null,
    IOptions<PaymentOptions>? paymentOptions = null,
    IProductAnalytics? productAnalytics = null,
    ITelegramBotNotifier? telegramBotNotifier = null,
    SubscriptionQuotaAdapterRegistry? quotaAdapters = null)
{
    private readonly SubscriptionQuotaAdapterRegistry _quotaAdapters =
        quotaAdapters ?? new SubscriptionQuotaAdapterRegistry([new UnknownQuotaAdapter()]);
    // ... фасад использует _quotaAdapters, а не параметр
}
```

Новые тесты на MiniMax-адаптер передают registry явно (`CreateService(repository, registry)`), а старые 18 мест остаются без изменений — фасад в них работает через `UnknownQuotaAdapter`.

- [ ] **Step 8: Реализовать в `InMemoryBillingRepository`**

```csharp
private readonly Dictionary<long, SubscriptionUsageInput> subscriptionUsage = new();
private readonly Dictionary<string, UpsertSubscriptionInput> subscriptions = new(StringComparer.Ordinal);
private readonly List<QuotaSnapshotInput> quotaSnapshots = [];
private readonly Dictionary<string, DateTimeOffset> watermarks = new(StringComparer.Ordinal);

public Task<(int Inserted, int Duplicates)> InsertSubscriptionUsageAsync(
    string nodeId, IReadOnlyList<SubscriptionUsageInput> rows, CancellationToken ct)
{
    var inserted = 0;
    var duplicates = 0;
    foreach (var row in rows)
    {
        if (subscriptionUsage.TryAdd(row.UsageHistoryId, row)) inserted++;
        else duplicates++;
    }
    return Task.FromResult((inserted, duplicates));
}

public Task<int> InsertQuotaSnapshotsAsync(IReadOnlyList<QuotaSnapshotInput> snapshots, CancellationToken ct)
{
    quotaSnapshots.AddRange(snapshots);
    return Task.FromResult(snapshots.Count);
}

public Task<DateTimeOffset?> GetUsageWatermarkAsync(string nodeId, CancellationToken ct) =>
    Task.FromResult(watermarks.TryGetValue(nodeId, out var value) ? value : (DateTimeOffset?)null);

public Task SaveUsageWatermarkAsync(string nodeId, DateTimeOffset watermarkUtc, CancellationToken ct)
{
    if (!watermarks.TryGetValue(nodeId, out var current) || watermarkUtc > current)
        watermarks[nodeId] = watermarkUtc;
    return Task.CompletedTask;
}

public Task UpsertSubscriptionAsync(UpsertSubscriptionInput input, CancellationToken ct)
{
    subscriptions[input.Id] = input;
    return Task.CompletedTask;
}

public Task<IReadOnlyList<SubscriptionRawData>> ListSubscriptionsRawAsync(CancellationToken ct)
{
    DateTimeOffset? watermark = watermarks.Count > 0 ? watermarks.Values.Min() : null;

    var result = subscriptions.Values.Select(sub =>
    {
        var ids = sub.ConnectionIds.ToHashSet(StringComparer.Ordinal);
        var rows = subscriptionUsage.Values.Where(r => ids.Contains(r.ConnectionId)).ToList();
        var ok = rows.Where(r => r.Success).ToList();
        var snapshots = quotaSnapshots.Where(s => ids.Contains(s.ConnectionId)).ToList();

        return new SubscriptionRawData(
            sub.Id, sub.Vendor, sub.Plan, sub.MonthlyPriceUsd, sub.LimitKind, sub.LimitUnit,
            sub.LimitValue, sub.ResetWindow, sub.StartsAtUtc, sub.EndsAtUtc, sub.Status,
            sub.ConnectionIds, rows.FirstOrDefault()?.Provider ?? "unknown",
            rows.Sum(r => r.TokensInput), rows.Sum(r => r.TokensOutput),
            rows.Sum(r => r.TokensCacheRead), rows.Sum(r => r.TokensCacheCreation),
            rows.Sum(r => r.TokensReasoning), rows.Count,
            ok.Sum(r => r.TokensInput), ok.Sum(r => r.TokensOutput),
            ok.Sum(r => r.TokensCacheRead), ok.Sum(r => r.TokensCacheCreation),
            ok.Sum(r => r.TokensReasoning), ok.Count,
            snapshots, watermark,
            rows.Count > 0 ? rows.Max(r => r.TimestampUtc) : null);
    }).ToList();

    return Task.FromResult<IReadOnlyList<SubscriptionRawData>>(result);
}
```

⚠️ Имена свойств `UsageRecord` сверить с `Domain/Entities/UsageRecord.cs`, если in-memory репозиторий работает через доменные сущности, а не через `SubscriptionUsageInput`.

- [ ] **Step 9: Запустить тесты фасада**

Run: `dotnet test tests/OpenRussiaRouter.BillingService.Tests --no-restore -nr:false -m:1 --filter "FullyQualifiedName~Subscription|FullyQualifiedName~Watermark"`
Expected: PASS (5 tests).

- [ ] **Step 10: Реализовать gRPC-адаптеры**

```csharp
// GrpcBillingService.cs
public override async Task<IngestSubscriptionUsageResponse> IngestSubscriptionUsage(
    IngestSubscriptionUsageRequest request, ServerCallContext context)
{
    var rows = request.Rows.Select(r => new SubscriptionUsageInput(
        r.UsageHistoryId, r.ConnectionId, r.Provider, r.Model,
        string.IsNullOrWhiteSpace(r.AccountLabel) ? null : r.AccountLabel,
        string.IsNullOrWhiteSpace(r.ApiKeyId) ? null : r.ApiKeyId,
        string.IsNullOrWhiteSpace(r.ApiKeyName) ? null : r.ApiKeyName,
        r.TokensInput, r.TokensOutput, r.TokensCacheRead, r.TokensCacheCreation, r.TokensReasoning,
        r.Success,
        string.IsNullOrWhiteSpace(r.Status) ? null : r.Status,
        string.IsNullOrWhiteSpace(r.UsageProvenance) ? "unknown" : r.UsageProvenance,
        DateTimeOffset.Parse(r.TimestampUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)))
        .ToList();

    var result = await billing.IngestSubscriptionUsageAsync(request.NodeId, rows, context.CancellationToken)
        .ConfigureAwait(false);

    return new IngestSubscriptionUsageResponse
    { Succeeded = true, Inserted = result.Inserted, Duplicates = result.Duplicates };
}

public override async Task<RecordQuotaSnapshotsResponse> RecordQuotaSnapshots(
    RecordQuotaSnapshotsRequest request, ServerCallContext context)
{
    var now = DateTimeOffset.UtcNow;
    var snapshots = request.Snapshots.Select(s => new QuotaSnapshotInput(
        s.ConnectionId, s.WindowKey,
        decimal.Parse(s.RemainingPercent, CultureInfo.InvariantCulture),
        string.IsNullOrWhiteSpace(s.ResetAtUtc)
            ? null
            : DateTimeOffset.Parse(s.ResetAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        now)).ToList();

    var inserted = await billing.RecordQuotaSnapshotsAsync(request.NodeId, snapshots, context.CancellationToken)
        .ConfigureAwait(false);

    return new RecordQuotaSnapshotsResponse { Succeeded = true, Inserted = inserted };
}

public override async Task<GetUsageWatermarkResponse> GetUsageWatermark(
    GetUsageWatermarkRequest request, ServerCallContext context)
{
    var watermark = await billing.GetUsageWatermarkAsync(request.NodeId, context.CancellationToken)
        .ConfigureAwait(false);

    return new GetUsageWatermarkResponse
    { WatermarkUtc = watermark?.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty };
}

public override async Task<SaveUsageWatermarkResponse> SaveUsageWatermark(
    SaveUsageWatermarkRequest request, ServerCallContext context)
{
    await billing.SaveUsageWatermarkAsync(
        request.NodeId,
        DateTimeOffset.Parse(request.WatermarkUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        context.CancellationToken).ConfigureAwait(false);

    return new SaveUsageWatermarkResponse { Succeeded = true };
}
```

`ListSubscriptions` / `UpsertSubscription` — по образцу существующих адаптеров, с добавлением полей `window_key`, `remaining_percent`, `capacity_note`, `data_watermark_utc`. Деньги — строками через `InvariantCulture`, время — `"O"`.

- [ ] **Step 11: s2s-защита**

`ProtectedMethods` — добавить `IngestSubscriptionUsage`, `RecordQuotaSnapshots`, `SaveUsageWatermark`, `UpsertSubscription`. **Не добавлять** `GetUsageWatermark` и `ListSubscriptions` — читающие, иначе упадёт `NoPolicyTargetsAnUnprotectedMethod`.

```json
"ServiceAuth": {
  "MethodPolicies": {
    "IngestSubscriptionUsage": ["collector"],
    "RecordQuotaSnapshots": ["collector"],
    "SaveUsageWatermark": ["collector"],
    "UpsertSubscription": ["webappadmin"],
    "ListSubscriptions": ["webappadmin"],
    "GetUsageWatermark": ["collector"]
  }
}
```

- [ ] **Step 12: Theory-кейсы защиты**

```csharp
[Theory]
[InlineData("IngestSubscriptionUsage")]
[InlineData("RecordQuotaSnapshots")]
[InlineData("SaveUsageWatermark")]
[InlineData("UpsertSubscription")]
public async Task ProtectedMethod_RejectsCallerWithoutToken(string method) { /* существующая обвязка */ }
```

- [ ] **Step 13: Зарегистрировать адаптеры и caller**

```csharp
// Startup.cs
services.AddSingleton<ISubscriptionQuotaAdapter, MiniMaxQuotaAdapter>();
services.AddSingleton<ISubscriptionQuotaAdapter, UnknownQuotaAdapter>(); // последним
services.AddSingleton(sp => new SubscriptionQuotaAdapterRegistry(
    sp.GetServices<ISubscriptionQuotaAdapter>()));
```

`ServiceAuth__Tokens__collector` — только env (compose/kustomize). В `ServiceAuthStartupGuard` **не** добавлять: Collector опционален, его отсутствие не должно ронять Billing.

- [ ] **Step 14: Сборка и тесты**

Run: `dotnet build OpenRussiaRouter.sln --no-restore -nr:false -m:1`
Expected: build succeeded.

Run: `dotnet test tests/OpenRussiaRouter.BillingService.Tests --no-restore -nr:false -m:1`
Expected: PASS, включая `ServiceAuthPolicyCoverageTests`.

- [ ] **Step 15: Commit**

```bash
git add src/OpenRussiaRouter.BillingService tests/OpenRussiaRouter.BillingService.Tests
git commit -m "feat(billing): ingest subscription usage with watermark and quota adapter registry"
```

---

### Task 7: Collector — сбор с watermark и перекрытием

**Files:**
- Modify: `src/OpenRussiaRouter.CollectorService/Application/NodeAdmin/NodeAdminContracts.cs`
- Modify: `src/OpenRussiaRouter.CollectorService/Application/NodeAdmin/INodeAdminClient.cs`
- Modify: `src/OpenRussiaRouter.CollectorService/Application/NodeAdmin/NodeAdminClient.cs`
- Create: `src/OpenRussiaRouter.CollectorService/Application/Usage/UsageCollectorOptions.cs`
- Create: `src/OpenRussiaRouter.CollectorService/Application/Usage/SubscriptionUsageCollector.cs`
- Create: `src/OpenRussiaRouter.CollectorService/Application/Usage/SubscriptionUsagePollingWorker.cs`
- Create: `src/OpenRussiaRouter.CollectorService/Application/Billing/IBillingUsageSink.cs`
- Create: `src/OpenRussiaRouter.CollectorService/Application/Billing/GrpcBillingUsageSink.cs`
- Modify: `src/OpenRussiaRouter.CollectorService/Infrastructure/Startup/Startup.cs`
- Modify: `src/OpenRussiaRouter.CollectorService/appsettings.json`
- Test: `tests/OpenRussiaRouter.CollectorService.Tests/Usage/SubscriptionUsageCollectorTests.cs`
- Test: `tests/OpenRussiaRouter.CollectorService.Tests/Usage/SubscriptionUsagePollingWorkerTests.cs`

**Interfaces:**
- Consumes: `INodeAdminClient`, `INodeListProvider`, `NodeQuotaCollector`; RPC из Task 4.
- Produces: `NodeAdminClient.GetSubscriptionUsageAsync(Uri, string, DateTimeOffset since, DateTimeOffset until, int limit, CancellationToken) → Task<NodeSubscriptionUsageResponse>`.

- [ ] **Step 1: Написать падающие тесты сборщика**

```csharp
[Fact]
public async Task CollectAsync_SkipsNodesWithoutUsageEndpoint()
{
    var admin = new Mock<INodeAdminClient>();
    admin.Setup(a => a.GetSubscriptionUsageAsync(It.IsAny<Uri>(), It.IsAny<string>(),
            It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<int>(),
            It.IsAny<CancellationToken>()))
        .ThrowsAsync(new NodeAdminException(HttpStatusCode.NotFound, "no usage endpoint"));

    var collector = new SubscriptionUsageCollector(admin.Object, NullLogger<SubscriptionUsageCollector>.Instance);
    var node = new CollectorNode("node-1", new Uri("http://node:20131/"), "tok", true, "Healthy", true);

    var result = await collector.CollectAsync(node, DateTimeOffset.UtcNow.AddHours(-1),
        DateTimeOffset.UtcNow, 1000, CancellationToken.None);

    result.Supported.Should().BeFalse();
    result.Rows.Should().BeEmpty();
}

[Fact]
public async Task CollectAsync_ReturnsRowsAndNextSince()
{
    var admin = new Mock<INodeAdminClient>();
    admin.Setup(a => a.GetSubscriptionUsageAsync(It.IsAny<Uri>(), It.IsAny<string>(),
            It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<int>(),
            It.IsAny<CancellationToken>()))
        .ReturnsAsync(new NodeSubscriptionUsageResponse(
        [
            new NodeSubscriptionUsageRow(6742, "conn-1", "minimax", "M", "acc", "k", "n",
                10, 20, 30, 0, 0, true, "200", "reported",
                DateTimeOffset.Parse("2026-12-08T22:25:55.874Z", CultureInfo.InvariantCulture))
        ], NextSince: "2026-12-08T22:25:55.874Z", FullPage: false));

    var collector = new SubscriptionUsageCollector(admin.Object, NullLogger<SubscriptionUsageCollector>.Instance);
    var node = new CollectorNode("node-1", new Uri("http://node:20131/"), "tok", true, "Healthy", true);

    var result = await collector.CollectAsync(node, DateTimeOffset.UtcNow.AddHours(-1),
        DateTimeOffset.UtcNow, 1000, CancellationToken.None);

    result.Supported.Should().BeTrue();
    result.FullPage.Should().BeFalse();
    result.NextSince.Should().Be(DateTimeOffset.Parse("2026-12-08T22:25:55.874Z", CultureInfo.InvariantCulture));
}

[Fact]
public async Task CollectAsync_ReportsFullPageSoWatermarkStays()
{
    var admin = new Mock<INodeAdminClient>();
    admin.Setup(a => a.GetSubscriptionUsageAsync(It.IsAny<Uri>(), It.IsAny<string>(),
            It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<int>(),
            It.IsAny<CancellationToken>()))
        .ReturnsAsync(new NodeSubscriptionUsageResponse([], NextSince: null, FullPage: true));

    var collector = new SubscriptionUsageCollector(admin.Object, NullLogger<SubscriptionUsageCollector>.Instance);
    var node = new CollectorNode("node-1", new Uri("http://node:20131/"), "tok", true, "Healthy", true);

    var result = await collector.CollectAsync(node, DateTimeOffset.UtcNow.AddHours(-1),
        DateTimeOffset.UtcNow, 1000, CancellationToken.None);

    // Неполная страница: watermark двигать нельзя, иначе хвост потеряется.
    result.FullPage.Should().BeTrue();
}
```

- [ ] **Step 2: Запустить — убедиться, что падает**

Run: `dotnet test tests/OpenRussiaRouter.CollectorService.Tests --no-restore -nr:false -m:1 --filter "FullyQualifiedName~SubscriptionUsageCollector"`
Expected: FAIL — типы не существуют.

- [ ] **Step 3: Добавить DTO и метод клиента**

```csharp
// NodeAdminContracts.cs
public sealed record NodeSubscriptionUsageResponse(
    IReadOnlyList<NodeSubscriptionUsageRow> Rows,
    string? NextSince,
    bool FullPage);

public sealed record NodeSubscriptionUsageRow(
    long UsageHistoryId,
    string ConnectionId,
    string Provider,
    string Model,
    string? AccountLabel,
    string? ApiKeyId,
    string? ApiKeyName,
    long TokensInput,
    long TokensOutput,
    long TokensCacheRead,
    long TokensCacheCreation,
    long TokensReasoning,
    bool Success,
    string? Status,
    string UsageProvenance,
    DateTimeOffset TimestampUtc);
```

```csharp
// INodeAdminClient.cs
Task<NodeSubscriptionUsageResponse> GetSubscriptionUsageAsync(
    Uri endpoint, string controlToken, DateTimeOffset since, DateTimeOffset until,
    int limit, CancellationToken cancellationToken);
```

```csharp
// NodeAdminClient.cs
private const string UsagePath = "/api/integrations/usage";

public Task<NodeSubscriptionUsageResponse> GetSubscriptionUsageAsync(
    Uri endpoint, string controlToken, DateTimeOffset since, DateTimeOffset until,
    int limit, CancellationToken cancellationToken)
{
    var path = $"{UsagePath}?since={Uri.EscapeDataString(since.ToString("O", CultureInfo.InvariantCulture))}"
               + $"&until={Uri.EscapeDataString(until.ToString("O", CultureInfo.InvariantCulture))}"
               + $"&limit={limit}";
    return SendAsync<NodeSubscriptionUsageResponse>(endpoint, controlToken, path, cancellationToken);
}
```

- [ ] **Step 4: Реализовать опции, сборщик, sink**

```csharp
// Usage/UsageCollectorOptions.cs
public sealed class UsageCollectorOptions
{
    [Range(typeof(TimeSpan), "00:00:30", "01:00:00")]
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMinutes(2);

    [Range(1, 10000)]
    public int BatchSize { get; set; } = 1000;

    /// <summary>На сколько назад начинать, если watermark ещё не задан.</summary>
    [Range(typeof(TimeSpan), "00:01:00", "30.00:00:00")]
    public TimeSpan InitialLookback { get; set; } = TimeSpan.FromDays(30);
}
```

```csharp
// Usage/SubscriptionUsageCollector.cs
public sealed record SubscriptionUsageCollectResult(
    IReadOnlyList<NodeSubscriptionUsageRow> Rows,
    DateTimeOffset? NextSince,
    bool FullPage,
    bool Supported);

public sealed class SubscriptionUsageCollector(
    INodeAdminClient adminClient,
    ILogger<SubscriptionUsageCollector> logger)
{
    public async Task<SubscriptionUsageCollectResult> CollectAsync(
        CollectorNode node, DateTimeOffset since, DateTimeOffset until, int limit,
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await adminClient
                .GetSubscriptionUsageAsync(node.EndpointUrl, node.ControlToken, since, until, limit, cancellationToken)
                .ConfigureAwait(false);

            DateTimeOffset? next = DateTimeOffset.TryParse(
                response.NextSince, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
                ? parsed : null;

            return new SubscriptionUsageCollectResult(response.Rows, next, response.FullPage, Supported: true);
        }
        catch (NodeAdminException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            logger.LogDebug("Node {NodeId} does not expose /api/integrations/usage", node.NodeId);
            return new SubscriptionUsageCollectResult([], null, false, Supported: false);
        }
        catch (Exception ex) when (ex is HttpRequestException or NodeAdminException or TaskCanceledException
                                       && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Failed to collect subscription usage from node {NodeId}", node.NodeId);
            return new SubscriptionUsageCollectResult([], null, false, Supported: true);
        }
    }
}
```

```csharp
// Application/Billing/IBillingUsageSink.cs
public interface IBillingUsageSink
{
    Task<DateTimeOffset?> GetWatermarkAsync(string nodeId, CancellationToken ct);
    Task SaveWatermarkAsync(string nodeId, DateTimeOffset watermarkUtc, CancellationToken ct);
    Task IngestUsageAsync(string nodeId, IReadOnlyList<NodeSubscriptionUsageRow> rows, CancellationToken ct);
    Task RecordQuotaSnapshotsAsync(string nodeId, IReadOnlyList<QuotaMeasurement> measurements, CancellationToken ct);
}
```

```csharp
// Application/Billing/GrpcBillingUsageSink.cs
public sealed class GrpcBillingUsageSink(
    BillingGrpc.BillingServiceClient client,
    ILogger<GrpcBillingUsageSink> logger) : IBillingUsageSink
{
    public async Task<DateTimeOffset?> GetWatermarkAsync(string nodeId, CancellationToken ct)
    {
        var response = await client.GetUsageWatermarkAsync(
            new GetUsageWatermarkRequest { NodeId = nodeId }, cancellationToken: ct).ConfigureAwait(false);

        return string.IsNullOrWhiteSpace(response.WatermarkUtc)
            ? null
            : DateTimeOffset.Parse(response.WatermarkUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
    }

    public async Task SaveWatermarkAsync(string nodeId, DateTimeOffset watermarkUtc, CancellationToken ct)
    {
        await client.SaveUsageWatermarkAsync(new SaveUsageWatermarkRequest
        {
            NodeId = nodeId,
            WatermarkUtc = watermarkUtc.ToString("O", CultureInfo.InvariantCulture)
        }, cancellationToken: ct).ConfigureAwait(false);
    }

    public async Task IngestUsageAsync(
        string nodeId, IReadOnlyList<NodeSubscriptionUsageRow> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return;

        var request = new IngestSubscriptionUsageRequest { NodeId = nodeId };
        request.Rows.AddRange(rows.Select(r => new SubscriptionUsageRow
        {
            UsageHistoryId = r.UsageHistoryId,
            ConnectionId = r.ConnectionId,
            Provider = r.Provider,
            Model = r.Model,
            AccountLabel = r.AccountLabel ?? string.Empty,
            ApiKeyId = r.ApiKeyId ?? string.Empty,
            ApiKeyName = r.ApiKeyName ?? string.Empty,
            TokensInput = r.TokensInput,
            TokensOutput = r.TokensOutput,
            TokensCacheRead = r.TokensCacheRead,
            TokensCacheCreation = r.TokensCacheCreation,
            TokensReasoning = r.TokensReasoning,
            Success = r.Success,
            Status = r.Status ?? string.Empty,
            UsageProvenance = r.UsageProvenance,
            TimestampUtc = r.TimestampUtc.ToString("O", CultureInfo.InvariantCulture)
        }));

        var response = await client.IngestSubscriptionUsageAsync(request, cancellationToken: ct).ConfigureAwait(false);
        logger.LogInformation(
            "Sent {RowCount} subscription usage rows from {NodeId}: inserted={Inserted} duplicates={Duplicates}",
            rows.Count, nodeId, response.Inserted, response.Duplicates);
    }

    public async Task RecordQuotaSnapshotsAsync(
        string nodeId, IReadOnlyList<QuotaMeasurement> measurements, CancellationToken ct)
    {
        var snapshots = measurements
            .Where(m => m.Percent is not null)
            .Select(m => new QuotaSnapshot
            {
                ConnectionId = m.ConnectionId,
                WindowKey = m.QuotaName,
                RemainingPercent = m.Percent!.Value.ToString(CultureInfo.InvariantCulture),
                ResetAtUtc = m.ResetAt?.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty
            })
            .ToList();

        if (snapshots.Count == 0) return;

        var request = new RecordQuotaSnapshotsRequest { NodeId = nodeId };
        request.Snapshots.AddRange(snapshots);
        await client.RecordQuotaSnapshotsAsync(request, cancellationToken: ct).ConfigureAwait(false);
    }
}
```

- [ ] **Step 5: Реализовать воркер с watermark и перекрытием**

```csharp
// Usage/SubscriptionUsagePollingWorker.cs
public sealed class SubscriptionUsagePollingWorker(
    INodeListProvider nodeListProvider,
    SubscriptionUsageCollector usageCollector,
    NodeQuotaCollector quotaCollector,
    IBillingUsageSink sink,
    IOptionsMonitor<UsageCollectorOptions> options,
    TimeProvider timeProvider,
    ILogger<SubscriptionUsagePollingWorker> logger) : BackgroundService
{
    /// <summary>
    /// Перекрытие окна. Запись usage на ноде отложенная: USAGE_RETRY_DELAYS_MS
    /// даёт до ~31 с, поэтому строка с timestamp T может появиться в T + 31 с.
    /// Дубли отсекает PK usage_history_id.
    /// </summary>
    private static readonly TimeSpan Overlap = TimeSpan.FromMinutes(2);

    /// <summary>Не забирать строки, которые нода прямо сейчас дописывает.</summary>
    private static readonly TimeSpan UpperLag = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await RunOnceAsync(stoppingToken).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { logger.LogError(ex, "Subscription usage polling cycle failed"); }

            await Task.Delay(options.CurrentValue.PollInterval, stoppingToken).ConfigureAwait(false);
        }
    }

    internal async Task RunOnceAsync(CancellationToken ct)
    {
        var nodes = await nodeListProvider.GetNodesAsync(ct).ConfigureAwait(false);
        var now = timeProvider.GetUtcNow();

        foreach (var node in nodes.Where(n => n.Enabled))
        {
            var quota = await quotaCollector.CollectAsync(node, ct).ConfigureAwait(false);
            await sink.RecordQuotaSnapshotsAsync(node.NodeId, quota.Measurements, ct).ConfigureAwait(false);

            // Watermark живёт в Billing: рестарт Collector не сбрасывает сбор на начало истории.
            var watermark = await sink.GetWatermarkAsync(node.NodeId, ct).ConfigureAwait(false)
                            ?? now - options.CurrentValue.InitialLookback;

            var result = await usageCollector.CollectAsync(
                node, watermark - Overlap, now - UpperLag, options.CurrentValue.BatchSize, ct)
                .ConfigureAwait(false);
            if (!result.Supported) continue;

            if (result.Rows.Count > 0)
                await sink.IngestUsageAsync(node.NodeId, result.Rows, ct).ConfigureAwait(false);

            // Неполная страница — хвост остался за limit, watermark не двигаем.
            if (result.FullPage)
            {
                logger.LogWarning(
                    "Node {NodeId} returned a full page; watermark stays at {Watermark} until the tail is read",
                    node.NodeId, watermark);
                continue;
            }

            // Watermark двигается только на максимальный timestamp из прочитанного
            // с запасом на отложенную запись, и никогда на «сейчас».
            if (result.NextSince is { } next && next - Overlap > watermark)
                await sink.SaveWatermarkAsync(node.NodeId, next - Overlap, ct).ConfigureAwait(false);
        }
    }
}
```

⚠️ `RunOnceAsync` — `internal`, тест в той же сборке через `InternalsVisibleTo` (проверить в `.csproj` тестового проекта).

- [ ] **Step 6: Написать тесты воркера**

```csharp
[Fact]
public async Task RunOnceAsync_AdvancesWatermarkMinusOverlap()
{
    var nodes = new Mock<INodeListProvider>();
    nodes.Setup(n => n.GetNodesAsync(It.IsAny<CancellationToken>()))
        .ReturnsAsync([new CollectorNode("node-1", new Uri("http://node:20131/"), "tok", true, "Healthy", true)]);

    var admin = new Mock<INodeAdminClient>();
    admin.Setup(a => a.GetSubscriptionUsageAsync(It.IsAny<Uri>(), It.IsAny<string>(),
            It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<int>(),
            It.IsAny<CancellationToken>()))
        .ReturnsAsync(new NodeSubscriptionUsageResponse(
        [
            new NodeSubscriptionUsageRow(1, "conn-1", "minimax", "M", "a", "k", "n",
                1, 2, 3, 0, 0, true, "200", "reported",
                DateTimeOffset.Parse("2026-12-08T22:25:55.874Z", CultureInfo.InvariantCulture))
        ], NextSince: "2026-12-08T22:25:55.874Z", FullPage: false));

    var sink = new Mock<IBillingUsageSink>();
    sink.Setup(s => s.GetWatermarkAsync("node-1", It.IsAny<CancellationToken>()))
        .ReturnsAsync(DateTimeOffset.Parse("2026-12-08T20:00:00Z", CultureInfo.InvariantCulture));

    var worker = new SubscriptionUsagePollingWorker(
        nodes.Object,
        new SubscriptionUsageCollector(admin.Object, NullLogger<SubscriptionUsageCollector>.Instance),
        new NodeQuotaCollector(Mock.Of<INodeAdminClient>(),
            Options.Create(new CollectorOptions()), NullLogger<NodeQuotaCollector>.Instance),
        sink.Object, Options.Create(new UsageCollectorOptions()),
        TimeProvider.System, NullLogger<SubscriptionUsagePollingWorker>.Instance);

    await worker.RunOnceAsync(CancellationToken.None);

    sink.Verify(s => s.IngestUsageAsync("node-1",
        It.Is<IReadOnlyList<NodeSubscriptionUsageRow>>(r => r.Count == 1), It.IsAny<CancellationToken>()),
        Times.Once);

    // Watermark = max(timestamp) − 2 минуты, а не «сейчас».
    sink.Verify(s => s.SaveWatermarkAsync("node-1",
        DateTimeOffset.Parse("2026-12-08T22:23:55.874Z", CultureInfo.InvariantCulture),
        It.IsAny<CancellationToken>()), Times.Once);
}

[Fact]
public async Task RunOnceAsync_KeepsWatermarkOnFullPage()
{
    var nodes = new Mock<INodeListProvider>();
    nodes.Setup(n => n.GetNodesAsync(It.IsAny<CancellationToken>()))
        .ReturnsAsync([new CollectorNode("node-1", new Uri("http://node:20131/"), "tok", true, "Healthy", true)]);

    var admin = new Mock<INodeAdminClient>();
    admin.Setup(a => a.GetSubscriptionUsageAsync(It.IsAny<Uri>(), It.IsAny<string>(),
            It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<int>(),
            It.IsAny<CancellationToken>()))
        .ReturnsAsync(new NodeSubscriptionUsageResponse([], NextSince: null, FullPage: true));

    var sink = new Mock<IBillingUsageSink>();
    sink.Setup(s => s.GetWatermarkAsync("node-1", It.IsAny<CancellationToken>()))
        .ReturnsAsync(DateTimeOffset.Parse("2026-12-08T20:00:00Z", CultureInfo.InvariantCulture));

    var worker = new SubscriptionUsagePollingWorker(/* как выше */);

    await worker.RunOnceAsync(CancellationToken.None);

    sink.Verify(s => s.SaveWatermarkAsync(It.IsAny<string>(), It.IsAny<DateTimeOffset>(),
        It.IsAny<CancellationToken>()), Times.Never);
}
```

- [ ] **Step 7: Зарегистрировать в DI**

```csharp
// Startup.cs
services.AddOptions<UsageCollectorOptions>()
    .Bind(configuration.GetSection("UsageCollector"))
    .ValidateDataAnnotations()
    .ValidateOnStart();

services.AddSingleton<SubscriptionUsageCollector>();
services.AddSingleton<IBillingUsageSink, GrpcBillingUsageSink>();
services.AddHostedService<SubscriptionUsagePollingWorker>();
```

Billing-клиент обернуть s2s-интерцептором (обязательно — `IngestSubscriptionUsage` защищён):

```csharp
services.AddGrpcClient<BillingGrpc.BillingServiceClient>(o => o.Address = new Uri(billingUrl))
    .ConfigureChannel(/* существующее */)
    .AddInterceptor(() => new GrpcDeadlineInterceptor(grpcCallDeadline))
    .AddInterceptor(() => new ServiceAuthClientInterceptor(
        configuration["ServiceAuth:BillingCaller"] ?? "collector",
        configuration["ServiceAuth:BillingToken"]
            ?? throw new InvalidOperationException("ServiceAuth:BillingToken is required.")));
```

⚠️ Сверить точную сигнатуру `ServiceAuthClientInterceptor` в `BuildingBlocks/Grpc/`.

- [ ] **Step 8: Конфиг**

```json
"UsageCollector": { "PollInterval": "00:02:00", "BatchSize": 1000, "InitialLookback": "30.00:00:00" },
"ServiceAuth": { "BillingCaller": "collector", "BillingToken": "" }
```

- [ ] **Step 9: Тесты и сборка**

Run: `dotnet test tests/OpenRussiaRouter.CollectorService.Tests --no-restore -nr:false -m:1`
Expected: PASS.

Run: `dotnet build OpenRussiaRouter.sln --no-restore -nr:false -m:1`
Expected: build succeeded.

- [ ] **Step 10: Commit**

```bash
git add src/OpenRussiaRouter.CollectorService tests/OpenRussiaRouter.CollectorService.Tests
git commit -m "feat(collector): poll subscription usage with persistent watermark and overlap"
```

---

### Task 8: WebApp — страница `/admin/subscriptions`

**Files:**
- Create: `src/OpenRussiaRouter.WebApp/Services/Billing/SubscriptionInfo.cs`
- Modify: `src/OpenRussiaRouter.WebApp/Services/Billing/BillingProvider.cs`
- Create: `src/OpenRussiaRouter.WebApp/Pages/Admin/Subscriptions.cshtml`
- Create: `src/OpenRussiaRouter.WebApp/Pages/Admin/Subscriptions.cshtml.cs`
- Modify: `src/OpenRussiaRouter.WebApp/Pages/Shared/_AdminLayout.cshtml`

**Interfaces:**
- Consumes: RPC `ListSubscriptions` из Task 6.
- Produces: страница `/admin/subscriptions`.

- [ ] **Step 1: View-модель**

```csharp
// Services/Billing/SubscriptionInfo.cs
public sealed record SubscriptionInfo(
    string Id,
    string Vendor,
    string Plan,
    decimal MonthlyPriceUsd,
    string LimitKind,
    string LimitUnit,
    decimal? LimitValue,
    string? ResetWindow,
    DateTimeOffset? StartsAtUtc,
    DateTimeOffset? EndsAtUtc,
    string Status,
    IReadOnlyList<string> ConnectionIds,
    long ConsumedInput,
    long ConsumedOutput,
    long ConsumedCacheRead,
    long ConsumedCacheCreation,
    long ConsumedReasoning,
    long ConsumedRequests,
    long BilledInput,
    long BilledOutput,
    long BilledCacheRead,
    long BilledCacheCreation,
    long BilledReasoning,
    long BilledRequests,
    string? WindowKey,
    decimal? RemainingPercent,
    DateTimeOffset? WindowResetAtUtc,
    DateTimeOffset? QuotaCollectedAtUtc,
    decimal? EstimatedCapacityTokens,
    bool CapacityIsReliable,
    string? CapacityNote,
    DateTimeOffset? DataWatermarkUtc,
    DateTimeOffset? LastUsedAtUtc)
{
    public long ConsumedTotalTokens =>
        ConsumedInput + ConsumedOutput + ConsumedCacheRead + ConsumedCacheCreation + ConsumedReasoning;

    public long BilledTotalTokens =>
        BilledInput + BilledOutput + BilledCacheRead + BilledCacheCreation + BilledReasoning;

    public decimal? UsedPercent => RemainingPercent is { } remaining ? 100m - remaining : null;
}
```

- [ ] **Step 2: Метод провайдера**

```csharp
public async Task<IReadOnlyList<SubscriptionInfo>> ListSubscriptionsAsync(CancellationToken cancellationToken = default)
{
    var response = await _client.ListSubscriptionsAsync(
        new ListSubscriptionsRequest(), cancellationToken: cancellationToken);
    // Поле _client добавить в BillingProvider: сейчас клиент приходит в конструктор,
    // но не хранится — хранятся только саб-провайдеры _catalog/_usage/_payments.
    // `private readonly BillingGrpc.BillingServiceClient _client = client;`

    static DateTimeOffset? ParseUtc(string value) => string.IsNullOrWhiteSpace(value)
        ? null
        : DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    static decimal? ParseDecimal(string value) => string.IsNullOrWhiteSpace(value)
        ? null
        : decimal.Parse(value, CultureInfo.InvariantCulture);

    return response.Subscriptions.Select(s => new SubscriptionInfo(
        s.Id, s.Vendor, s.Plan, decimal.Parse(s.MonthlyPriceUsd, CultureInfo.InvariantCulture),
        s.LimitKind, s.LimitUnit, ParseDecimal(s.LimitValue),
        string.IsNullOrWhiteSpace(s.ResetWindow) ? null : s.ResetWindow,
        ParseUtc(s.StartsAtUtc), ParseUtc(s.EndsAtUtc), s.Status, s.ConnectionIds.ToList(),
        s.ConsumedInput, s.ConsumedOutput, s.ConsumedCacheRead, s.ConsumedCacheCreation,
        s.ConsumedReasoning, s.ConsumedRequests,
        s.BilledInput, s.BilledOutput, s.BilledCacheRead, s.BilledCacheCreation,
        s.BilledReasoning, s.BilledRequests,
        string.IsNullOrWhiteSpace(s.WindowKey) ? null : s.WindowKey,
        ParseDecimal(s.RemainingPercent), ParseUtc(s.WindowResetAtUtc), ParseUtc(s.QuotaCollectedAtUtc),
        ParseDecimal(s.EstimatedCapacityTokens), s.CapacityIsReliable,
        string.IsNullOrWhiteSpace(s.CapacityNote) ? null : s.CapacityNote,
        ParseUtc(s.DataWatermarkUtc), ParseUtc(s.LastUsedAtUtc))).ToList();
}
```

Клиент в `BillingProvider` не хранится (`BillingProvider(BillingGrpc.BillingServiceClient client)`), есть только саб-провайдеры `_catalog`/`_usage`/`_payments`. Добавить поле `private readonly BillingGrpc.BillingServiceClient _client = client;` в класс. Альтернатива — завести саб-провайдер `BillingSubscriptionProvider`, но для одного метода проще поле.

- [ ] **Step 3: PageModel**

```csharp
// Pages/Admin/Subscriptions.cshtml.cs
using Microsoft.AspNetCore.Authorization;
using OpenRussiaRouter.WebApp.Services.Billing;

namespace OpenRussiaRouter.WebApp.Pages.Admin;

[Authorize(Roles = "Admin")]
public class SubscriptionsModel(BillingProvider billingProvider, ILogger<SubscriptionsModel> logger) : PageModelBase
{
    private readonly BillingProvider _billingClient = billingProvider;

    public IReadOnlyList<SubscriptionInfo> Subscriptions { get; set; } = [];
    public string? ErrorMessage { get; set; }

    public async Task OnGetAsync()
    {
        try { Subscriptions = await _billingClient.ListSubscriptionsAsync(); }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load subscriptions.");
            ErrorMessage = "Failed to load subscriptions.";
        }
    }
}
```

- [ ] **Step 4: Разметка**

```razor
@page "/admin/subscriptions"
@model Admin.SubscriptionsModel
@{ Layout = "~/Pages/Shared/_AdminLayout.cshtml"; ViewData["Title"] = "Subscriptions - Admin"; }

<div class="adm-section-head">
    <h2>Subscriptions</h2>
    <p>Actual token spend per purchased subscription, counted from OmniRoute usage records for ORR keys only.</p>
</div>

@if (Model.ErrorMessage != null)
{
    <div class="alert alert-danger" role="alert">@Model.ErrorMessage</div>
}

<div class="adm-card">
    <div class="adm-card-header">All Subscriptions</div>
    <div class="adm-card-body">
        @if (Model.Subscriptions.Count == 0)
        {
            <p class="text-muted">No subscriptions configured.</p>
        }
        else
        {
            <table class="table">
                <thead><tr>
                    <th>Vendor</th><th>Plan</th><th>Status</th>
                    <th title="All tokens loaded onto the subscription by ORR keys, including failed requests">Consumed from subscription</th>
                    <th title="Tokens clients were actually billed for">Billed to clients</th>
                    <th title="Remaining quota reported by the provider for the tightest window">Window used</th>
                    <th title="Extrapolated total tokens available at 100% window usage">Capacity at 100%</th>
                    <th>Window</th><th>Resets</th><th>Last used</th><th>Data complete to</th>
                </tr></thead>
                <tbody>
                    @foreach (var sub in Model.Subscriptions)
                    {
                        <tr>
                            <td>@sub.Vendor</td>
                            <td>@sub.Plan</td>
                            <td><span class="badge @(sub.Status == "active" ? "badge-success" : "badge-secondary")">@sub.Status</span></td>

                            <td>
                                <strong>@sub.ConsumedTotalTokens.ToString("N0")</strong>
                                <small class="text-muted d-block">
                                    in @sub.ConsumedInput.ToString("N0") · out @sub.ConsumedOutput.ToString("N0") ·
                                    cache r @sub.ConsumedCacheRead.ToString("N0") · w @sub.ConsumedCacheCreation.ToString("N0") ·
                                    reason @sub.ConsumedReasoning.ToString("N0")
                                </small>
                                <small class="text-muted">@sub.ConsumedRequests.ToString("N0") requests</small>
                            </td>

                            <td>
                                <strong>@sub.BilledTotalTokens.ToString("N0")</strong>
                                <small class="text-muted d-block">@sub.BilledRequests.ToString("N0") requests</small>
                            </td>

                            <td>
                                @if (sub.UsedPercent is { } used)
                                {
                                    <span class="badge @(used >= 90 ? "badge-danger" : used >= 75 ? "badge-warning" : "badge-success")">
                                        @used.ToString("0.#")% used
                                    </span>
                                    <small class="text-muted d-block">@sub.RemainingPercent!.Value.ToString("0.#")% left</small>
                                }
                                else
                                {
                                    <span class="text-muted">no quota data</span>
                                }
                            </td>

                            <td>
                                @if (sub.CapacityIsReliable && sub.EstimatedCapacityTokens is { } capacity)
                                {
                                    <strong>~@capacity.ToString("N0")</strong>
                                    <small class="text-muted d-block">estimate</small>
                                }
                                else
                                {
                                    <span class="text-muted">@sub.CapacityNote</span>
                                }
                            </td>

                            <td>@(sub.WindowKey ?? "—")</td>
                            <td>@(sub.WindowResetAtUtc?.ToLocalTime().ToString("g") ?? "—")</td>
                            <td>@(sub.LastUsedAtUtc?.ToLocalTime().ToString("g") ?? "—")</td>
                            <td>@(sub.DataWatermarkUtc?.ToLocalTime().ToString("g") ?? "—")</td>
                        </tr>
                    }
                </tbody>
            </table>
        }
    </div>
</div>
```

- [ ] **Step 5: Навигация**

В `Pages/Shared/_AdminLayout.cshtml` рядом с `/admin/anomalies` (строка ~88) добавить пункт, **скопировав структуру соседнего** (иконка + класс), а не только `<a>`:

```razor
<a class="@SidenavClass("/admin/subscriptions")" href="/admin/subscriptions">
    <span class="adm-nav-label">Subscriptions</span>
</a>
```

- [ ] **Step 6: Сборка и ручная проверка**

Run: `dotnet build OpenRussiaRouter.sln --no-restore -nr:false -m:1`
Expected: build succeeded.

Открыть `/admin/subscriptions` под админом.
Expected: страница рендерится; non-admin → редирект на `/Login`.

- [ ] **Step 7: Commit**

```bash
git add src/OpenRussiaRouter.WebApp
git commit -m "feat(webapp): add admin subscriptions page with consumed, billed and capacity columns"
```

---

### Task 9: Завести подписку MiniMax и проверить

**Files:** данные + проверка.

**Interfaces:**
- Consumes: всё из Task 1–8.
- Produces: подтверждённые цифры по MiniMax.

- [ ] **Step 1: Завести подписку и привязку**

```sql
insert into billing.subscriptions
    (id, vendor, plan, monthly_price_usd, limit_kind, limit_unit, limit_value,
     reset_window, starts_at_utc, ends_at_utc, status)
values
    ('sub-minimax', 'MiniMax', 'Coding Plan', 0, 'rate_limit_window', 'window', null,
     null, null, null, 'active')
on conflict (id) do nothing;

insert into billing.subscription_connections (connection_id, subscription_id)
values ('f6934940-0aec-423b-9cff-4b394cfd27ec', 'sub-minimax')
on conflict (connection_id) do update
    set subscription_id = excluded.subscription_id, updated_at_utc = now();
```

⚠️ `connection_id` сверить с `/api/integrations/providers/with-models`, не из памяти.

- [ ] **Step 2: Проверить, что сбор идёт**

```bash
ssh root@31.76.49.2 "docker logs orr-collector-1 --tail 60 2>&1 | grep -i 'subscription usage'"
```
Expected: `Sent N subscription usage rows from <node>: inserted=… duplicates=…`.

- [ ] **Step 3: Главная проверка отсутствия двойного учёта — сверить с нодой**

```sql
select connection_id,
       sum(tokens_input + tokens_output + tokens_cache_read + tokens_cache_creation + tokens_reasoning) as consumed,
       count(*) as rows
from billing.subscription_usage
group by connection_id;
```

```bash
python3 - <<'PYEOF'
import sqlite3
c = sqlite3.connect('file:/opt/omniroute/repo/data/storage.sqlite?mode=ro', uri=True)
for r in c.execute("""
  select u.connection_id,
         sum(coalesce(u.tokens_input,0)+coalesce(u.tokens_output,0)+coalesce(u.tokens_cache_read,0)
             +coalesce(u.tokens_cache_creation,0)+coalesce(u.tokens_reasoning,0)),
         count(*)
  from usage_history u join api_keys k on k.id=u.api_key_id
  where k.machine_id='orr-node' group by u.connection_id"""):
    print(r)
PYEOF
```
Expected: цифры совпадают. Для MiniMax — **32 441 235 токенов, 179 строк** (пока нода не накатала новые).

- [ ] **Step 4: Проверить, что чужой трафик не попал**

```sql
select count(*) as rows_without_key from billing.subscription_usage where api_key_id is null;
```
Expected: 0. Ненулевое значение = фильтр `machine_id` на ноде не работает.

- [ ] **Step 5: Проверить дедупликацию перекрытия**

```sql
select watermark_utc, updated_at_utc from billing.usage_collection_cursor;
```
Expected: watermark близок к последнему `timestamp` минус 2 минуты.

Затем повторный цикл сбора:
```bash
ssh root@31.76.49.2 "docker restart orr-collector-1 && sleep 120 && docker logs orr-collector-1 --tail 40 2>&1 | grep -i 'subscription usage'"
```
Expected: `inserted=0 duplicates=N` — перекрытие не увеличило расход.

- [ ] **Step 6: Проверить проценты и оценку ёмкости**

```sql
select window_key, remaining_percent, reset_at_utc, collected_at_utc
from billing.subscription_quota_snapshots
where connection_id = 'f6934940-0aec-423b-9cff-4b394cfd27ec'
order by window_key, collected_at_utc;
```
Expected: по `weekly (7d)` ряд 99 → 90 → 83 → 80 → 78. На странице: «22% used», ёмкость `~154 млн` токенов с пометкой `estimate`.

- [ ] **Step 7: Проверить, что watermark переживает рестарт Collector**

```bash
ssh root@31.76.49.2 "docker restart orr-collector-1 && sleep 120"
docker exec orr-postgres-1 psql -U postgres -d openrussiarouter -Atc "select watermark_utc from billing.usage_collection_cursor"
```
Expected: watermark не сбросился на 30 дней назад; `inserted=0` или мало.

- [ ] **Step 8: Обновить документацию**

- `src/OpenRussiaRouter.BillingService/CLAUDE.md` — `billing.subscription_usage`, снапшоты, watermark, `ISubscriptionQuotaAdapter` + `MiniMaxQuotaAdapter`, новые RPC в `ProtectedMethods`, caller `collector`.
- `src/OpenRussiaRouter.CollectorService/CLAUDE.md` — `Application/Usage`, ручка, опции `UsageCollector`, перекрытие 2 мин, s2s-интерцептор на Billing-клиенте.
- `src/OpenRussiaRouter.WebApp/CLAUDE.md` — маршрут `/admin/subscriptions`.
- Корневой `CLAUDE.md`, раздел OmniRoute — ручка `/api/integrations/usage`, источник `usage_history` (не `call_logs`), фильтр `machine_id='orr-node'`.
- `.opencode/tasks.md` — прогресс по SUB-002 (этап 1 закрыт, остальные адаптеры — следующие задачи).

- [ ] **Step 9: Commit**

```bash
git add CLAUDE.md src/*/CLAUDE.md .opencode/tasks.md
git commit -m "docs: document MiniMax subscription usage accounting (SUB-002 stage 1)"
```

---

## Self-Review

**Требования → задачи:**

| Требование | Где |
|---|---|
| Конкретно MiniMax, чтобы работало и собирало | Task 1–9, адаптер `MiniMaxQuotaAdapter` (Task 5) |
| Общий интерфейс, разные подписки — отдельные задачи | `ISubscriptionQuotaAdapter` + реестр (Task 5); `UnknownQuotaAdapter` как заглушка |
| Сколько токенов взяли фактически | Task 1 (выборка), Task 6 (`consumed_*`), Task 8 (колонка) |
| Без двойного учёта | PK `usage_history_id` + `ON CONFLICT DO NOTHING` (Task 3, 6); сверка Task 9 Step 3–5 |
| Watermark по datetime с перекрытием | Task 3 (таблица), Task 4 (RPC), Task 6 (репозиторий), Task 7 (воркер) |
| % потраченного | Task 5 (адаптер), Task 8 (колонка «Window used») |
| Сколько токенов получили | Task 6 (`billed_*`, только `success`), Task 8 |
| Сколько можно за все 100% | Task 5 (`MiniMaxQuotaAdapter.Estimate`), Task 8 |
| Без Grafana | метрик нет |

**Четыре барьера против двойного учёта:**
1. Нода отдаёт только `machine_id='orr-node'` (Task 1).
2. PK по `usage_history_id` + `ON CONFLICT DO NOTHING` (Task 3, 6).
3. Watermark с перекрытием 2 мин + `greatest()` в upsert (Task 6, 7).
4. `consumed` и `billed` — разные агрегаты одной таблицы через `filter (where success)`.

**Проверено на консистентность:** `NodeSubscriptionUsageRow` (Task 7) ↔ `SubscriptionUsageRow` proto (Task 4) ↔ `SubscriptionUsageInput` (Task 6) — 16 полей. `SubscriptionSummary` (Task 6) ↔ `Subscription` proto (Task 4) ↔ `SubscriptionInfo` (Task 8) — 33 поля. `QuotaSnapshotInput` (Task 6) ↔ `QuotaSnapshot` proto (Task 4) ↔ `QuotaMeasurement` Collector — 5 полей.

**Проверено по коду и закрыто (бывшие ⚠️):**
- Имя экспорта БД в форке — `getDbInstance()` из `src/lib/db/core.ts` (Task 1).
- Сигнатура `ServiceAuthClientInterceptor` — `(string callerId, string token)`, ставится поверх `GrpcDeadlineInterceptor`; у CollectorService сейчас s2s на Billing-клиенте нет, добавляем (Task 7).
- Dapper-маппинг — SQL-алиасами `snake_case as PascalCase` (нет `DefaultTypeMap.MatchNamesWithUnderscores`), row-классы в `Infrastructure/Persistence/` (Task 6).
- Имя gRPC-клиента в `BillingProvider` — `_client` не существует, добавить поле (Task 8).
- Конструктор `BillingApplicationService` — `quotaAdapters` опциональным 9-м параметром, 18 существующих мест в тестах не трогаем (Task 6).
- Осталось проверить при исполнении: структура пункта навигации `_AdminLayout` (скопировать соседний пункт целиком).

**Следующие этапы (отдельные задачи, общий интерфейс уже готов):**
- `AntigravityQuotaAdapter` — квота `isPercentageOnly` с нулевыми `used`/`total`, трафик на 98% чужой. Нужно решить, считать ли проценты по всему подключению.
- `ClaudeCodeQuotaAdapter` — окно с rate limit, длину окна провайдер не отдаёт.
- Поддержка f9router-нод.

## Известные ограничения этапа 1

1. **Сверку «получено клиентами» на dev-стенде провести не удастся** — в `billing.usage_records` за 8 декабря 0 записей, трафик MiniMax шёл мимо этого gateway. Ориентир на этапе 1: флаг `success` ноды. Реальную сверку делать на проде.
2. **Оценка ёмкости по MiniMax опирается на 13 снапшотов за один день** (`weekly: 99 → 78`). Это 21% окна — оценка надёжна, но при сбросе окна (15 декабря) ряд прервётся, и до накопления новой серии страница покажет «окно сбросилось».
3. **Курсор при рестарте Collector** хранится в Billing, поэтому переживает рестарт; при первом запуске `InitialLookback = 30 дней`.
