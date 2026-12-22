# Rawrter · Telegram Bot

Актуальный код бота перенесён из `/opt/rawrter-tg-bot` в `OpenRussiaRouter/tg_bot` по разрешению владельца. Исходный отдельный локальный репозиторий не изменён. Бот остаётся отдельным TypeScript/Node.js 24/Fastify контейнером, вне .NET solution.

## Возможности

- `POST /v1/events/support`: `support_ticket`, payload `{email, subject, message}`.
- `POST /v1/events/registration`: `user_registered`, payload `{email}`.
- `POST /v1/events/topup`: `topup_completed`, payload `{email, amountRub, creditedUsd, provider}`.
- `POST /v1/events/first-api-request`: `first_api_request`, payload `{email, model}`.
- `POST /v1/events/payment-created`: `payment_created`, payload `{email, amountRub, creditedUsd, provider}`.
- `POST /v1/events/marketing-report`: `marketing_report`, payload `{reportType, period, summary, severity}`. `reportType` — `health | daily_summary | spend_check | weekly_review | monthly_economics | alert`; `period` — строго `YYYY-MM-DD` или `YYYY-MM` с проверкой реальной календарной даты/месяца; `severity` — `info | warning | critical`; `summary` — непустой агрегат до 800 символов (trim), без email-адресов, длинных токеноподобных последовательностей (≥32 символов из `[A-Za-z0-9_-]`) и управляющих символов кроме `\n`. Неизвестные поля `payload` отклоняются (`400 invalid_event`). Получатель — только `TELEGRAM_CHAT_ID` из конфигурации; chat id в событии не принимается.
- Все события: `{id, type, occurredAt, payload}`, `Authorization: Bearer <INBOUND_AUTH_TOKEN>`. Ответы: 202 принято в память, 200 дубль, 400 невалидный вход, 401 отказ доступа, 413 большой запрос, 503 выключено/конфигурация/переполнение. Получатель фиксирован конфигурацией.
- `POST /v1/telegram/channel-member`: сервисная проверка членства пользователя в Telegram-канале (`{chatId, userId}`). Требует `Authorization: Bearer <INBOUND_AUTH_TOKEN>` (та же constant-time проверка; неверный/отсутствующий → `401 {"error":"unauthorized"}`). Строгий JSON: ровно два строковых поля `chatId` (`@username` 5..32 или числовой chat id, включая `-100…`) и `userId` (положительный числовой Telegram id); лишние поля/неверные типы/битый JSON → `400 {"error":"invalid_request"}`. Без `TELEGRAM_CHANNEL_BOT_TOKEN` или транспорта — `503 {"error":"channel_bot_not_configured"}`. Успех — `200 {isMember, status}`; `creator|administrator|member` → `isMember=true`, `restricted` → `is_member===true`, `left|kicked` → `false`; неизвестный статус, `ok!==true`, не-2xx, битый JSON, сеть/таймаут → `502 {"error":"telegram_unavailable"}`. Запрос `getChatMember` идёт к Telegram одним POST с таймаутом `TELEGRAM_REQUEST_TIMEOUT_MS`, без повторов; тело ответа Telegram и токен не возвращаются и не логируются (только `reason`/`status`, ошибки — через `sanitizeError` с токеном канала). Очередь событий, long polling, меню и `/healthz` этот маршрут не затрагивает.
- `GET /healthz`: безопасная локальная диагностика. HTTP 200 может содержать `status: degraded`; Compose проверяет именно `status: ok`.
- В 10:00 UTC+3 (07:00 UTC) бот читает `GET <WEBAPP_BASE_URL>/internal/bot/daily-summary` с Bearer-аутентификацией, таймаут 10 с. Успех → бизнес-сводка за последние 24 часа, недоступность → технический «Бот жив». После рестарта в интервале 07:00–24:00 UTC — догоняющая отправка через 5 с.
- **Меню Telegram:** единственная команда `quotas` с описанием «Получить квоты провайдеров подключенных к нодам». Бот регистрирует меню через `setMyCommands` при каждом старте и принимает входящие updates long polling'ом `getUpdates` (`offset`, `allowed_updates: ["message","callback_query"]`, backoff при ошибках). Обрабатываются только сообщения и callback-кнопки из чата `TELEGRAM_CHAT_ID`; updates из других чатов молча игнорируются.
- `/quotas` запрашивает `GET /internal/bot/nodes` и присылает список нод inline-кнопками с `callback_data` `node:<nodeId>`. Нажатие кнопки подтверждается `answerCallbackQuery`, затем бот запрашивает `GET /internal/bot/nodes/{nodeId}/provider-quotas` и отправляет сводку остатков квот провайдеров: проценты или `∞`, время сброса, ошибки подключения/API ноды, «квоты не поддерживаются», компактную запись длинных списков и сокращение до лимита Telegram 4096 символов. Для провайдера `antigravity` показываются только summary-квоты `gemini_weekly` и `gemini_session` в этом порядке (остальные модельные квоты — дубли и не выводятся); если ни одной из этих summary-квот в данных нет, выводятся все квоты как раньше. Остальные провайдеры показывают все свои квоты.
- **Деградация:** ошибки WebApp (`401`, `404`, `502`, `503`, сеть, некорректный JSON) превращаются в понятное сообщение, сбои polling логируются без токенов и текстов и повторяются с backoff; ошибка обработки update или отправки не роняет процесс.
- Прямого подключения к БД, Transactional Outbox, топиков, API Директа/Метрики и ответов клиентам нет. HTTP-эндпоинты `/v1/events/*` — не команды Telegram; единственная команда меню — `quotas`.
- Маркетинговый маршрут принимает только агрегированные отчёты локальной маркетинговой автоматизации: строки исходных таблиц, email-адреса и секреты в `summary` запрещены валидацией. Отдельной БД и истории маркетинговых отчётов нет — событие проходит через ту же in-memory очередь и форматируется без `parse_mode` с ограничением Telegram 4096 символов.

## Проверки

```bash
cd tg_bot
npm ci --ignore-scripts
npm run typecheck
npm test
npm run build
bash test-deploy.sh
```

204 теста Vitest в 15 файлах: серверные сценарии, старые проверки Support, общая матрица маршрутов, сводка и fallback, long polling и меню `quotas`, выбор ноды и форматирование сводки квот (включая фильтр antigravity), разбор и форматирование маркетингового отчёта, защита от email/токенов и фиксированный получатель, проверка членства канала и `getChatMember` (`channel-member.test.ts`, 51 тест). 4 изолированных shell-сценария обновления: успех, отказ сборки, нездоровый контейнер, отказ запуска; ошибки запуска/health проверяют откат образа. Внешние сервисы подменены.

При переносе также прошли .NET solution build (0 предупреждений), 41 релевантный тест WebApp, Docker build и запуск образа с `--network none`/синтетическими настройками и проверкой `/healthz`. `npm audit --omit=dev`: 0; полный audit: 2 moderate в Vitest/его mocker, исправление требует отдельного обновления major (не выполнено при переносе).

## Конфигурация и ограничения

Обязательные секреты/настройки: `TELEGRAM_BOT_TOKEN`, `TELEGRAM_CHAT_ID`, `INBOUND_AUTH_TOKEN`. Дополнительные: `TELEGRAM_CHANNEL_BOT_TOKEN` (необязательный токен отдельного бота-проверяющего для `POST /v1/telegram/channel-member`; пусто/пробелы → проверка выключена, маршрут отдаёт 503 `channel_bot_not_configured`, в `configErrors` не попадает и бот стартует; основной `TELEGRAM_BOT_TOKEN` для `getChatMember` не используется), `WEBAPP_BASE_URL` (по умолчанию `http://webapp:8080`), `TELEGRAM_API_BASE_URL` (по умолчанию `https://api.telegram.org`; на проде из РФ `api.telegram.org` режется по SNI, поэтому в `/opt/rawrter-tg-bot/.env` включён исходящий HTTP-прокси Node 24 через `NODE_USE_ENV_PROXY=1`, `HTTPS_PROXY` и `NO_PROXY=127.0.0.1,localhost,webapp`), `TELEGRAM_POLLING_ENABLED` (по умолчанию `true`; `false`/`0`/`no`/`off` отключает long polling), `TELEGRAM_POLL_TIMEOUT_SECONDS` (по умолчанию 25, допустимо 0–50; некорректное значение → 25), `TELEGRAM_REQUEST_TIMEOUT_MS` (1000–120000, по умолчанию 30000), `PORT` (8080), `SUPPORT_NOTIFY_ENABLED`, `MARKETING_NOTIFY_ENABLED` (оба true; независимы друг от друга), `HEARTBEAT_ENABLED` (true), `QUEUE_MAX_ITEMS` (100), `DEDUP_MEMORY` (1000).

- Отдельную БД для бота не создаём. Будущий доступ к существующей `openrussiarouter` — только чтение по отдельной задаче; сейчас данные поступают через HTTP WebApp.
- Очередь, дедупликация и флаг утреннего отчёта — в памяти. Рестарт теряет незавершённые задания и может повторить отчёт. Чтение бизнес-данных из БД НЕ восстанавливает историю доставки и НЕ заменяет outbox.
- `unknown` после сетевого таймаута не повторяется: доставка могла состояться. Нельзя объявлять это доказанным недоставленным сообщением.
- Сохранённая особенность серверной версии: `supportSentToday`/`lastSupportSentAt` учитывают ВСЕ четыре типа событий, хотя технический отчёт подписывает их как обращения. Счётчики обнуляются в 00:00 UTC и при рестарте; время последнего уведомления сохраняется между сутками, но не рестартами. Нужна отдельная корректировка семантики.
- Успешный health не доказывает доступность WebApp/Telegram. Сводка `daily-summary` доверяет JSON WebApp без runtime-валидации (известный пробел), а ответы `/internal/bot/nodes*` бот валидирует защитно. При `TELEGRAM_POLL_TIMEOUT_SECONDS=0` polling после пустых ответов опрашивает Telegram без паузы; штатно используется 25 с.
- BOT-002/BOT-003 не закрыты этим переносом: устойчивость финансовых уведомлений не реализована.
- Бонус за Telegram-канал: канал и отдельный бот-проверяющий ещё не созданы; маршрут `POST /v1/telegram/channel-member` выключен без `TELEGRAM_CHANNEL_BOT_TOKEN`, бонус в WebApp по умолчанию выключен (`promotions.telegram_channel.enabled=false`). `@rawrtersupbot` (основной `TELEGRAM_BOT_TOKEN`) для проверки членства не используется — нужен отдельный бот-администратор канала. Полные шаги владельца — в корневом `CLAUDE.md` и `docs/DOCUMENTATION.md`.
- `MARKETING_NOTIFY_ENABLED=false`/`0`/`no`/`off` отключает только `POST /v1/events/marketing-report` (503 `notifications_disabled`); `/healthz` из-за этого не переходит в `degraded`, а `SUPPORT_NOTIFY_ENABLED` на маркетинговый маршрут не влияет. Маркетинговый отчёт — сервисное событие, Telegram-команды для него нет.

## GitHub и обновление production

`.github/workflows/tg-bot.yml` запускает проверки и сборку Docker на PR, а на push в main/ручном запуске после проверок публикует `ghcr.io/denduka/rawrter-tg-bot:{sha-<commit>,dev-latest}`. Сам push НЕ выполняет production deploy.

Существующий `update-prod.sh` собирает основной сервис из Git **на сервере**, не скачивает GHCR. Этот подход сохранён. После успешного health-gate основного приложения он вызывает `app/deploy/compose/update-tg-bot.sh`: сборка из `app/tg_bot`, обновление отдельного Compose-проекта `rawrter-tg-bot`, ожидание health до 90 с, откат на предыдущий image ID при ошибке. При ошибке бота основной сервис остаётся на обновлённой версии, команда завершается ошибкой. Начальный deploy при отсутствии существующего контейнера запрещён этим скриптом.

Имена проекта/контейнера, сети default + `orr_default`, лимиты и серверный `extra_hosts` для Telegram сохранены. IP override — существующий workaround, не гарантия надёжности. `TELEGRAM_API_IP` позволяет изменить его отдельно. Production secrets читаются из существующего `/opt/rawrter-tg-bot/.env` (переопределение `TG_BOT_ENV_FILE`). Старую папку с секретами не удалять; она больше не источник сборки.

### Одноразовое подключение — только после разрешённого push и разрешения владельца на изменения сервера

На сервере `/opt/orr/update-prod.sh` — самостоятельная старая копия: Git pull внутри неё НЕ обновляет сам скрипт. Поэтому первый раз нужны:

```bash
cd /opt/orr
git -C app pull --ff-only
cp -p update-prod.sh update-prod.sh.before-tg-bot
install -m 755 app/deploy/compose/update-prod.sh update-prod.sh
```

После этого для последующих обновлений основного приложения и бота достаточно:

```bash
cd /opt/orr
bash update-prod.sh
```

Не запускать параллельно несколько обновлений. Legacy workflow `deploy-prod.yml` использует другой скрипт `update-orr.sh` и в этот путь не переведён: для совместного обновления использовать именно `update-prod.sh`.

Эти серверные действия, GitHub run/publish и внешняя доставка после миграции ещё НЕ выполнялись. Статус: **implementation complete / external verification pending**.
