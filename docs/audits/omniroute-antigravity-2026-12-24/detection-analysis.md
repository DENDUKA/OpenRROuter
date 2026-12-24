# Как Google мог отличить OAuth-трафик OmniRoute от официального Antigravity

**Тип документа:** диагностический post-mortem (только чтение, конфигурация/БД/контейнер не менялись).
**Срез:** 2026-12-24 10:11–10:15 UTC. **Узел:** `31.76.49.2` / `1798389.xorek.cloud`.
**Форк:** `/opt/omniroute/repo`, commit `a593d7c0c6891a16b96d620907cdca8c2a698bd6` (ветка `release/v3.8.56`).
**Границы:** это разбор сигналов идентификации, а не руководство по маскировке. Секреты (OAuth access/refresh/id-токены, client_secret, API-ключи, пароли прокси) в отчёт не вынесены; `client_id` — публичный идентификатор, приведён.

---

## Кратко

1. OmniRoute говорит с Google **тем же публичным OAuth-клиентом Antigravity** (`client_id 1071006060591-tmhssin2h21lcre235vtolojh4g403ep.apps.googleusercontent.com`) и тем же хостом `daily-cloudcode-pa.googleapis.com`. По «паспорту» (client_id, endpoint, часть заголовков) запрос неотличим от клиента Antigravity.
2. Отличия — в **поведенческом и полевом контуре**: самопальный харнесс, синтетические идентификаторы, инъекция служебных полей/промптов, отсутствие сопутствующего трафика официального IDE, нехарактерная частота сервисных вызовов (connection-test/model-sync/quota), единый egress-IP датацентра на два аккаунта, экстремальный профиль использования и мультиплексирование множества моделей и ключей на один OAuth-аккаунт.
3. **В самом 403 нет внутреннего маркера**: только HTTP 403, `providerStatus=PERMISSION_DENIED` и текст про ToS. Это подтверждает класс нарушения (сторонний OAuth-роутинг), но не раскрывает, какое именно поле сработало. Ниже сигналы ранжированы по силе.
4. Бан 23.12 18:29:51 UTC совпал по времени с завершением тяжёлого 129-секундного запроса, но это **корреляция**, а не доказанная причина. Наиболее достоверная причина — политика Google против использования OAuth-токенов Antigravity вне официального runtime (см. `report.md`, раздел 7).

---

## Фактический upstream-трафик OmniRoute

### Хосты, пути, методы

| Что | Значение | Источник |
|---|---|---|
| Генерация | `POST https://daily-cloudcode-pa.googleapis.com/v1internal:streamGenerateContent?alt=sse` | `open-sse/config/antigravityUpstream.ts`; app.log строка 211497; `tests/fixtures/antigravity/native-wire.json` |
| Runtime-fallback | `https://cloudcode-pa.googleapis.com` | там же |
| Discovery | `.../v1internal:models`, `.../v1internal:fetchAvailableModels` | `antigravityUpstream.ts` |
| Bootstrap | `.../v1internal:loadCodeAssist`, `.../v1internal:onboardUser` | `antigravityUpstream.ts`, `antigravityProjectBootstrap.ts` |
| Квоты | `.../v1internal:retrieveUserQuota` (тело `{"project": projectId}`) | `open-sse/services/usage/antigravity.ts:281` |
| OAuth refresh | `POST https://oauth2.googleapis.com/token`, `application/x-www-form-urlencoded` | `open-sse/config/constants.ts:148-150`, `open-sse/services/tokenRefresh/providers/google.ts` |
| OAuth authorize | `https://accounts.google.com/o/oauth2/v2/auth` (loopback-redirect) | `src/lib/oauth/constants/oauth.ts:298` |

Метод генерации — всегда streaming (`buildUrl` возвращает только `streamGenerateContent`); не-стриминг клиента конвертируется из SSE в chatCore.

### Заголовки, которые реально собирает исполнитель

`buildHeaders` (IDE-профиль) → `getAntigravityContentHeaders` → `scrubProxyAndFingerprintHeaders` → `applyFingerprint` → `applyAntigravityClientProfileHeaders`. Итоговый набор:

- `Content-Type: application/json`
- `Authorization: Bearer <access_token>` (ставится последним в порядке сериализации)
- `User-Agent: antigravity/<ideVersion> darwin/arm64`
- `Accept: text/event-stream` (только IDE-профиль; CLI его не шлёт)
- `Accept-Encoding: gzip, deflate, br` (жёстко перезаписывается скраббером)
- `x-goog-user-project: <projectId>` (только IDE-профиль, при непустом project; на 403 запрос повторяется **без** него)
- `Content-Length` (undici, т.к. тело — готовая строка)

`ABSENT_CONTENT_IDENTITY_HEADERS` (`antigravityClientProfile.ts`) — заголовки, которые OmniRoute **вычищает**: `x-client-name`, `x-client-version`, `x-machine-id`, `x-vscode-sessionid`, `X-Goog-Api-Client`, `Client-Metadata`.
`HEADERS_TO_REMOVE` (`antigravityHeaderScrub.ts`) — что удаляется как «выдающее прокси/не-нативный клиент»: `x-forwarded-for/-host/-proto/-port`, `x-real-ip`, `forwarded`, `via`, весь набор `x-stainless-*`, `x-title`, `referer`, `sec-ch-ua*`, `sec-fetch-*`, `priority`, входящий `accept-encoding`.

Сам код прямо описывает назначение скраббера: *«Sending any of these reveals the request came through a third-party proxy»* (`antigravityHeaderScrub.ts`).

### Поля тела (envelope)

`envelope = { project, requestId, request, model, userAgent, requestType, ...passthrough }`
(`open-sse/executors/antigravity.ts:1057-1068`), порядок полей приводится к `[project, requestId, request, model, userAgent, requestType, enabledCreditTypes]` (`cliFingerprints.ts`, `cliCompatProviders=["antigravity"]`).

- `project: "aicode-consumers"` (значение по умолчанию из `provider_specific_data`, `connections.json`).
- `userAgent: "antigravity"` (литерал, `getAntigravityEnvelopeUserAgent`).
- `requestType: "agent"` (или `"image_gen"`).
- `requestId: agent/<randomUUID>/<Date.now()>/<randomUUID>/2` — **step жёстко зашит как 2** (`antigravityIdentity.ts`).
- `request.sessionId` — стабильный **FNV-хэш ключа аккаунта** (email/connectionId), т.е. одинаковый для всех запросов одного аккаунта, если не задан conversation-key (`antigravityIdentity.ts`).
- `request.labels = { last_step_index: "1", trajectory_id: <randomUUID>, used_claude, used_claude_conservative }`; два последних вычищаются `stripAntigravityHarnessTelemetry`, `last_step_index` и `trajectory_id` остаются.
- `request.systemInstruction` **перезаписывается** на `ANTIGRAVITY_DEFAULT_SYSTEM` («You are Antigravity, a powerful agentic AI coding assistant designed by the Google Deepmind team…»), а клиентский системный промпт переносится в первое user-сообщение (`openai-to-gemini.ts:1043-1052`, `constants.ts:140-144`).

### OAuth

- `client_id`: `1071006060591-tmhssin2h21lcre235vtolojh4g403ep.apps.googleusercontent.com` (публичный, совпадает с официальным Antigravity; `publicCreds.ts` → `antigravity_id`).
- Refresh: `grant_type=refresh_token` + `client_id` + `client_secret`, endpoint `oauth2.googleapis.com/token`, `User-Agent` = `getAntigravityOAuthUserAgent` (IDE/CLI node-UA), `Accept: application/json` (`executors/antigravity.ts:1080-1096`).
- Scopes в конфиге (`oauth.ts:304-310`): `cloud-platform`, `userinfo.email`, `userinfo.profile`, `cclog`, `experimentsandconfigs` — без `openid`. При этом в БД у обоих соединений в `scope` **есть** `openid` (`connections.json`) — см. «недоказуемое».

### Формат стриминга

Ответ читается как SSE (`?alt=sse`), проходит через pass-through TransformStream с извлечением `remainingCredits`; первый SSE-эвент ожидается с таймаутом готовности (`streamingPassthrough.ts`, `executeAttempt.ts`).

---

## Сигналы, отличающие роутер от официального Antigravity

### S1. Синтетическая идентичность запроса (сильный)

- Каждый запрос получает **свежий `agent/<uuid>/<ts>/<uuid>/2`**: новый trajectory_id и agent_id на каждый вызов, `step` всегда `2`, `last_step_index` всегда `"1"` (`antigravityIdentity.ts:23-48`).
- Официальный IDE/CLI ведёт **монотонный шаг** внутри траектории сессии; здесь шаг никогда не растёт, а траектория каждый раз новая. Это структурная аномалия на уровне тела, видимая на стороне Google без разбора промпта.
- `sessionId` — не случайный per-session, а детерминированный хэш аккаунта: при рестарте клиента он не меняется, тогда как у настоящего клиента session-id меняется от сессии к сессии.

### S2. Самопальный харнесс в промпте/полях (сильный)

В сохранённых `call_logs`-артефактах (36 полных тел Antigravity за 23.12) клиентский системный промпт содержит прямые идентификаторы стороннего харнесса:

- `You are an AI agent powered by DeepSeek Harness.`
- `AgentTeams (Agent Teams) provides multi-agent team collaboration…`
- инструменты `agent_teams_*`, `ask_user_question`, `create_goal`, `mcp__browsermcp__browser`, `mcp__orr-marketing__*`
- поля `dsh_session_log`, `dsh_plugin_packages`, `_omniroute`

Этот текст **не удаляется**: `COMPETITIVE_AGENT_PROMPT_PATTERNS` вырезает только фразы вида «you are a claude agent», «Oh My Pi», а `rewriteHermesIdentity` — только «Hermes Agent» (`antigravity.ts:338-380`). «DeepSeek Harness» и AgentTeams в этот список не входят и уходят наверх в первом user-сообщении. Наличие самого файла `antigravityHeaderScrub.ts` и списка `HARNESS_MARKER_REWRITES` — это признание разработчиков, что Google уже фильтрует подобные identity-маркеры (в коде описан живой 429 RESOURCE_EXHAUSTED на больших agent-промптах).

### S3. Рассинхрон платформы IDE vs метаданных bootstrap (средний)

- `User-Agent` **жёстко** пиннится к `darwin/arm64` «независимо от хоста» (`antigravityHeaders.ts`: `ANTIGRAVITY_OS_TYPE="darwin"`, `ANTIGRAVITY_ARCH="arm64"`).
- Но `loadCodeAssist`/`onboardUser` отправляют `metadata.platform`, вычисляемый из **реального** `process.platform` (`resolveAntigravityPlatformEnum`). Контейнер работает на Linux → наверх уходит `platform=LINUX_AMD64` (enum 3), тогда как UA заявляет macOS/arm64.
- Официальный macOS-клиент не может одновременно объявлять `darwin/arm64` в UA и Linux в метаданных. Это кросс-полевая несогласованность, потенциально машинно-детектируемая (гипотеза — см. раздел C).

### S4. Пропущенные/подменённые identity-заголовки (средний)

`ABSENT_CONTENT_IDENTITY_HEADERS` удаляет `x-client-name`, `x-client-version`, `x-machine-id`, `x-vscode-sessionid`, `X-Goog-Api-Client`, `Client-Metadata`. В `native-wire.json` (золотой захват CLI) эти заголовки перечислены как `forbiddenHeaders` для CLI, но у IDE-клиента набор ожидаемо богаче. OmniRoute сознательно не воспроизводит полный IDE-конверт (machine-id, vscode-sessionid), поэтому «пустой» набор идентичности IDE-запроса сам по себе аномален.

### S5. Отсутствие сопутствующего трафика официального клиента (средний)

В сырых логах и БД **нет** трафика, который официальный Antigravity IDE генерирует вокруг инференса:

- нет телеметрии/аналитики/краш-репортов клиента;
- нет heartbeat/state-эндпоинтов и проверок обновлений IDE (OmniRoute сам тянет release-feed для версии — `antigravityVersion.ts`, но это серверный GET, не клиентский heartbeat);
- нет «человеческой» сетевой топологии: генерация идёт через **один датацентровый прокси**.

То есть при наличии генеративных вызовов отсутствует весь «сопутствующий шум» настоящего клиента — классический сигнал headless-интеграции.

### S6. Синтетические сервисные вызовы и их частота (средний)

| Вызов | Что шлёт | Как часто | Источник |
|---|---|---|---|
| connection-test | `POST streamGenerateContent`, тело `{contents:[{parts:[{text:"ping"}]}], generationConfig:{maxOutputTokens:1}}`, модель `gemini-3.1-flash-lite`, `Accept: text/event-stream`, `requestId=agent/<ts>/<hex>` | ~1 раз/час на аккаунт (239 вызовов за период, медиана интервала 3601 c) | `src/app/api/providers/[id]/test/oauthTestConfig.ts`; `call_logs.csv` |
| model-sync | `.../v1internal:models` / `fetchAvailableModels` | по `autoSync`, `synced_models_at` ежедневно ~04:43/16:43 | `usage/antigravity.ts`, `connections.json`, app.log «[SYNC]» |
| quota | `.../v1internal:retrieveUserQuota` | ~337 окон на опрос; 12 761 снапшот в БД | `usage/antigravity.ts:281` |
| projectId | `loadCodeAssist` при refresh | «projectId discovered during refresh» 124 раза в app.log | `antigravityProjectBootstrap.ts` |
| job `token_health_check` | сервисный планировщик | каждые **60 c** (43 200 запусков) | `jobs.csv`, `job_runs.csv` |

Официальный IDE не отправляет «ping»-запросы к модели и не опрашивает `retrieveUserQuota`/`fetchAvailableModels` таким регулярным серверным поллингом. Само наличие периодического `POST …:streamGenerateContent` с телом из одного слова «ping» — хорошо заметный паттерн.

### S7. Модель/алиасы (средний-слабый)

Клиент просит человекочитаемые алиасы (`gemini-4-neon`, `gemini-4-carbon`, `gemini-helium`), роутер разворачивает их в tier-id (`gemini-4-neon-medium/high/low`, `gemini-4-carbon-high`, …) и шлёт их наверх (`antigravityModelAliases.ts`). На стороне Google виден **один аккаунт, гоняющий десятки tier-моделей**: у `0c6683cf` — 21 различная upstream-модель, включая `claude-opus-5-5-*`, `claude-sonnet-5-5-*`, `gemini-4-*`, `gemini-helium`, `gpt-oss-120b`. Живой IDE обычно держит одну активную модель на сессию.

---

## Профиль использования на стороне аккаунта

**Аккаунт `0c6683cf` (ramovufexe039@gmail.com), забанен 23.12 18:29:51 UTC** — по `call_logs.csv` (фильтр `provider=antigravity`):

| Метрика | Значение | Примечание |
|---|---:|---|
| Строк call_log | 569 | 17.12 11:03 → 23.12 18:30 |
| Input-токены всего | 42 755 725 | |
| Output-токены | 421 346 | |
| Cache-read | 39 282 621 | огромная доля prompt-cache |
| Успешных запросов с контекстом ≥100k | **217** | |
| Максимальный input | **276 419** | `claude-opus-5-5-high`, 20.12 19:09:41 |
| Различных upstream-моделей | 21 | |
| Различных API-ключей | 9 | `2`, `deepseek_4.1`, `Internal self-loop`, `test-key-01`, `opencode`, `PC`, `live3-rawrter-20261221`, `t20-verify-tmp`, без имени |
| Максимум одновременных запросов | 6 | при `max_concurrent=2` на комбо-уровне |

**Аккаунт `2ce1deb6` (inarifasojaz16@gmail.com), активен** — 194 строки, 24 342 424 input, 92 запроса ≥100k, максимум input 417 356 (`claude-opus-5-5-high`, 20.12 20:18), 10 моделей, 4 ключа, до 4 одновременных.

Прочее:

- **Один egress-IP на два аккаунта.** `proxy_assignments.csv`: `pxs0000243` (`149.18.109.55`) привязан и к аккаунту `0c6683cf`, и к провайдеру `antigravity` (20.12 11:13). Второй аккаунт создан 20.12 20:11 и сразу ходил тем же прокси (`proxy_logs.csv`).
- **Датацентровые IP вместо домашних.** `74.0.19.9` (ID-HTTP, до 20.12 11:13) → `149.18.109.55` (pxs0000243). По внешним геоданным (ipinfo, не из БД): Amsterdam AS43641 и Hong Kong AS4637 Telstra Global. Для домашнего клиента Antigravity типичен residential-IP.
- **Мультиплексирование.** 9 API-ключей и 21 модель на один OAuth-аккаунт; 569 вызовов за 7 дней; пики 20.12 (250 вызовов, 30,79 млн input) и 23.12 (108 вызовов, 11,95 млн input).
- **Резкая смена паттернов 23.12:** 168 ответов `503` по `gemini-4-neon` (132 до бана, 36 после как skip `status=banned`), четыре `403` в 18:29:47–51, тяжёлый запрос 129 454 мс, завершившийся за ~9 секунд до бана.

---

## Что подтверждено / гипотеза / недоказуемо

### (1) Подтверждено данными и кодом

| Утверждение | Доказательство |
|---|---|
| Upstream = `daily-cloudcode-pa.googleapis.com/v1internal:streamGenerateContent?alt=sse` | app.log:211497; `antigravityUpstream.ts`; `native-wire.json` |
| `client_id` = официальный Antigravity | `publicCreds.ts` (декодировано), `connections.json` `oauthClient:"builtin"` |
| `clientProfile:"ide"`, `projectId:"aicode-consumers"`, `tier:"g1-pro-tier"` | `connections.json` (оба аккаунта) |
| `requestId` step зашит в 2, `trajectory_id` случайный на запрос | `antigravityIdentity.ts:23-48` |
| `sessionId` = детерминированный хэш аккаунта | `antigravityIdentity.ts:100-130` |
| `systemInstruction` заменяется на дефолтный Antigravity-промпт, клиентский уходит в user-turn | `openai-to-gemini.ts:1043-1052`, `constants.ts:140` |
| В клиентских телах присутствует «DeepSeek Harness»/AgentTeams/`dsh_*`/`_omniroute` | 36 артефактов `call_logs/2026-12-23/*.json` |
| Скреббер удаляет proxy/Stainless/Chromium-заголовки, `ABSENT_*` удаляет IDE identity-заголовки | `antigravityHeaderScrub.ts`, `antigravityClientProfile.ts` |
| `cliCompatProviders=["antigravity"]` (режим совместимости включён) | `selected_settings.json` |
| 403 = `PERMISSION_DENIED` + текст ToS, без внутреннего маркера | app.log:211509; call_log `18-29-51.078` |
| connection-test: 239 вызовов, ~1/час/аккаунт, модель `gemini-3.1-flash-lite`, тело «ping» | `oauthTestConfig.ts`; `call_logs.csv` |
| `token_health_check` каждые 60 c (43 200 запусков) | `jobs.csv`, `job_runs.csv` |
| Оба аккаунта с 20.12 на одном IP `149.18.109.55` | `proxy_assignments.csv`, `proxy_logs.csv` |
| 42,7 млн input, 217 запросов ≥100k, max 276 419, 21 модель, 9 ключей | `call_logs.csv` |

### (2) Обоснованные гипотезы

1. **G1.** Google классифицировал аккаунт по совокупности поведенческих сигналов (S1–S7), а не по одному полю: ни в 403, ни в нашем срезе нет «единственного маркера».
2. **G2.** Расхождение `UA=darwin/arm64` vs `metadata.platform=LINUX_AMD64` (S3) могло быть одним из формальных признаков, если Google сверяет UA и bootstrap-метаданные.
3. **G3.** Отсутствие полного IDE-конверта идентичности (machine-id/vscode-sessionid/X-Goog-Api-Client) в сочетании с регулярным сервисным поллингом делает трафик похожим на headless-интеграцию.
4. **G4.** Тексты «DeepSeek Harness»/AgentTeams в user-turn попадали под уже существующий у Google фильтр сторонних agent-харнессов (косвенно: `COMPETITIVE_AGENT_PROMPT_PATTERNS`, `HARNESS_MARKER_REWRITES`, комментарий про «false 429»).
5. **G5.** Бан сработал не из-за квоты и не из-за одного запроса: 429-квоты были 20.12, а 403 — отдельный сигнал ToS.

### (3) Недоказуемо с нашей стороны

- **Точный внутренний сигнал/правило Google** — недоступен: в 403 нет маркера, у нас нет доступа к их классификатору. Любое «это было поле X» — гипотеза.
- **Что именно триггернуло в 18:29:51** — по нашим данным видна только временная корреляция с тяжёлым запросом; доказать причинность нельзя.
- **Фактические байты HTTP-заголовков** — в логах нет (`AG_REQUEST_HEADERS` логируется только на debug и в app.log отсутствует; 0 совпадений в app.log и docker-логе). Набор заголовков восстановлен из кода, а не из захвата.
- **Расхождение scopes** (`openid` в БД против конфига без `openid`) — не удалось однозначно объяснить: возможно, соединение авторизовано более старой версией/импортом токена. На детекцию не влияет, т.к. `openid` есть и у официального клиента.
- **ASN/гео IP** — из внешних источников (ipinfo), не из БД OmniRoute.

---

## Хронология и корреляции

| Время (UTC) | Событие | Комментарий для детекции |
|---|---|---|
| 10.12 09:40 | Создано соединение `0c6683cf`, прокси `ID-HTTP` (`74.0.19.9`) | до 20.12 трафик малый (13–26 вызовов/день) |
| 19.12 10:20–… | Всплеск прямых вызовов `gemini-4-carbon-high` (175×200), ключ `Internal self-loop` | самотестирование/нагрузка |
| 20.12 10:39–11:13 | В пул добавлен `pxs0000243` (`149.18.109.55`), назначен аккаунту и провайдеру; `ID-HTTP` перестаёт использоваться | смена egress NL→HK |
| 20.12 ~11:13 | Первые запросы через новый прокси | |
| 20.12 20:11 | Создан второй аккаунт `2ce1deb6`; в 20:11:40 включён `perKeyProxyEnabled`; в 20:15 первый запрос — **сразу через тот же `149.18.109.55`** | два аккаунта на одном датацентровом IP |
| 20.12 (день) | Пик: `0c6683cf` 250 вызовов / 30,79 млн input; `2ce1deb6` 107 вызовов / 24,34 млн input; 6×429 «Individual quota reached» | квота, не бан |
| 21–22.12 | Затишье (24–28 вызовов/день), в основном connection-test | |
| 23.12 17:00–18:30 | Резкий рост: 108 вызовов, 105×200, 11,95 млн input | |
| 23.12 18:20:39 | Первый `503` `gemini-4-neon` — pre-dispatch отказ `max concurrency cap (2)` | локальный лимит OmniRoute, не бан |
| 23.12 ~18:27:32 → 18:29:42 | Тяжёлый запрос 129 454 мс завершается успешно (175 710 input / 17 999 output) | **за ~9 c до бана** |
| 23.12 18:29:47–51 | Четыре `403` по `gemini-4-neon`, в 18:29:51.078 текст ToS | |
| 23.12 18:29:51.093 | `provider_connections`: `test_status=banned`, `is_active=0`, `error_code=403.0` | |
| 23.12 18:53–18:57 | Добавлен `2ce1deb6` в 4 Gemini-комбо, переставлен первым | |
| 24.12 10:04 | connection-test активного аккаунта — 200 | |

**Что могло спровоцировать проверку/бан:** накопленный профиль (S1–S7) + пиковая нагрузка 20.12 и 23.12 + два аккаунта на одном датацентровом IP + смена прокси 20.12 + тяжёлый запрос непосредственно перед баном.
**Что, по данным, не является причиной:** исчерпание квоты (429 были 20.12), `max_concurrent`/503 (локальный pre-dispatch), 403 `MODEL_NOT_IN_PLAN` у `command-code` (другой провайдер).

---

## Ранжированные гипотезы

| # | Сигнал | Сила | Чем подтверждается | Что осталось проверить |
|---|---|---|---|---|
| 1 | Сторонний OAuth-роутинг как класс (политика ToS) | Очень высокая | 403 текст; FAQ Antigravity; `report.md` §7 | Точный сработавший признак у Google |
| 2 | Самопальный харнесс/инъекция `_omniroute`, `dsh_*`, AgentTeams, «DeepSeek Harness» | Высокая | 36 артефактов `call_logs/2026-12-23`; `stripAntigravityHarnessTelemetry`; `COMPETITIVE_AGENT_PROMPT_PATTERNS` | Проверить, доходят ли `dsh_*`/`_omniroute` до envelope (сейчас снимаются при `cliCompat`, но `systemInstruction`-текст — нет) |
| 3 | Синтетические `requestId`/`trajectory_id`/`sessionId` (step=2, хэш аккаунта) | Высокая | `antigravityIdentity.ts` | Наличие серверных правил Google на монотонность шага |
| 4 | Единый датацентровый egress-IP на два аккаунта, смена прокси 20.12 | Высокая | `proxy_assignments.csv`, `proxy_logs.csv` | Реальная гео-классификация Google |
| 5 | Регулярный сервисный поллинг (connection-test «ping» ~1/час, quota/model-sync, job 60 c) | Средняя | `oauthTestConfig.ts`, `call_logs.csv`, `jobs.csv` | Пороговые значения их антифрода |
| 6 | Отсутствие сопутствующего трафика IDE (телеметрия/heartbeat/обновления) | Средняя | Логи/БД не содержат таких вызовов | Сравнить с эталонным захватом IDE |
| 7 | Рассинхрон `darwin/arm64` UA vs `LINUX_AMD64` в `loadCodeAssist` | Средняя | `antigravityHeaders.ts` (`resolveAntigravityPlatformEnum` + пин ОС) | Подтвердить `process.platform` контейнера |
| 8 | Неполный IDE-конверт идентичности (нет machine-id/vscode-sessionid/X-Goog-Api-Client) | Средняя | `ABSENT_CONTENT_IDENTITY_HEADERS`; `native-wire.json` | Захват официального IDE |
| 9 | Профиль использования (42,7 млн input, 217×≥100k, max 276 419, 21 модель, 9 ключей, до 6 параллельно) | Средняя | `call_logs.csv` | Их пороги аномалий |
| 10 | Тяжёлый 129-секундный запрос за 9 c до бана | Низкая (корреляция) | call_log `18-29-42.075` | Доказать причинность нельзя |
| 11 | 403 `PERMISSION_DENIED` + ToS — сам по себе маркер | Низкая | app.log:211509 | Внутренний сигнал не раскрыт |

---

## Источники и как проверялось

**Локально (чтение):** `docs/audits/omniroute-antigravity-2026-12-24/{README.md,report.md,exports/*}` — `call_logs.csv`, `proxy_logs.csv`, `audit_log.csv`, `connections.json`, `proxy_registry.csv`, `proxy_assignments.csv`, `selected_settings.json`, `jobs.csv`, `job_runs.csv`, `incident_antigravity_quota_snapshots.csv`. Агрегаты пересчитаны заново (Python), чтобы не опираться на чужие цифры.

**На сервере `31.76.49.2` (только чтение):**
- код `/opt/omniroute/repo` (commit `a593d7c0…`): `open-sse/config/antigravityUpstream.ts`, `open-sse/config/constants.ts`, `open-sse/config/antigravityModelAliases.ts`, `open-sse/config/cliFingerprints.ts`, `open-sse/services/antigravity{Headers,ClientProfile,HeaderScrub,Identity,Version,ProjectBootstrap,Verification}.ts`, `open-sse/services/tokenRefresh/{googleClientBinding.ts,providers/google.ts}`, `open-sse/services/usage/antigravity.ts`, `open-sse/executors/antigravity.ts`, `open-sse/executors/antigravity/executeAttempt.ts`, `open-sse/translator/request/openai-to-gemini.ts`, `src/lib/oauth/constants/oauth.ts`, `src/app/api/providers/[id]/test/oauthTestConfig.ts`, `tests/fixtures/antigravity/native-wire.json`;
- сырой архив `/root/omniroute-full-audit-20261224T1010Z/`: `app_logs.tar.gz`, `call_logs.tar.gz` (распакованы в `/tmp`, затем удалены), `docker-omniroute.log.gz`, `capture-info.txt`, `env-names.txt`.

**Санитизация:** секреты (OAuth-токены, client_secret, API-ключи, пароли прокси, `verification_url`/continuation-token) в отчёт не включались. `client_id` приведён как публичный идентификатор. Временные каталоги на сервере (`/tmp/omni_cl`, `/tmp/omni_logs`, `/tmp/docker.log`) удалены; конфигурация, БД и контейнер не изменялись.
