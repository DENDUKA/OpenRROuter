# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

> Общаемся и отвечаем пользователю **на русском языке**.

Это корневой индекс. У **каждого проекта в `src/` есть свой `CLAUDE.md`** с деталями
(bootstrap, слои, ключевые классы, подводные камни) — **читай его перед правкой сервиса**,
здесь только то, что видно лишь с уровня всего репозитория.

## Reasoning capability flow (2026-08-29)

9Router is the source of truth for per-model public reasoning levels through
`caps.reasoningEfforts` in its admin catalog. The additive Collector protobuf field carries
that list to WebApp; Billing persists the effective list and whether an administrator narrowed
it (`ReasoningEffortsOverridden`). ApiGateway accepts client reasoning fail-soft: invalid values
fall back to the model default, and fields are stripped for models without an effective list.
`/v1/models` exposes `supported_efforts` and `default_effort` only for controllable models.
For a 9Router combo, `caps.reasoningEfforts` is the fail-closed intersection of every fallback
model's levels: the fallback lists must match exactly, otherwise the effective list is empty.
It is never a union or the capability of the first fallback. The accompanying
`comboReasoningMembers` diagnostic list is a deterministic node snapshot for the admin UI.

## Agent workflow — обязательно

Эти правила сильнее любых других инструкций в этом файле. Нарушать нельзя.

- **Временные файлы агентов** — складывай разовые скрипты, диагностические выгрузки и другие
  вспомогательные файлы в `./temp/` в корне OpenRussiaRouter. Создавай папку при необходимости.
  Для параллельных задач используй отдельные подпапки. Постоянные скрипты проекта храни в их штатных каталогах.
- **Перед правкой сервиса** — прочитай его `CLAUDE.md`:
  `src/OpenRussiaRouter.{ApiGateway|AuthService|BillingService|ControlPlane|ContentService|CollectorService|WebApp}/CLAUDE.md`.
  Если правка касается общих библиотек — также `src/OpenRussiaRouter.BuildingBlocks/CLAUDE.md`
  и `src/OpenRussiaRouter.Contracts/CLAUDE.md`. В этих файлах — специфичные для сервиса паттерны,
  ловушки, порты,契约. Не правь сервис, не открыв его `CLAUDE.md`.
  Быстрый путь — команда `/svc <Service>` (читает нужные CLAUDE.md и выдаёт отчёт по
  observation-контракту); триггер на автоправку — skill `orr-service-edit`.
- **После завершения задачи** — обязательно проверь, что решение собирается:
  ```powershell
  dotnet build OpenRussiaRouter.sln --no-restore -nr:false -m:1
  ```
  `TreatWarningsAsErrors=true` — любой warning = ошибка сборки. **Не сдавай задачу с падающим build.**
  Чини причину warning'а, не глушить `#pragma`.
- **После завершения задачи — обнови документацию:**
  - изменения, затрагивающие весь проект/архитектуру/поток запроса/инварианты → в **этот корневой `CLAUDE.md`**;
  - изменения, специфичные для сервиса (порты, ключевые классы, паттерны, подводные камни) → в
    **`src/OpenRussiaRouter.<Service>/CLAUDE.md`** соответствующего сервиса.
  - Не описывай мелкие правки (косметический рефакторинг без смены контракта) — только то, что
    меняет контракты, инварианты, поток, порты, паттерны, подводные камни.
  - В `orr-team` доработки сайта идут от `orr-site-dev` к `orr-qa`, затем к `orr-docs`. Редактор
    работает по принятой тестировщиком версии. Сведения о реализации обновляются в действующих разделах.
- **Маркетинг и память агентов (`marketing/MarketingMemory.md`):**
  - При любых обсуждениях, планировании, анализе или запусках маркетинговых активностей (Яндекс Директ, рекламные кампании, таргет, SEO, тексты, промо, каналы привлечения, конверсии, гипотезы):
    1. **Перед началом работы** — обязательно прочитай `marketing/MarketingMemory.md`, чтобы знать контекст, протестированные гипотезы и не повторять прошлые ошибки.
    2. **После завершения работы или обсуждения** — обязательно обнови или дополни `marketing/MarketingMemory.md`:
       - дату и суть проведённых действий или тестов;
       - конкретные настройки, кампании, аудитории, креативы;
       - результаты и цифры (клики, CTR, CPA, конверсии, бюджет);
       - что пошло не так (ошибки, нецелевой расход, баги, отказы модерации);
       - выводы и рекомендации для будущих запусков агентов.
- **Команда `orr-marketing` (первый этап, без рекламных расходов):** профиль DSH `AgenTeams/orr-marketing.profile.yml` (капитан + 7 специалистов) и роли Codex `.codex/agents/*.toml`, исходники ролей — `AgenTeams/marketing/`, методы — `marketing/playbooks/`, навыки — `.agents/skills/orr-*` и закреплённые MIT-навыки Marketing Skills. Путеводитель — `marketing/README.md`, проверки — `marketing/STATUS.md`.
  - `lifecycle-marketer` готовит сегменты и пилоты по активации и возврату зарегистрированных пользователей через `orr-lifecycle`. Использует обезличенные агрегаты и согласует измерение с `marketing-analyst`. Отправку сообщений владелец поручает отдельно.
  - Общее состояние обеих сред — вне Git: `%LOCALAPPDATA%\Rawrter\Marketing` (`workflow.sqlite3`, `approvals.sqlite3`, `reports/`, `aggregates/`, `drafts/`, `credentials/*.dpapi`, `backups/`). Секреты — только DPAPI, в репозиторий/отчёты не попадают; ключ согласования не передаётся MCP-процессу.
  - MCP `orr-marketing` (`marketing/tools/server.py`, регистрация: `.codex/config.toml` → `orr_marketing`; DSH → `mcp-orr-marketing`; исходный широкий `yandex-ads-mcp` в DSH отключён): кабинет `denduka`, счётчик `111582266`, книга `13SKNgGLNRFUh49GpXY8tIqnImAmug4kgghkb0P2y5ng` зашиты. Только чтение источников + локальные задачи/черновики/запросы на изменение. Записи в Директ, произвольный URL/SQL и выбор кабинета отсутствуют.
  - **Инвариант расходов:** согласование изменения — только владелец через `marketing/tools/approve.ps1` (одноразовое, HMAC-подпись, привязано к версии-хешу, сроку; `confirm=true` без токена отклоняется; параметры изменены — согласование недействительно). Выполнение в рабочем Директе на первом этапе запрещено кодом; тестовый транспорт — только в unit-тестах.
  - Данные: атрибуция first/last/assist раздельно, каждый платёж в финансовом итоге один раз, непривязанные оплаты отдельно, группы < 5 скрыты, `null`/«недоступно» ≠ 0. Пополнения ≠ выручка услуг; прибыль/маржа/ROMI без фактических расходов не считаются.
  - **Wordstat API (2026-12-21):** подключён через сервисный аккаунт `orr-marketing-wordstat` (роль `search-api.webSearch.user`), ключ и `folderId` в DPAPI. Правило бюджета: **не более 500 ₽ собственных денег в календарный месяц**; стартовый грант **4000 ₽** (21.12.2026–19.02.2027) расходуется первым; `GetTop` = 20 ₽. Предохранитель — `marketing/tools/wordstat_budget.py` (SQLite, резерв/списание/unknown), настройки — `settings.json` (`wordstat_api_enabled`, `wordstat.monthly_real_money_limit_rub`, `wordstat.grant.*`), остаток — `marketing_source_status.wordstat_budget`. Плановые health-проверки Wordstat не вызывают; лимит/грант без владельца не менять; для массовых данных — бесплатный импорт выгрузки.
  - **Codex CLI (2026-12-21):** установлен внутри приложения ChatGPT (`OpenAI.Codex`, `app\resources\codex.exe`, v0.179.0-alpha.5.1; вход ChatGPT); обёртка `C:\Users\pro\.local\bin\codex.cmd` + `codex-locate.ps1`. `versions.py` фиксирует версию/путь; `comment.py` разрешает exe через `codex_cli.py`, читает stdin в UTF-8. `codex exec` и `comment.codex_comment` проверены вживую; Codex видит проектные skills и 7 субагентов. Лишние глобальные ECC-навыки убраны в архив `%LOCALAPPDATA%\Rawrter\Marketing\backups\skills-trim-2026-12-21\` (325 из `~/.codex/skills`, 328 из `~/.dsh/skills`; `C:\Users\pro\ECC\skills` сохранён, манифест `skills-trim-manifest.json`); активны проектные 17, research-навыки, `coderun-cp`/`csharp-cp-perf` (DSH) и 27 общих `~/.agents/skills`; предупреждение Codex о бюджете навыков ушло. Автокомментарии в расписании включаются только `ORR_MARKETING_CODEX_COMMENT=1` (сейчас выключены).
  - Расписание: Планировщик Windows, задание «ORR Marketing Daily Health» на 10:00 локального времени (= 09:00 МСК); первый этап — только техническая проверка источников, расходные проверки и рекомендации выключены. Пропущенные дни помечаются `late: true`, повторный запуск за период не создаёт дубль. Отправка в бот (`marketing_report`, `POST /v1/events/marketing-report`) включается только `ORR_MARKETING_SEND_ENABLED=1`; статусы `pending/sent/failed/unknown`, `unknown` требует ручной сверки; токен Telegram-бота на ПК не хранится.
  - Неподтверждённые подключения и решения владельца (2026-12-21): Google Sheets API — токен пока не выдан (задача №2); живая выгрузка `rawrter.marketing.export.v1` → `rawrter-analytics` — источник уточняется (задача №4); выкладка обновлённого бота — **отложена**, без отдельного поручения не выкатывать (задача №5, blocked); отдельная учётная запись Windows для фоновых задач — ожидает решения (задача №6). Не обозначать их как подключённые.

## Agent harness (`.opencode/`)

Действия агента зафиксированы в командах и skill'ах (авто-обнаруживаются из `.opencode/`):

| Элемент | Тип | Назначение |
|---|---|---|
| `/svc <Service>` | command | Подготовка к правке сервиса: читает его `CLAUDE.md` + shared-библиотек, отчёт по observation-контракту. Реализует правило «Agent workflow» |
| `/migrate <area>` | command | Микро-инструмент для high-risk SQL-миграций: следующий числовой префикс, иммутабельность, шаблон |
| `/build-test [Service\|all]` | command | Сборка + тесты solution'а или одного сервиса с обязательными флагами |
| `/deploy [Service\|all]` | command | Деплой изменившихся сервисов на прод через `update-orr.sh` |
| `/add-task <title>` | command | Добавить задачу в `.opencode/tasks.md` со следующим ID, `status=todo` |
| `/start-task [<PREFIX>-NNN]` | command | Запустить отдельный агент `task-worker` (через task tool): берёт свободную задачу, помечает `in_progress`, реализует, собирает, переносит выполненную в архив |
| `orr-service-edit` | skill | On-demand триггер: при правке `src/OpenRussiaRouter.*/` напоминает открыть per-service `CLAUDE.md`. Это маршрутизатор к файлам, не копия |
| `task-worker` | agent (subagent) | Автономный исполнитель одной задачи из `.opencode/tasks.md`; владеет циклом claim→implement→build→archive. Запускается через `/start-task` |

### Файлы задач — два, и задача живёт ровно в одном

- **`.opencode/tasks.md` — активный бэклог.** Только `todo`, `in_progress`, `blocked`.
  Все новые задачи (`/add-task`) пишутся сюда.
- **`.opencode/tasks-done.md` — архив выполненных.** Только на дозапись, вручную не редактируется.

**Перевод в `done` — это перенос, а не смена строки статуса.** `task-worker` проставляет
`status: done` + `completed`, **дописывает блок целиком в конец `tasks-done.md`** и только
после этого **вырезает его из `tasks.md`**. Порядок именно такой: падение между шагами даёт
дубль (чинится вручную), а не потерянную задачу. `status: done` в `tasks.md` — признак
незавершённого переноса.

`blocked` в архив **не** переезжает — это не «выполнено», такие задачи остаются в бэклоге
с `blocked_reason`.

**ID не переиспользуются.** Следующий номер `/add-task` считает по максимуму **обоих** файлов
в рамках префикса (`<PREFIX>-NNN`; `T-` — разовые задачи по репозиторию, остальные префиксы —
свои пачки со своей нумерацией с 001). Считать только по `tasks.md` нельзя — номера
выполненных задач там уже не видны, и новая задача переиспользует чужой ID.

Контракты observation/error-recovery (status / summary / next_actions / artifacts; root cause /
safe retry / stop condition) зашиты в тела команд по скилу `agent-harness-construction`.

**Permissions** (`opencode.jsonc`): автопилот для всей обычной работы; необратимые операции
(force-push, `--amend`, `git reset --hard`, удаление веток/контейнеров/`volume`, `kubectl delete`,
`dropdb`, `DROP DATABASE|TABLE`, `TRUNCATE`) переведены в `ask`. Порядок правил bash: catch-all
`*: allow` первым, узкие `ask` последними (opencode: выигрывает **последнее** совпадение).

## DSH AgentTeams для OpenRussiaRouter и OmniRoute

[AgenTeams](AgenTeams/README.md) содержит профиль `orr-team`, инструкции капитана и десять ролей.
Команда запускается из корня OpenRussiaRouter, репозитория сайта. Роли `omniroute-sync` и
`omniroute-deploy` ведут релиз форка. `omniroute-node` настраивает и проверяет комбо на ноде,
`orr-site` публикует это комбо в каталоге сайта и проверяет публичный API. `orr-site-dev` развивает
код OpenRussiaRouter, `orr-qa` проверяет доработки, а `orr-docs` актуализирует руководства после приёмки. Цены продажи
согласовываются с владельцем. Агенты запрашивают доступ к сайту и нодам у капитана. Владелец
выдаёт доступ капитану вне файлов проекта и состояния команды. `orr-site` начинает с SSH и серверных
команд или PostgreSQL. Browser MCP используется для шагов, которые нельзя выполнить этим способом.
`orr-site-deploy` выкладывает сайт OpenRussiaRouter по инструкции ниже только по явному поручению
владельца и проверяет публичную работу сайта после выкладки.
После отчёта капитану DSH сжимает контекст сессии отправителя, когда агент заканчивает ход.
Профили `orr-site-dev` и `orr-qa` используют [навыки разработки и проверки](AgenTeams/README.md)
из `.agents/skills/`, адаптированные под инструменты решения.
`orr-telegram` готовит посты для канала Rawrter по запросу владельца. Капитан назначает публикацию
только после явного подтверждения версии поста и времени выхода владельцем.

## Build & Test

```powershell
# Флаги -nr:false -m:1 обязательны: без них некоторые Windows-песочницы
# падают на MSBuild node reuse с бессмысленной ошибкой.
dotnet restore OpenRussiaRouter.sln --configfile NuGet.Config -nr:false -m:1
dotnet build   OpenRussiaRouter.sln --no-restore -nr:false -m:1
dotnet test    OpenRussiaRouter.sln --no-build   -nr:false -m:1

# Один тестовый проект
dotnet test tests/OpenRussiaRouter.BillingService.Tests --no-build -nr:false -m:1

# Один тест по имени
dotnet test tests/OpenRussiaRouter.BillingService.Tests --no-build -filter "FullyQualifiedName~MyTest"

# Запуск сервиса локально
dotnet run --project src/OpenRussiaRouter.<Service>
```

SDK пиннится через `global.json` (8.0.420, `rollForward: latestFeature`).

### Инварианты сборки

- **Любой warning ломает build** — `Directory.Build.props`: `TreatWarningsAsErrors=true`,
  `AnalysisLevel=latest`. Чинить причину, не глушить точечными `#pragma`.
  NuGet `NU19xx` (транзитивные зависимости) не фейлят сборку.
- **Central Package Management** — `Directory.Packages.props` держит все версии.
  **Никогда не пиши `<PackageVersion>` в `.csproj`** — там только `<PackageReference Include="..." />`.
  Новый пакет = правка двух файлов.
- **Никакого Entity Framework нигде** — только Dapper + Npgsql. Не добавлять EF-пакеты,
  `DbContext`, EF-миграции.

### Тесты

- xUnit + FluentAssertions + Moq.
- **PostgreSQL-интеграционные тесты — на Testcontainers**: сами поднимают контейнер postgres,
  без Docker тихо скипаются. Переменные `ORR_{AUTH|BILLING|CONTROL}_POSTGRES_TEST_CONNECTION`
  только *переопределяют* строку подключения, они не включают тесты.
- **E2E — Playwright, opt-in**:
  ```powershell
  pwsh tests/OpenRussiaRouter.E2ETests/bin/Debug/net8.0/playwright.ps1 install chromium
  # конфиг: tests/OpenRussiaRouter.E2ETests/e2e.local.json (gitignored)
  ```

### pre-push хук собирает Docker-образы

`.githooks/pre-push` запускает `build-push.ps1` при push в `main` — собирает и пушит
изменённые образы сервисов в GHCR. Включается один раз: `git config core.hooksPath .githooks`.
Хук **никогда не блокирует push** (при ошибке делает `exit 0`) — сборку образов проверяй отдельно.

## Архитектура

OpenAI-совместимый LLM-шлюз с $-биллингом: .NET 8 микросервисы, между собой — gRPC.

| Проект в `src/` | Роль | Порт |
|---|---|---|
| `OpenRussiaRouter.ApiGateway` | Публичный HTTP-вход, OpenAI-совместимый API. Владеет схемой `gateway` (usage-outbox), миграции катает на старте | HTTP (в контейнере 8080) |
| `OpenRussiaRouter.AuthService` | Пользователи, сессии, API-ключи, email-верификация, инвайты, внешний логин (Google/Yandex; Telegram-вход — только для администраторов, привязка/отвязка Telegram — любому `Active`-аккаунту) | gRPC 5001 |
| `OpenRussiaRouter.BillingService` | Балансовый леджер, каталог моделей/цен, usage, платежи и FX, spend-лимиты, аномалии, теги | gRPC 5002 |
| `OpenRussiaRouter.ControlPlane` | Реестр нод 9Router, health, лизинг, capability-routing, синк ключей | gRPC 5003 |
| `OpenRussiaRouter.ContentService` | Каталог сторонних инструментов (Tools) для подключения к API; markdown-описания, картинки, s2s-защита админских RPC | gRPC 5007 |
| `OpenRussiaRouter.WebApp` | **Razor Pages** (не Blazor) — кабинет + админка, cookie-auth, чекаут платежей и вебхуки, локализация ru/en. Своей БД нет | HTTP 5004 |
| `OpenRussiaRouter.CollectorService` | Опрос нод/OpenRouter, in-memory кеш снапшотов. **БД нет**, состояние теряется при рестарте (by design) | gRPC 5005 |
| `OpenRussiaRouter.BuildingBlocks` | Money, TokenUsage, ошибки, миграции, телеметрия, gRPC-хелперы. Зависимостей на другие проекты solution нет | — |
| `OpenRussiaRouter.Contracts` | `.proto` (источник истины gRPC) + ручные DTO. Зависит только от BuildingBlocks | — |

**9Router в репозитории исходниками не лежит** — вопреки старой доке, папки `src/OpenRussiaRouter.9Router`
нет и в solution он не входит. Это внешний компонент: образ f9router (`data/f9router-docker`,
`deploy/compose/update-9router.sh`), ранбуки — `docs/9router-*.md`. Ноды 9Router видны системе
только через ControlPlane и их admin API.

Вне solution, но в репозитории: `docs-site/` — публичная документация на **VitePress**
(отдельный npm-проект со своим `Dockerfile`, `npm run docs:dev` / `docs:build`;
`dotnet build` его не собирает, CI-шаги для .NET его не трогают), `db/migrations/` — SQL-миграции,
`deploy/` — compose+Caddy+Grafana для VPS, `infra/` — kustomize и Argo CD.
`tools/` (в т.ч. разовая утилита наполнения провайдеров `fill-providers`) **в git не хранится** —
каталог целиком в `.gitignore`, это локальная песочница.

#### SEO-контур `docs-site` (`.vitepress/config.mts`)

Документация смонтирована под `/docs/` (Caddy: `@docs path /docs /docs/*` → контейнер `docs`,
префикс **не** стрипается), поэтому у неё свой, независимый от WebApp набор SEO-сигналов:

- **`hostname` в опции `sitemap` обязан включать `/docs/`** — VitePress склеивает его с маршрутом
  как есть и `base` сам не подмешивает. С голым origin в `/docs/sitemap.xml` уезжают URL без
  префикса, то есть 404 на каждой строке.
- **Опция `sitemap` не добавляет canonical** — canonical, OG/Twitter и hreflang проставляет
  `transformHead`.
- **У документации свой набор локальных URL** — `/docs/` (ru) и `/docs/en/`, деревья зеркальны
  1:1. hreflang взаимные + self-referencing; 404 исключена (у неё нет пары). Ломается
  зеркальность — ломается кластер. Английское дерево вложено **внутрь базы `/docs/`**, а не под
  сайтовый префикс `/en`, поэтому WebApp отдаёт `/en/docs*` редиректом на `/docs/en*` и в свою
  карту сайта английскую документацию не кладёт.
- **`x-default` в docs-site указывает на русскую версию, в WebApp — на английскую.** Расхождение
  намеренное и его не надо «выравнивать»: у документации это исторический выбор, у сайта
  x-default обслуживает рынки за пределами русскоязычного (см. SEO-024).
- **Обе карты сайта перечислены в `robots.txt` WebApp**: динамическая `/sitemap.xml` знает про
  `/docs/` ровно один URL (конечный URL документации) и содержимое раздела не покрывает.
- **Счётчик GA4 у документации свой, но поток — общий с сайтом.** `head` в `config.mts` ставит
  тот же `G-38042Y9GW4`, что и layout WebApp: layout сюда не доезжает (отдельный контейнер),
  а отдельное свойство рвало бы сессию на переходе сайт → документация. Consent Mode
  выставляется **до** `gtag.js` по cookie `orr_consent` (её пишет баннер WebApp, тот же origin);
  своего баннера у документации нет — зашедший сразу на `/docs` остаётся в `denied`.
  Переходы внутри VitePress — `pushState`, их считает Enhanced Measurement свойства
  («page changes based on browser history events»); ручной `page_view` не шлём, он дал бы дубль.
  Метрики (`ym`) в документации по-прежнему нет.
- Юридических страниц в docs-site **нет** — их единственный дом это `/legal/*` в WebApp
  (причина — в [WebApp/CLAUDE.md](src/OpenRussiaRouter.WebApp/CLAUDE.md)).
- **Артефакты сборки в git не хранятся** — `node_modules/` и `.vitepress/{dist,cache}/` закрыты
  корневым `.gitignore` (шаблоны с `**/`: без него путь со слэшем якорится к корню репозитория
  и `docs-site/` не попадает под правило) и продублированы в `docs-site/.dockerignore`.
  `.dockerignore` нужен именно рядом с `Dockerfile`: образ собирается с `context: ./docs-site`,
  корневой на этот контекст не действует. Без него `COPY . .` клал локальное `node_modules`
  поверх установленного в образе — с бинарниками под чужую платформу и виндовыми шимами в `.bin`
  (отсюда и заметка в `Dockerfile` про exec-бит и `EXIT 126`).
- В git лежат только исходники: `.vitepress/config.mts`, `.vitepress/theme/` и markdown-страницы.
  `docs-site/Dockerfile` собирает сайт сам, поэтому **правки конфига доезжают до прода только
  пересборкой контейнера `docs`**.

### Поток `POST /v1/chat/completions`

0. Rate limit (`GatewayRateLimiting`, политика `gateway-chat`): fixed-window per-API-key
   с фолбэком per-IP, секция `RateLimiting`, при `Enabled=false` — no-op. Отказ — 429
   в OpenAI-формате ошибки + `Retry-After`.
1. Bearer-токен (`sk-or-*`) → валидация в AuthService (UserId, ApiKeyId, IsAdmin).
2. Баланс, spend-лимиты ключа (суточный/недельный) и доступность модели в BillingService.
   Здесь публичный `ModelId` (`ORR/GLM-4.7`) резолвится во внутренний `RouterModelId` (`glm-4.7`).
   Billing отдаёт и цены модели; gateway (`SpendBudgetGuard`, T-070) по ним оценивает вход:
   не покрывается остатком → 402, иначе урезает `max_tokens` под остаток.
   **Инвариант денег (T-070):** списание usage зажато остатком и сериализовано `for update` —
   баланс не уходит в минус и не «застревает» на копейках. Раньше all-or-nothing-списание
   оставляло остаток, который проходил pre-check `balance > 0`, и запросы шли бесплатно
   бесконечно (инцидент 2026-09-28).
3. Выбор ноды в ControlPlane — **передаётся `RouterModelId`**, иначе capability-store
   не сматчит модель. Capability-aware, при пустом store — fallback на least-load.
4. Патч тела: `model` заменяется на `RouterModelId`. Если id модели содержит "gemini" —
   `GeminiSchemaPatcher` инлайнит `$ref`/`$defs` в схемах тулов (Gemini их не принимает).
5. Проксирование: YARP (non-streaming) либо `HttpCompletionOption.ResponseHeadersRead` (streaming).
   Ретраи на другие ноды при 5xx, 429, **404** (нода не обслуживает модель — нет активных
   credentials провайдера или модели нет в её каталоге) и сетевой ошибке — цикл до
   `GatewayRetry:MaxRouterAttempts` (дефолт 5), только пока первый байт не ушёл клиенту.
   Остальные 4xx — клиентские, отдаются как есть. При исчерпании capable-нод клиенту
   уходит ошибка последней ноды (pass-through), не безликий 503.
6. Usage вынимается из JSON-тела или из финального SSE-чанка (`include_usage`).
7. Событие usage кладётся в **PostgreSQL-outbox** (`db/migrations/gateway/`,
   `PostgresUsageOutboxRepository` + `UsageOutboxDispatcher`), лиза освобождается.

### Эндпоинты gateway и что из них биллится

`MapGatewayEndpoints` (`Application/Extensions/ApiGatewayExtensions.cs`) вешает пять
проксирующих POST-а (все под rate-limit-политикой `gateway-chat`) и четыре GET-а:

| Эндпоинт | Handler | Usage / биллинг |
|---|---|---|
| `POST /v1/chat/completions` | `ChatCompletionHandler.HandleAsync` | outbox (токены из тела) |
| `POST /v1/chat/completions/stream` | `ChatCompletionHandler.HandleStreamAsync` | outbox (токены из финального SSE-чанка) |
| `POST /v1/messages` | `MessagesHandler.HandleAsync` (Claude Code / Anthropic Messages) | outbox (токены из ответа / Anthropic SSE stream, с поддержкой кэша и `_orr_raw`) |
| `POST /v1/audio/speech` | `TextToSpeechHandler` | outbox; **`output_tokens` = число Unicode-символов `input`** |
| `POST /v1/images/generations` | `ImageGenerationHandler` | **никакого usage не пишется — запросы не биллятся** |
| `GET /v1/models`, `/health`, `/ready` | `ModelsHandler` / инлайн | — |
| `GET /robots.txt` | инлайн `User-agent: *` / `Disallow: /` | — |

Все ответы API получают `X-Robots-Tag: noindex, nofollow`; это не меняет тела, коды или streaming-контракт.

Все проксирующие POST-ы идут через `GatewayPipeline`
и один и тот же retry/failover-цикл по нодам (`MaxRouterAttempts = 5` в image/tts/messages-хендлерах).

### Общие для всех сервисов паттерны

- **Repository**: `I{Service}Repository` с двумя реализациями — Dapper/Postgres и in-memory
  (in-memory используется в unit-тестах).
- **Регистрация в DI**: extension-методы `Add{Service}Infrastructure()` / `Add{Service}Application()`
  в `Infrastructure/Startup/`.
- **SQL-миграции**: сырые `.sql` в `db/migrations/{auth|billing|control|gateway|analytics|content}/`,
  применяются на старте через `PostgresSqlMigrationRunner`. Новый файл — со следующим
  числовым префиксом. Файлы неизменяемы: применённую миграцию не редактируем, добавляем новую.
- **gRPC-контракты**: `.proto` в `src/OpenRussiaRouter.Contracts/Protos/` —
  `auth.proto`, `billing.proto`, `control-plane.proto`, `collector.proto`, `content.proto`.
- **gRPC-инфраструктура**: в `BuildingBlocks/Grpc/` лежат `GrpcDeadlineInterceptor`
  (`GrpcServices:CallDeadlineSeconds`, дефолт 30) на всех клиентах, клиентская половина
  межсервисной аутентификации `ServiceAuthClientInterceptor` и серверный
  `ServiceAuthInterceptor` с `ServiceAuthOptions`/`ServiceAuthServerOptions`. Каждый сервис
  конфигурирует свой набор защищённых методов через `ServiceAuthServerOptions.ProtectedMethods`
  в DI. На серверах ApiGateway, AuthService, ControlPlane и CollectorService s2s-проверки нет.
  Structured gRPC error details пока нет (PLATFORM-002).
- **Correlation ID**: заголовок `X-Correlation-Id` → `CorrelationIdReader` → контекст Serilog.
- **Конфигурация gRPC-адресов**: секция `GrpcServices` в `appsettings.json` потребителя
  (`Auth` → `http://localhost:5001`, `Billing` → `:5002`, `ControlPlane` → `:5003`,
  `Collector` → `:5005`, `Content` → `:5007`).
- **Порт 5006 не занимать**: в compose (`deploy/compose/compose.yml`, `compose.prod.yml`) это
  HTTP-эндпоинт коллектора (`5006:8080`), по нему же ходит health-чек в `update-orr.sh`.
  Новым сервисам — следующий свободный порт.

### Карта страниц WebApp

**Кебаб-кейса в маршрутах нет.** Страницы без явного `@page "/..."` получают путь из имени
файла как есть, в нижнем регистре: `Workspace/ApiKeys.cshtml` → `/workspace/apikeys`, а не
`/workspace/api-keys`. Не угадывай путь — проверяй по `@page` или по имени `.cshtml`.

Публичные: `/` (лендинг), `/login` (пароль, Google/Yandex OAuth, Telegram Login Widget — только
для администраторов), `/signup` → `/verify-email`, `/forgot-password` →
`/reset-password`, `/invite/{token}`, `/models`, `/models/{provider}/{slug}`, `/providers`,
`/providers/{id}`, `/tools`, `/tools/{id}`, `/docs`, `/support`, `/legal/offer`,
`/legal/privacy`, `/pay/mock/{paymentId}`, `/logout`,
`/login/externalcallback` (возврат из Google/Yandex OAuth).

Кабинет: `/workspace` (редирект на `/workspace/apikeys`), `/workspace/apikeys`,
`/workspace/apikeys/limits`, `/workspace/activity`, `/workspace/credits`,
`/workspace/paymentsuccess`, `/workspace/settings`.

Админка: `/admin`, `/admin/users`, `/admin/users/{userId}/edit`, `/admin/topups`, `/admin/models`,
`/admin/models/sync`, `/admin/models/prices`, `/admin/tags`, `/admin/providers`, `/admin/tools`, `/admin/tools/edit/{id?}`,
`/admin/nodes`, `/admin/nodes/{nodeId}`, `/admin/nodes/{nodeId}/edit`,
`/admin/nodes/{nodeId}/provider-limits`, `/admin/anomalies`, `/admin/requests`, `/admin/broadcast`,
`/admin/gatewaytest`.

### Telegram-вход (только администраторы)

Telegram Login Widget встроен в `/login` (вход) и `/workspace/settings` (привязка/отвязка
администратором) и работает через AuthService. **Telegram-вход не создаёт и не привязывает
аккаунт автоматически:** вход разрешён только по уже существующей записи `auth.external_logins`
с `provider = "telegram"` и только аккаунту с ролью `Admin`; legacy
`LoginOrRegisterWithExternalProvider(provider = "telegram")` всегда отклоняется
`telegram_admin_only`. Новые RPC `LoginWithLinkedExternalProvider`, `LinkExternalProvider`,
`UnlinkExternalProvider`, `ListExternalProviders` — аддитивное расширение `auth.proto`; миграций
нет (используется `unique(provider, provider_sub)` в `auth.external_logins`). Детали проверки
подписи, CSP и обработчиков — в [WebApp/CLAUDE.md](src/OpenRussiaRouter.WebApp/CLAUDE.md),
политика и репозиторий — в [AuthService/CLAUDE.md](src/OpenRussiaRouter.AuthService/CLAUDE.md).

**Конфигурация.** WebApp читает `Telegram:BotToken` и `Telegram:BotUsername` (env
`Telegram__BotToken`/`Telegram__BotUsername`; в `deploy/compose/compose.prod.yml` они берутся из
`TELEGRAM_LOGIN_BOT_TOKEN`/`TELEGRAM_LOGIN_BOT_USERNAME`). Оба значения обязательны: при пустом
любом из них виджет скрыт, POST-обработчики возвращают 404, а CSP не расширяется
(`telegram.org` и `'unsafe-eval'` в `script-src`, `oauth.telegram.org` в `frame-src`
добавляются только при включённом входе; `'unsafe-eval'` нужен виджету, который разбирает
`data-onauth` через `eval`). `Telegram:BotToken` — секрет: только env/secret, не в git и не в логах;
`BotUsername` указывается без `@`. Виджет встраивается без `data-request-access="write"`:
бот не запрашивает право писать пользователю — это касается и входа, и привязки Telegram для
бонуса за канал.

**Шаги владельца для запуска (прод-предпосылки проверены 2026-12-22, только чтение):**

1. Выбрать бота. Существующий бот `rawrter-tg-bot` (`@rawrtersupbot`) технически подходит:
   long polling и Login Widget не конфликтуют, webhook не установлен. Отдельный бот нужен только
   для брендирования виджета или изоляции токена.
2. В `@BotFather` выполнить `/setdomain` для выбранного бота и указать `rawrter.com` (без
   `https://`). Без этого embed Login Widget отвечает `Bot domain invalid` даже при валидных ключах.
3. В `/opt/orr/.env` на прод-хосте (вне git) добавить `TELEGRAM_LOGIN_BOT_TOKEN` и
   `TELEGRAM_LOGIN_BOT_USERNAME`; username — без `@`. Если используется существующий бот, токен
   уже лежит в `/opt/rawrter-tg-bot/.env` и в документацию/отчёты не переносится.
4. Убедиться, что `deploy/compose/compose.prod.yml` (а не только `/opt/orr/compose.yml`, который
   перезаписывается при выкладке) содержит маппинг `Telegram__BotToken`/`Telegram__BotUsername`
   в `webapp`; выкатить обычным `update-prod.sh` (он пересобирает все .NET-сервисы; отдельной
   миграции БД нет).
5. Войти администратором, в `/workspace/settings` привязать свой Telegram, затем выйти и войти
   через виджет на `/login`. Вход по Telegram для не-администраторов запрещён; привязка/отвязка
   Telegram в AuthService разрешена любому `Active`-аккаунту (нужна для бонуса за канал), но
   панель Telegram-входа в `/workspace/settings` по-прежнему показывается только администратору.

### Бонус за Telegram-канал

Отдельный промо-бонус (`LedgerEntryType.TelegramChannelBonus`, ключ идемпотентности
`telegram_channel_bonus:{userId}`) не заменяет стартовый бонус после подтверждения email
(`Promo1`) и бонус первого пополнения. Он начисляется один раз в USD, если пользователь привязал
Telegram и состоит в настроенном канале; леджер пишется с `IsUserPayment=false`, поэтому бонус не
считается платным пополнением и не влияет на `HasUserHadPaidTopUp`/бонус первого пополнения.
Отдельной SQL-миграции не требуется: используется существующая таблица `billing.ledger_entries`
и её unique-индекс по `idempotency_key`.

- **Настройки (Admin → `/admin` → Promotions):** ключи `billing.platform_settings`
  `promotions.telegram_channel.enabled` (дефолт `false`), `amount_usd` (дефолт `0.40`, допустимо
  `0.01..100`), `url` (`t.me`/`telegram.me`, нормализуется в `https`, query/fragment
  отбрасываются), `chat_id` (`@username` 5..32 или числовой Telegram id) и `admin_only`
  (дефолт `true`). При невалидных значениях сохранение не выполняется. Старые ключи
  `promotions.start_balance.*`/`promotions.first_top_up.*` не меняются.
- **Видимость и доступ:** карточка «Telegram-канал» в `/workspace/settings` скрыта, пока бонус
  выключен, не заданы URL и chat id или пользователь не `Active`; при `admin_only=true` её видит
  только Admin, при `false` — любой `Active`-пользователь. POST-обработчики
  `LinkChannelTelegram`/`CheckTelegramChannel` возвращают 404 для выключенного/недостроенного
  бонуса и 403 для неподходящего пользователя; проверка выполняется на сервере. Привязка
  виджетом дополнительно требует настроенного Telegram-входа (`Telegram:BotToken` и
  `Telegram:BotUsername`), иначе `LinkChannelTelegram` отдаёт 404; для уже привязанного Telegram
  работает `CheckTelegramChannel`.
- **Приглашение на главной:** в панели «Быстрый старт» показывается блок с иконкой Telegram и
  ссылкой на `https://t.me/rawrter`; при активном публичном бонусе — с суммой из настроек.
  Авторизованному пользователю, уже получившему `TelegramChannelBonus`, блок не рендерится
  (статус проверяется через Billing; при ошибке проверки блок остаётся видимым).
- **Поток начисления:** пользователь привязывает Telegram виджетом (подпись проверяет
  `TelegramLoginVerifier`, привязка идёт в `AuthService.LinkExternalProviderAsync` и разрешена
  `Active`-аккаунту), после чего WebApp сразу проверяет членство в канале через `tg_bot`
  (`POST /v1/telegram/channel-member`, Bearer существующего `Support:Bot:AuthToken`) и при
  подтверждённом членстве вызывает `BillingService.GrantTelegramChannelBonus` с s2s-caller
  `webappadmin`. Для уже привязанного Telegram доступна только кнопка «Проверить подписку»;
  повторное начисление невозможно (возвращается существующая запись). Telegram-вход на `/login`
  при этом остаётся только для администраторов.
- **tg_bot и отдельный бот-проверяющий:** нужен отдельный бот, его токен задаётся необязательной
  переменной `TELEGRAM_CHANNEL_BOT_TOKEN` в `/opt/rawrter-tg-bot/.env`, а не в env WebApp.
  `@rawrtersupbot` (`TELEGRAM_BOT_TOKEN`, основной бот с меню и уведомлениями) для
  `getChatMember` не используется. WebApp новых env-ключей не получает: клиент проверки членства
  ходит на origin существующего `Support:Bot:Endpoint` с `Support:Bot:AuthToken` (в prod compose
  они уже заданы).

**Шаги владельца.** Канал и отдельный бот ещё не созданы; по умолчанию бонус выключен, а блок в
кабинете скрыт.

1. Создать Telegram-канал.
2. Создать отдельного бота в `@BotFather`; это не `@rawrtersupbot` и не бот Telegram-входа.
3. Добавить бота-проверяющего администратором канала — иначе `getChatMember` не отдаст статус
   участника.
4. Записать токен бота в `TELEGRAM_CHANNEL_BOT_TOKEN` в `/opt/rawrter-tg-bot/.env` (вне git;
   основной `TELEGRAM_BOT_TOKEN`, прокси Bot API и прочие настройки бота не меняются) и
   пересоздать контейнер бота, чтобы переменная применилась.
5. В `/admin` → Promotions заполнить Telegram Channel Bonus (включить, URL канала, `@username`
   или числовой chat id, сумма, при необходимости снять `admin_only`) и сохранить.
6. Проверить в `/workspace/settings` от имени подходящего пользователя: привязка Telegram,
   проверка подписки и однократное начисление. Подробности контракта — в
   [BillingService/CLAUDE.md](src/OpenRussiaRouter.BillingService/CLAUDE.md),
   [WebApp/CLAUDE.md](src/OpenRussiaRouter.WebApp/CLAUDE.md) и [tg_bot/README.md](tg_bot/README.md).

## Платежи и пополнение баланса

Разделение ответственности жёсткое, не нарушать:

- **BillingService — единственный владелец денег.** Считает `credited_usd` по собственной
  доверенной FX-котировке (`FxQuoteService`, источник ЦБ РФ + `MarkupPercent`, фолбэк-курсы
  в `ExchangeRateOptions.Fallback`, котировка живёт 48ч). Авторитетные min/max суммы пополнения —
  тоже здесь (`PaymentOptions`). Таблица платежей — миграции `db/migrations/billing/013_payments.sql`
  и `016_promo_settings_and_payment_fields.sql`.
- **WebApp — только оркестрация чекаута и приём вебхуков.** Страницы вызывают
  **только `PaymentCheckoutService`**, никогда `BillingProvider.CreatePayment` / `AttachProviderRef`
  напрямую. Флоу: Billing создаёт строку и `payment_id` (= `order_id`) → провайдер отдаёт свой id
  и pay URL → `AttachProviderRef` атомарно их привязывает.
- **Провайдеры** за `IPaymentProvider` + `PaymentProviderRegistry`: `mock` (только dev),
  `rollypay` (СБП-агрегатор, `Services/Payments/Rollypay/`),
  `robokassa` (карты, в т.ч. иностранные, `Services/Payments/Robokassa/`; у магазина нет пароля №2/ResultURL,
  оплата подтверждается уведомлением **ResultUrl2** — JWS RS256 с зашитым сертификатом Robokassa, order id
  едет в query вебхука и привязан к подписанному `invId`) и
  `yandexpay` (sandbox, карта, `Services/Payments/YandexPay/`). Активный публичный провайдер
  выбирается `Payments:ActiveProvider`; пустое значение просто выключает публичные платежи.
  Yandex Pay используется только через admin-only эндпоинт чекаута и не зависит от `ActiveProvider`.
- **`PaymentStartupGuard`** падает на старте, если вне Development активен `mock` или
  неизвестный провайдер. Не ослаблять — мок не должен быть доступен в проде.
- **Вебхук** — `PaymentWebhookEndpoint.Map(app)`: анонимный (провайдер не может залогиниться),
  per-IP rate limit, лимит размера тела, **verify-then-parse по сырому телу**
  (`RollypayWebhookVerifier`). Незаконфигуренный секрет → 401, а не пропуск.
  Yandex Pay вебхук (`POST /v1/webhook`) — JWT ES256, верификация через JWK-ключи
  (`YandexPayWebhookVerifier`), `merchantId` валидация, сумма для `CAPTURED` подтягивается
  из Merchant API.
- **`PaymentReconciliationWorker`** добирает статусы: `Created` без оплаты уходит в `Expired`.

Страницы: `/workspace/credits` (пополнение), `/pay/mock/{paymentId}` (dev-заглушка оплаты),
`/workspace/paymentsuccess`, `/admin/topups` (история пополнений по всем пользователям).

## Лимиты, метрики, продуктовая аналитика

- **Офлайн-конверсии Яндекс Метрики** используют разделённое хранение: WebApp после согласия
  сохраняет связь `user_id → _ym_uid` в `analytics.yandex_metrika_identities`, а BillingService
  атомарно пишет `topup_completed` и первый оплачиваемый `first_api_request` в
  `billing.yandex_metrika_offline_conversion_outbox`. Воркер BillingService подставляет ClientID,
  отправляет CSV в Management API и сверяет статус загрузки; отсутствие ClientID не теряет событие.
  Удаление продуктовой аналитики пользователя обязано удалить и эту связь.

- **`LimitMetrics`** (`BuildingBlocks/Metrics/`) — единый счётчик отказов по лимитам,
  в Prometheus как `orr_limit_rejections_total`. Метки узкие (`limit_type` × `subject`,
  ~5 серий). **В лейблы нельзя класть api key id / user id / ip** — неограниченная
  кардинальность на публичном эндпоинте. Разрезы «кто именно упёрся» берём SQL-панелями
  поверх `billing.usage_records`, не метриками.
- **Продуктовая аналитика** (`BuildingBlocks/Analytics/`): очередь + фоновой флаш
  (`ProductAnalyticsEventQueue` → `ProductAnalyticsFlushWorker`) в `analytics.events`.
  Есть no-op реализация, псевдонимизация пользователя (`UserPseudonymizer`) и путь стирания
  (`IProductAnalyticsErasure`). Схема — `db/migrations/analytics/`.
- **Трафика сайта система не считает сама** — это делает Яндекс.Метрика (счётчик в layout WebApp,
  секция `Analytics`). Собственный контур (`analytics.site_visits`/`visit_sessions`,
  `SiteVisitTrackingMiddleware`, компакт в BillingService, страницы `/admin/visitors`
  и `/admin/sessions`, секция «Посетители сайта» в дашборде `ORR Users`) **удалён**, обе таблицы
  дропает миграция `db/migrations/analytics/004_drop_site_visits.sql`. Не реинтродьюсить:
  дублировать Метрику своим трекером незачем. `analytics.events` (продуктовая аналитика) —
  отдельный, живой конвейер.
- **Метрики нод и провайдеров пишет CollectorService** (`ProviderQuotaMeter`) — остатки квот
  (`orr_provider_quota*`), потолок окна и момент его обнуления (`orr_provider_quota_limit`,
  `orr_provider_quota_reset_seconds`; **длину окна — «5-часовой», «недельный» — не сообщает
  ни один провайдер**, она оценивается по горизонту до сброса и на дашборде помечена «~»),
  их читаемость (`orr_provider_quota_status` + `reason`) и полный срез
  «что нода отдаёт на подключении» — `orr_node_model_catalog{node_id, provider, connection_id,
  model_id, router_model_id, billing_state}`, где `billing_state` ∈ `enabled|disabled|absent`
  (закрытый список `ModelBillingStates`). Это единственный источник «моделей, которых нет
  в каталоге ORR»: в БД связки нода↔подключение↔модель не существует вообще, она живёт только
  в in-memory снапшоте коллектора и в этих метриках.
- Дашборды Grafana и конфиг Prometheus для прода — в `deploy/compose/grafana/`
  и `deploy/compose/prometheus.prod.yml`. Дашборды: `ORR Limits` (лимиты и квоты),
  `ORR Product Analytics` (псевдонимные события), `ORR Users` (рост, retention; строится по
  `auth`+`billing`, трафик сайта смотрим в Яндекс.Метрике), `ORR Nodes & Provider Limits`
  (`nodes-providers.json` — список нода → подключение провайдера → квоты и модели).
- **В `ORR Nodes & Provider Limits` селектор `$node` фильтрует только детальный список.**
  Переменная — query по `control.router_nodes` (`__text` = имя, `__value` = id; колонка
  `character varying` без дефисов, поэтому значение совпадает с меткой `node_id` в Prometheus),
  `allValue = .*` под фильтр `=~"$node"`. Сводка по провайдерам намеренно остаётся по всему
  парку нод — ради этого у большой панели есть **отдельный нефильтрованный таргет `E`**
  (`orr_provider_quota_percent` без селектора). Уберёшь `E` или навесишь на него `$node` —
  сводка молча схлопнется до одной ноды.
- **Панель со смешанными датасорсами обязана быть `-- Mixed --`.** У большой панели
  `ORR Nodes & Provider Limits` четыре таргета в Prometheus и один (`D`) в Postgres.
  Grafana учитывает `datasource` **отдельного таргета** только если у панели на верхнем уровне
  стоит `{"type":"datasource","uid":"-- Mixed --"}`; с конкретным датасорсом все таргеты уходят
  в него, и Prometheus молча выбрасывает SQL-таргет (у него нет `expr`). Симптом — не ошибка,
  а исчезнувшие данные: в заголовках нод вместо имён сырые `node_id`, без плашек статуса
  и in-flight. Единственная такая панель в проекте; UI при этом честно рисует «D (ORR Billing)»,
  так что по редактору проблему не видно.
- **`ORR Nodes & Provider Limits` требует плагина** `marcusolsson-dynamictext-panel` 5.5.0
  (Business Text; 6.x уже требует Grafana 11, а в compose стоит 10.4.2). Ставится через
  `GF_INSTALL_PLUGINS` при старте контейнера, разметку строит JS в `options.afterRender`
  панели — поэтому там же включён `GF_PANELS_DISABLE_SANITIZE_HTML`. Верхняя `bargauge`-панель
  нативная и остаётся рабочей, даже если плагин не установился.
- **В `GF_INSTALL_PLUGINS` версия отделяется пробелом, не `@`**: `"<id> <version>"`.
  Grafana'вский `/run.sh` подставляет запись в `grafana cli plugins install` без кавычек, так
  что пробел даёт второй аргумент, а `id@version` уходит одним id и ловит `404: Plugin not
  found`. Entrypoint — `#!/bin/bash -e`, поэтому такой 404 роняет контейнер в CrashLoopBackOff,
  а не просто пропускает плагин.
- **В k8s-оверлее те же дашборды раздаёт `configMapGenerator grafana-dashboards-orr`**
  (`infra/kustomize/base/infra/kustomization.yaml`, файлы в `base/infra/dashboards/` — это
  **копии** `deploy/compose/grafana/dashboards/`, kustomize не умеет читать выше своей
  директории; правишь дашборд — правь обе копии). Для `ORR Nodes & Provider Limits` там же
  включены `GF_INSTALL_PLUGINS`/`GF_PANELS_DISABLE_SANITIZE_HTML` (`base/infra/grafana.yaml`),
  а под скачивание плагина grafana добавлена в `allow-external-egress` — иначе под
  крэшлупит на старте.
- **Панель нод берёт `control.router_nodes` из датасорса `ORR Billing`.** В compose auth,
  billing и control лежат в одной БД, в кластере они разнесены, поэтому `db-create`-job
  (`migration-job.yaml`) прокидывает в `orr_billing` **два** foreign schema через
  `postgres_fdw`: `auth` (панели ORR Users) и `control` (эта панель). Если сервис-владелец
  ещё не накатил миграции, job пропускает **только его** схему и следующий синк Argo
  повторяет.
- **Алерты Grafana уходят почтой не по SMTP.** На прод-хосте закрыт исходящий SMTP
  (25/465/587/2525), открыт только 443, поэтому native SMTP contact point не работает.
  Схема: правила `deploy/compose/grafana/provisioning/alerting/{rules,policies,contactpoints}.yaml`
  → webhook `POST http://webapp:8080/internal/alerts/grafana` (`AlertWebhookEndpoint`)
  → общая очередь писем WebApp → Brevo HTTP API (`Email:Transport=brevoApi`, ключ в
  `Email:BrevoApiKey`). Эндпоинт анонимный, но гейтится shared-токеном
  (`Alerting:WebhookToken`, приходит в `Authorization: Bearer` либо `X-Alert-Token`,
  сравнение constant-time); без `Alerting:WebhookToken`/`Alerting:EmailTo` он отдаёт 503,
  а не остаётся открытым. Payload парсится защитно: сломанный JSON уезжает письмом «как есть»,
  алерт не теряется.

## Два типа токенов 9Router — не путать

1. **Control Token** (на ноду). Лежит в `control.router_nodes.control_token` как
   **само значение токена**, а не имя секрета. Уходит как есть в
   `Authorization: Bearer <control_token>` к admin API ноды (`/api/integrations/*`).
   Никакого резолвинга через конфиг в `RouterNodeProvider` нет — и не надо
   реинтродьюсить `RouterHealthChecks:NodeTokens:{name}` (это было ошибкой в старой доке).
2. **Пользовательские API-ключи** (`sk-or-*`). Создаются в WebApp, хеш — в `auth.api_keys`,
   при создании пушатся на активные ноды, при отзыве деактивируются. Маппинг
   `(api_key_id, node_id, router_key_id)` — в `control.integration_key_sync`.

## Telegram-бот (`tg_bot/`)

Код служебного бота ведёт [`orr-tg-bot-dev`](AgenTeams/orr-tg-bot-dev.md) с приёмкой `orr-qa` и актуализацией документации через `orr-docs`.

По решению владельца production-исходники отдельного бота включены в этот репозиторий.
TypeScript/Node.js 24/Fastify, отдельный Compose-проект `rawrter-tg-bot`, не .NET-библиотека.
Перед правками читать `tg_bot/AGENTS.md` и `tg_bot/README.md`; обязательны npm typecheck/test/build.
Бот принимает Support/registration/topup/first-api-request/payment-created и получает суточную сводку через
закрытый HTTP API WebApp. Для маркетингового окружения добавлен `POST /v1/events/marketing-report`
(тип `marketing_report`: `reportType`, `period`, `severity`, `summary` до 800 символов; Bearer
`INBOUND_AUTH_TOKEN`, фиксированный получатель `TELEGRAM_CHAT_ID`, запрет email/токеноподобных строк;
включается `MARKETING_NOTIFY_ENABLED`, по умолчанию true). Меню бота содержит одну команду `quotas` — «Получить квоты провайдеров подключенных к нодам»:
long polling `getUpdates` принимает updates только из чата `TELEGRAM_CHAT_ID`, по команде бот присылает
inline-кнопки нод, а по выбранной ноде — сводку остатков квот провайдеров из
`/internal/bot/nodes` и `/internal/bot/nodes/{nodeId}/provider-quotas`. В сводке для `antigravity` показываются только summary-квоты `gemini_weekly` и `gemini_session` (при отсутствии обеих — все квоты), остальные провайдеры выводятся полностью. Ошибки WebApp и Telegram деградируют
до понятного сообщения и backoff, не роняя процесс. Топиков и ответов клиентам нет. Отдельную БД не создавать;
будущий доступ к существующей БД — только чтение, текущая очередь остаётся in-memory.

Для бонуса за Telegram-канал у бота есть необязательный `TELEGRAM_CHANNEL_BOT_TOKEN` (отдельный
бот-проверяющий; пусто — проверка выключена, остальной бот работает) и сервисный маршрут
`POST /v1/telegram/channel-member` (Bearer `INBOUND_AUTH_TOKEN`, строгий JSON
`{chatId,userId}`, ответ `{isMember,status}`, коды 200/400/401/502/503). Это не команда меню:
единственная команда `quotas`, long polling, уведомления и `/healthz` не изменились; токен
основного бота для `getChatMember` не используется, тело ответа Telegram и токены не логируются.
Канал и отдельный бот ещё не созданы, бонус по умолчанию выключен — шаги владельца выше в
разделе «Бонус за Telegram-канал».

Workflow `tg-bot.yml` проверяет/публикует образ, но не деплоит. Обновлённый `update-prod.sh`
после health-gate основных сервисов вызывает `update-tg-bot.sh`, который собирает бот из
`app/tg_bot`, сохраняет прежний Compose project и env-file `/opt/rawrter-tg-bot/.env`.
При неудаче бота откатывается только его image; основной сервис остаётся обновлённым.
Старую копию `/opt/orr/update-prod.sh` нужно один раз установить вручную после разрешения
владельца (инструкция в README бота); Git pull не заменяет эту копию автоматически.
Legacy `deploy-prod.yml`/`update-orr.sh` не обновляет бот. Внешняя проверка миграции ожидается.

## Деплой — граница ответственности

- **GitHub Actions** (`.github/workflows/build-deploy.yml`, прод — `deploy-prod.yml`):
  restore → build → test → push образов в `ghcr.io/denduka/<service>` с тегами
  `sha-<commit>` и `dev-latest`. Неизменённые сервисы пропускаются по path-детекту.
- **ContentService** добавлен во все compose-файлы (корневой `docker-compose.yml`,
  `deploy/compose/compose.yml`, `compose.prod.yml`), `prometheus.prod.yml`, CI workflow
  (`build-deploy.yml`, `deploy-prod.yml`), `build-push.ps1`, `update-orr.sh`/`update-prod.sh`,
  и kustomize-манифесты (`base/services/content-service.yaml`, overlay dev, postgres-secret,
  migration-job, network-policies, image-list в `orr-dev-app.yaml`).
- **Argo CD Image Updater** (в кластере) следит за `dev-latest`, резолвит в digest,
  пишет image-оверрайды, дальше Argo CD синкает `orr-services`.
  Ожидаемые Argo CD applications после бутстрапа: `orr-infra`, `orr-services`,
  `orr-argocd-image-updater` (манифесты — в `infra/argocd/`).
- **Нельзя** добавлять в GHA шаг, который коммитит теги образов в Kustomize-манифесты
  или дёргает Argo CD. Этим владеет Image Updater.
- Argo CD на dev с `selfHeal: true` → **`kubectl set env` / `kubectl edit` откатываются за ~1 мин**.
  Любая правка env — только через `infra/kustomize/overlays/dev/services/*-env-patch.yaml` + git.
- Health-чек ноды 9Router: в dev-оверлее обязателен `RouterHealthChecks__HealthPath=/api/health`.
  Базовый дефолт `/v1/models` отдаёт 401 от f9router, и нода никогда не станет Healthy.

### SSH-деплой на прод (89.191.225.228)

Прод-сервер: `89.191.225.228` (AdminVPS, Москва; 2 vCPU / 4 ГБ / 60 ГБ), пользователь `root`, репо в `/opt/orr`.
Переехал 2026-10-15 со старого `201.51.6.246`. Старый бокс до конца аренды только пробрасывает 80/443 на новый.

**SSH-ключ** (без пароля): `~/.ssh/id_ed25519_opencode` (ed25519, fingerprint `SHA256:amHOzogynksICpE1pFQfJeu5wsDAk70e4uz3V9ghcBw`).
Ключ уже в `~/.ssh/authorized_keys` на сервере. Host key сервера: `SHA256:1NEmEMTQxhvhWLkK5U/0xohOhFw0koJXoXxh7C+kc8I`.
При первом подключении сверь его и прими (`-o StrictHostKeyChecking=accept-new`). ssh.exe использует ключ через `-i`:

```powershell
ssh -i "$env:USERPROFILE\.ssh\id_ed25519_opencode" -o StrictHostKeyChecking=yes -o PasswordAuthentication=no root@89.191.225.228 "<команда>"
```

**Особенности бокса:**
- 4 ГБ RAM. Сервисы собираются по одному (`update-prod.sh`), параллельная сборка может упереться в OOM.
- `/etc/resolv.conf` зафиксирован (`chattr +i`) на Яндекс DNS. Дефолтный резолвер хостера 195.208.4.1
  отдавал устаревший NXDOMAIN и мусорные A-записи.
- Из РФ `api.telegram.org` режется по SNI. tg-бот ходит в Bot API (`https://api.telegram.org`) через внешний HTTP-прокси `149.18.109.55:64240`, заданный в `/opt/rawrter-tg-bot/.env` через встроенный механизм Node 24 (`NODE_USE_ENV_PROXY=1`, `HTTPS_PROXY`, `NO_PROXY=127.0.0.1,localhost,webapp`). Старый Caddy-прокси `https://tg.rawrter.com` на `2.26.108.249` (`deploy/tg-proxy/`) отключён с 2026-11-06.
- **Прокси — единственная точка отказа доставки, и её смерть не видна health-check'у.** 2026-12-08 утренний отчёт и 4 платёжных уведомления не дошли: прежний прокси `85.158.60.57:9355` отдавал `ECONNREFUSED` (с прода и с ноды), контейнер при этом `healthy`, WebApp `/internal/bot/daily-summary` отвечал 200. Диагностика: `docker logs rawrter-tg-bot | grep -E "telegram_send_connect|heartbeat_delivery_failed"` + `curl -x <proxy> https://api.telegram.org/` (валидный прокси → `401`). Успешная отправка ботом не логируется — смотреть надо именно на отсутствие ошибок. Замена прокси = правка `HTTPS_PROXY` в `.env` + `docker compose -p rawrter-tg-bot up -d --force-recreate`; рестарт в окне 07:00–24:00 UTC триггерит догоняющую отправку сводки через 5 с. 2026-12-20 прокси заменён на `149.18.109.55:64240` (с auth) тем же способом; прежний `79.172.218.2:2843` выведен.
- Прямой доступ к Telegram без прокси на этом хосте нестабилен: DNS отдаёт `149.154.166.110` (таймаут), а запиненный в compose `extra_hosts` `149.154.167.220` работает — поэтому `TELEGRAM_API_IP` не трогать.

**Деплой всех сервисов** — `update-prod.sh` (git pull → sync compose → build → restart → health-gate → rollback при ошибке):

```powershell
ssh -i "$env:USERPROFILE\.ssh\id_ed25519_opencode" -o StrictHostKeyChecking=yes -o PasswordAuthentication=no root@89.191.225.228 "cd /opt/orr && bash update-prod.sh"
```

**Выката одного сервиса нет:** `update-prod.sh` игнорирует аргументы. Он всегда пересобирает все
.NET-сервисы, перезаливает `compose.yml`/`Caddyfile`/`prometheus.yml`/`grafana/` из
`app/deploy/compose`, рестартит caddy/prometheus/grafana и обновляет tg-бота.

**Перед выкатом** проверь, что клон `/opt/orr/app` чистый (`git -C /opt/orr/app status --short`).
Любая правка, сделанная прямо на сервере, роняет `git pull --ff-only`. Такие правки переносим в git,
вслепую не сносим (2026-09-29 так нашлись хотфикс gateway и миграция 032, жившие только на проде).

**Workflow `deploy-prod.yml` живой прод не обновляет:** секрет `PROD_SSH_HOST` указывает на другой
хост, который с 2026-08-05 стоит на `1f8a35a6` с локальными правками `compose.yml`, и каждый
запуск падает на `git pull`.

**Для подключения через plink** (PuTTY):

```powershell
& "C:\Program Files\PuTTY\plink.exe" -hostkey "ssh-ed25519 255 SHA256:1NEmEMTQxhvhWLkK5U/0xohOhFw0koJXoXxh7C+kc8I" -i "$env:USERPROFILE\.ssh\id_ed25519_opencode" root@89.191.225.228 "<команда>"
```

Полная пошаговая регистрация ноды 9Router в kind-кластере (секреты, endpoint URL,
маппинг `RouterNodeTokens`, ручной пуш ключа) — в [README.md](README.md), раздел
«9Router node setup in Kubernetes». Локальный k8s-runbook — `docs/argo-k8s-dev-runbook.md`,
прочее — в `docs/`.

## Учёт расхода подписок (SUB-002)

Второй денежный контур, **не связанный с леджером**. `billing.subscription_usage` наблюдает, сколько
токенов съедено из подписки, которую мы сами купили у провайдера (MiniMax Coding Plan и т.п.);
в леджер клиентов эти таблицы не пишут. Смысл — видеть реальный расход против уплаченной цены.

- **Источник правды — нода, а не наш gateway.** CollectorService опрашивает
  `GET /api/integrations/usage` (форк OmniRoute, читает `usage_history`) и шлёт в Billing
  `IngestSubscriptionUsage`. `billing.usage_records` тут не участвует: он про клиентов.
- **Только ключи `api_keys.machine_id='orr-node'`.** Подписка делит ноду с чужим трафиком, и без
  фильтра расход завышается на порядки (на одном Antigravity чужой `opencode`-ключ дал 3.31B
  токенов против 73.6M наших).
- **Watermark никогда не «сейчас»**: двигается на `max(timestamp) − 2 мин` (запись usage на ноде
  отложена до ~31 с), `until = now − 1 мин`. Живёт в `billing.usage_collection_cursor`, поэтому
  рестарт коллектора не сбрасывает сбор. Двигается и при полной странице — иначе `ORDER BY
  timestamp ASC` вечно отдавал бы первую страницу.
- **Стоимость считает отдельный `SubscriptionCostCalculator`, не `UsageCostCalculator`.** У
  последнего инвариант «input включает cache»; у OmniRoute кэш приходит отдельно и бывает больше
  input (86.1M против 4.2M), поэтому тот калькулятор дал бы `max(0, Input − Cache) = 0`.
- **Прогноз окупаемости считается на ОПЛАЧЕННЫЙ ПЕРИОД, а не на окно квоты.** Подписка месячная
  (`monthly_price_usd` — за месяц), а окно у MiniMax недельное: ёмкость окна умножается на число
  окон в месяце (365.25/12 сут ÷ 7 ≈ 4.348). Сравнивать недельную ёмкость с месячной ценой нельзя —
  это занижает результат в 4.348 раза и переворачивает вердикт (на живых данных так выходило
  «$5.83 против $22, не окупается» вместо реальных $25.35 за месяц).
- `.proto` аддитивно расширен (разбивка по моделям, две системы цен, прогноз на период),
  `ListSubscriptions` — читающий RPC без s2s; мутирующие `IngestSubscriptionUsage`/
  `RecordQuotaSnapshots`/`SaveUsageWatermark` закрыты политикой `collector`, `UpsertSubscription` —
  `webappadmin`.

Страница — `/admin/subscriptions`. Детали и ловушки — в
[BillingService/CLAUDE.md](src/OpenRussiaRouter.BillingService/CLAUDE.md) и
[CollectorService/CLAUDE.md](src/OpenRussiaRouter.CollectorService/CLAUDE.md).

## Известные пробелы

Актуальный список задач — в `TODO.md` и `docs/todo.md` (этот раздел устаревает быстрее всего;
перед тем как на него опереться — проверь по коду).

| Область | Пробел |
|---|---|
| gRPC | Нет structured error details (PLATFORM-002) |
| Логи | Нет хелпера для redact чувствительных полей |
| Billing | `billing.model_prices` — одна активная строка на модель, без versioned history (BILLING-003) |
| ControlPlane | Нет cooldown/anti-flapping в `RouterHealthCheckWorker` (CONTROL-002) |
| ControlPlane | `in_flight_requests` персистится и реплеится при загрузке ноды, но сверки с реальными лизами нет: счётчик дрейфует вверх и рестартом не лечится (CONTROL-004) |
| ApiGateway | `/v1/images/generations` проксируется, но usage не пишет — картинки не биллятся |
| ApiGateway | Констрейнт `ck_usage_outbox_status` не знает статус `usage_missing` — запросы с нулевым usage не доезжают до биллинга, ошибка глушится `try/catch` (GATEWAY-001) |
| Подписки | `billing.subscription_quota_snapshots` пишется по всем подключениям ноды, а читается только по `connection_id` подписок — таблица растёт на весь парк |
| Подписки | Адаптер квоты реализован только для MiniMax; Antigravity/Claude Code отдают «квоты нет». Плюс `consumed` считается по ВСЕМУ подключению, а на Antigravity оно делится с чужим трафиком |


## OmniRoute (AI-гейтвей) — развёрнут на ноде `31.76.49.2`

**Топология (решение владельца, 2026-11-18):** `31.76.49.2` — сервер ноды (xorek.cloud, 4 vCPU / 8 ГБ): f9router (`20128`), **OmniRoute (`20131`/`20132`/`20133`)** + dev-стенд orr (webapp `3000`, api-gateway `8080`, gRPC `5001`–`5007`, seq `5341`). krouter снесён полностью 2026-11-19 (контейнер, образ, volume, `/opt/orr/krouter`, сервис из `compose.yml`, ufw-правило `20129`). `89.191.225.228` — **только прод сайта OpenRussiaRouter**; OmniRoute туда **не ставить** — деплой туда 2026-11-18 был ошибкой, артефакты удалены в тот же день (контейнеры, образ, `/opt/omniroute`, `/opt/pw-mirror`; порты 20128/20129/20132 свободны).

- **Форк:** https://github.com/DENDUKA/OmniRoute (настоящий GitHub-fork `cheaper-inference/OmniRoute`). Активная ветка — `release/vX.Y.Z`, разворачиваем именно её.
- **Код на ноде:** `/opt/omniroute/repo` (ветка `release/v3.8.56` с 2026-12-06), `.env` с секретами рядом, данные в `./data` (chown `1000:1000`). Обновление — из форка, **не** апстримным образом: локальная сборка + `docker load` (см. правило сборки ниже). Публичный образ с Docker Hub **не подходит** — `/api/integrations/*` компилируется в standalone-сборку из наших файлов.
- **Имя образа в compose меняется от версии к версии.** В 3.8.56 `docker-compose.selfhost.yml` переключён с `diegosouzapw/omniroute:latest` на `cheaperinference/omniroute:latest`; апстрим поднял этот тег на Docker Hub к 3.8.56, но там **нет** наших маршрутов интеграции. Поэтому собранный образ дополнительно тегируется этим именем — compose-файл остаётся без локальных правок (иначе `git pull` на ноде падает). Тег откката на ноде — `omniroute:rollback-3.8.55`.
- **Порты наружу (`APP_BIND_HOST=0.0.0.0`):** дашборд `20131`, API `20132`, Live WS `20133`. Порты `20128`/`20129` заняты f9router/krouter — не трогать.
- **Auth:** `REQUIRE_API_KEY=true` (API без ключа — 401); пароль дашборда — `INITIAL_PASSWORD` в `.env`, копия в `/opt/omniroute/.credentials`.
- **В `.env` обязательно `API_HOST=0.0.0.0` и `LIVE_WS_HOST=0.0.0.0`** — без них API и Live WS внутри контейнера слушают только loopback: снаружи порты коннектятся, но отдают empty reply (дашборд при этом жив). Порты в ufw открывать отдельно (`ufw allow 20131,20132,20133/tcp`).
- **SSH на ноду:** `root@31.76.49.2` (пароль из таблицы доступов), host key ed25519 `SHA256:lIMFIfA+GVmPnzWaijK4uW2x12RduJPn656HFwI9YLA`.
- **Управляющее API — только дашборд-порт `20131`** (порт `20132` отдаёт лишь OpenAI-маршруты). Схема: `POST /api/auth/login` `{"password": …}` → куки → дальше `GET/POST/PUT`. Прокси: `GET/POST /api/v1/management/proxies`. Аккаунт OAuth по refresh-токену (без браузера): `POST /api/oauth/<provider>/import-token` `{"token": "<refresh token>"}` (работает для `antigravity`, `agy`, `claude` и др.; сам валидирует токен у провайдера и поднимает connection, `testStatus: active`). Привязка прокси к аккаунту: `PUT /api/settings/proxies/assignments` `{"scope": "account", "scopeId": "<connectionId>", "proxyId": "<id прокси из registry>"}`; проверка: `GET /api/settings/proxies/assignments?resolveConnectionId=<id>`.
- **Подключённые аккаунты:** Antigravity Pro — `ramovufexe039@gmail.com` (connection `0c6683cf-…`), привязан к `pxs0000243` `149.18.109.55:64240` (scope=account и provider, с 2026-12-20). Прокси в registry: PL-HTTP `09d6f342-…`/PL-SOCKS5 `a669b0fb-…` (`85.158.60.57`), HK-HTTP `76f49cfb-…`/HK-SOCKS5 `44babdbf-…` (`79.172.218.2`), NL-HTTP `6a27a8e5-…`/NL-SOCKS5 `55962607-…` (`163.5.189.38`), ID-HTTP `25155021-…`/ID-SOCKS5 `fd3248c5-…` (`74.0.19.9`), `pxs0000243` (HTTP `149.18.109.55:64240`, `1c446c82-…`; привязан к Antigravity с 2026-12-20; доходит до Gemini/OpenRouter, OpenAI/Anthropic режутся). Через аккаунты **ничего не отправлять** без явной просьбы владельца.

### Интеграция с ORR — `/api/integrations/*` (2026-11-19)

**Маршрутизация DeepSeek с изображениями (2026-12-20).** На ноде `31.76.49.2`
выключены Vision, Audio и Video Bridge, перенаправление vision для текстовых моделей,
аварийный fallback, универсальный context handoff и CLIProxyAPI fallback.
Task Routing выключен, `webSearchRouteModel` и `handoffModel` пустые,
кастомных алиасов и model-to-combo mappings нет. Правила `helium-high` и
`helium-low` отключены.

- У каждого комбо DeepSeek обе ступени запрашивают один и тот же ID модели в
  OpenCode Go и Command Code. У Command Code подтверждён разбор PNG на
  `deepseek-v4.1-flash` и `deepseek-v4-flash`, для обоих маршрутов задано
  `vision: true`. OpenCode Go во время проверки возвращал `429` по квоте.
- Для `deepseek-v4-pro` у обеих ступеней задано `vision: false`. Комбо возвращает
  `400 capability_mismatch` на изображение и `200` на текст. Запрос напрямую
  к `command-code/deepseek/deepseek-v4-pro` обходит фильтр комбо и может вернуть
  `200` без анализа картинки. В профилях DSH модель объявлена текстовой.
- Через `https://api.rawrter.com/v1` с ключом из профиля DSH проверены
  `400 capability_mismatch` для Pro с картинкой и `200` с ответом выбранной
  модели для Pro с текстом и для обеих Flash с картинкой.

OmniRoute на ноде — **замена ноды 9Router**, а не отдельная сущность. Контракт 9Router
(`/api/integrations/*`) реализован **на стороне ноды** (форк `DENDUKA/OmniRoute`, ветка
`release/v3.8.55`), поэтому ORR не меняется вообще: ControlPlane, CollectorService и WebApp
видят обычную ноду в `control.router_nodes`, а переключение трафика — это `capacity_weight`/
`enabled` в `/admin/nodes`, откат — вернуть вес ноде 9Router.

- **Порт — `20131` (dashboard), не `20132`.** API-bridge на `20132` пропускает только
  OpenAI-совместимые пути и на `/api/integrations/*` отдаёт 404; dashboard-порт обслуживает и
  `/v1/*`, поэтому один `EndpointUrl=http://<node>:20131/` закрывает и admin API, и трафик.
- **Auth — свой node-токен, как в 9Router.** ORR шлёт `Authorization: Bearer <control_token>` и
  дубль в `X-ORR-Node-Token` (health — только заголовок). Токен живёт в `ORR_NODE_TOKEN`;
  пути `/api/integrations/` вписаны в `PUBLIC_API_ROUTE_PREFIXES`, иначе центральный
  `managementPolicy` отдаст 401 раньше хендлера, а сам гейт делает `requireOrrNodeToken`
  (constant-time; без токена — 503). Manage-scope API-ключ и дашборд-сессия не нужны.
- **`id` ключа в контракте — сырой `sk-or-*`, не uuid.** `CheckNodeIntegrationKeysSync`
  сопоставляет `dbKey.RawKey` с `nodeKey.Id`, поэтому только raw-key id даёт честный предпросмотр
  (у f9router там uuid и предпросмотр всегда показывает завышенное «к добавлению»).
- **Владение ключами — `api_keys.machine_id`.** Отдельной колонки `source`/`managed_by` нет;
  ключи, залитые ORR, помечаются `machine_id = 'orr-node'` и в контракте отдаются как
  `managedBy: "service"`. Bulk-sync удаляет **только** их; ключи, заведённые в дашборде,
  неприкосновенны. Одинаковый plaintext, уже лежащий «операторской» строкой, **усыновляется**
  (`machine_id` перезаписывается), а не роняет вставку — это ровно инцидент kRouter, где
  `UNIQUE`-конфликт откатывал весь sync и нода оставалась без ключей (401 на весь трафик).
- **Reasoning.** `caps.reasoningEfforts` = `supportedThinkingEfforts` (persisted override →
  registry → synced tiers). Для combo — **fail-closed пересечение** уровней fallback-моделей
  (списки не совпали → пусто) плюс `comboReasoningMembers`, потому что ORR берёт готовый список
  ноды и не пересчитывает его. Пустой список — законный ответ «публичных уровней нет»
  (например antigravity кодирует tier в самом id модели: `claude-sonnet-5-5-high`).
- **Health.** `GET /api/health` публичный и отдаёт `{status:"ok"}`; ORR не знает значения `ok`
  и падает в фолбэк `Healthy`, поэтому достаточно `RouterHealthChecks:HealthPath=/api/health`.
- **Изоляция сетей.** В dev-стенде `omniroute` и `orr-*` живут в разных compose-сетях:
  перед регистрацией ноды нужен `docker network connect orr_default omniroute`, иначе
  ControlPlane ходит по имени и получает таймаут.
- **Обновление образа — по правилу сборки ниже** (локально, `--target runner-web`,
  `OMNIROUTE_BUILD_WORKERS=1`, `OMNIROUTE_BUILD_MEMORY_MB=4096`; меньше 4096 → `FATAL ERROR:
  JavaScript heap out of memory`), затем `docker save | gzip -1 | pscp | gunzip -c | docker load`
  на ноду и `docker tag omniroute:<tag> <image-из-compose>` + `compose up -d`. Тег из compose
  берётся из самого `docker-compose.selfhost.yml`, а не из памяти: 3.8.56 требует
  `cheaperinference/omniroute:latest`. Порядок безопасного свопа: сначала
  `docker tag <работающий-образ> omniroute:rollback-<версия>`, потом load новой и `up -d`.
- **Пока нода не выведена в прод** её модели не матчатся с `billing.model_prices.router_model_id`,
  поэтому capability-фильтр не отдаёт ей трафик — она безопасно висит `enabled=true`.
  Учти: `IntegrationKeySyncWorker` при этом **уже** заливает на неё все пользовательские
  ключи из AuthService (это by design, без ключей нода ответила бы 401 на весь трафик).
- **Модель, которой нет в статическом каталоге ноды, получает 128 000 токенов контекста.**
  Гейт `finalOutputBudget` (`open-sse/handlers/chatCore/`) режет запрос раньше провайдера:
  OpenAI-ветка → `Input exceeds context window for minimax/MiniMax-M4: … limit 128000`,
  Anthropic-ветка (`/v1/messages`) → `prompt is too long: N tokens > 128000 maximum`.
  Так было с `MiniMax-M4` (вышел 2026-12-03, в реестре 3.8.56 его нет) — писали в DSH «1M»,
  получали 400 на 130–200K. Приоритет источников лимита: `CONTEXT_LENGTH_<PROVIDER>` /
  `CONTEXT_LENGTH_DEFAULT` → `model_context_overrides` (`source=manual`) → models.dev →
  `defaultContextLength` реестра → generic 128000. Лечится точечно, без пересборки образа —
  per-model override в SQLite ноды через дашборд (провайдер → модель → 🪟 Context Window
  Override) или API `PUT /api/provider-models` с cookie сессии:
  `{"provider":"minimax","modelId":"MiniMax-M4","contextWindowOverride":1000000}`.
  После правки `/v1/models` ноды сразу отдаёт новое значение, 150K-запросы проходят.
  **Не путать с вендорским лимитом:** проверяй именно так (запросом), а не по каталогу.

### ⛔ Правило сборки образа (важно)

**Образ новой версии OmniRoute собираем ЛОКАЛЬНО (Docker Desktop на рабочей машине), на сервер заливаем готовый (`docker save | ssh docker load`) — НЕ собираем на сервере.**

Почему: prod VPS — 2 vCPU / 3.8 ГБ RAM. `next build` этого монорепо требует ~9 ГБ (1 воркер = 2 процесса по ~4.5 ГБ RSS, см. комментарии в Dockerfile); на сервере сборка ловила OOM и ползла часами (2026-11-18). Сборка локально — ~15–20 минут.

При ручной сборке обязательно:
- `--target runner-web` (серверный образ; дефолтная стадия — CLI);
- `--build-arg OMNIROUTE_BUILD_WORKERS=1` — иначе OOM даже на машине с 16 ГБ;
- `--build-arg OMNIROUTE_BUILD_MEMORY_MB=4096`.

Playwright-браузеры в образе качаются с `cdn.playwright.dev`, который из РФ отдаёт по нулям/обрывается. Решение без своего зеркала: при сборке указать `PLAYWRIGHT_DOWNLOAD_HOST=https://registry.npmmirror.com/-/binary/playwright` (зеркало доступно с ноды напрямую). Раньше раздавали своё зеркало с `89.191.225.228:8123` (`/opt/pw-mirror`) — удалено вместе с ошибочным деплоем.

Ловушки локальной сборки (проверено 2026-12-06 на 3.8.56):

- **WSL2 должен быть ограничен.** По умолчанию WSL забирает все потоки и память хоста, Windows голодает, healthcheck демона Docker Desktop таймаутит и движок перезапускается. Симптом — обрыв сборки с `failed to receive status: rpc error: code = Unavailable desc = error reading from server: EOF`, иногда **уже после** экспорта слоёв. Лечится `%USERPROFILE%\.wslconfig`: `processors=6`, `memory=20GB`, `swap=8GB`, `memoryReclaim=disabled` + `wsl --shutdown`.
- **`exit=1` в конце лога не значит «образа нет».** При обрыве RPC на самом финише образ уже создан — проверять `docker images omniroute:<tag>`, а не код возврата. Перед отправкой на ноду обязательно прогнать образ локально: `docker run -d -e PORT=20128 -e DASHBOARD_PORT=20128 -e REQUIRE_API_KEY=true …` и проверить `/api/health` = `{"status":"ok"}` и `/api/integrations/providers` = `503` (гейт токена, а не 404). `404` = интеграция не скомпилировалась в standalone.
- **Маршруты в образе лежат в `/app/.build/next/server/app/api/...`, а не в `/app/.next/...`** — это нормально, структура та же, что у рабочего контейнера.
- **Клон на ноде shallow.** `git fetch origin release/vX.Y.Z` тянет гигабайты и забивает диск (уже случалось: 98%); нужен `git fetch --depth=1 origin release/vX.Y.Z`. Место на ноде чинится `docker builder prune -af`.

### Инфраструктурные изменения на сервере (2026-11-18)

- Добавлен swap-файл `/swapfile-omni` (10 ГБ, в fstab) — оставлен, пригодится и рантайму.
- SSH по паролю на 89.191.225.228 работает; на `201.51.6.246` sshd принимает только ключи (пароль из таблицы доступов там не действует).
- **Ложная тревога 2026-11-18 (важно, не повторять ошибку):** прод «не отвечал» ~22:24–23:55 не из-за падения сервера, а из-за **TUN-VPN-клиента на рабочей машине** (интерфейс `Meta`, fake-ip `198.18.0.0/16`, sing-box/clash-стиль): его таблица маршрутов перехватывает весь публичный трафик, цепочка к этому IP умерла — TCP handshake проходил, данные нет. Сам сервер всё это время был жив (uptime 28 дней, load 0.2–0.4, сайт отдавал 308). Диагностика: проверять сервер **с другой машины** (нода `31.76.49.2`) до выводов о «зависании». Обход без отключения VPN: `route add 89.191.225.228 mask 255.255.255.255 <LAN-шлюз> metric 1` (/32 специфичнее TUN-/5-маршрутов); для доступа по имени — запись в hosts (`rawrter.com → 89.191.225.228`), т.к. VPN-клиент отдаёт fake-ip `198.18.0.x` на DNS-запросы. Радикально — починить/перезапустить сам VPN-клиент.
