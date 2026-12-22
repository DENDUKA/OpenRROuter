# WebApp — CLAUDE.md

ASP.NET Core **Razor Pages** (не Blazor) — публичный сайт, кабинет пользователя и админка. **HTTP (порт 5004)**, cookie-аутентификация, локализация ru/en. К Auth/Billing/ControlPlane/Collector/Content ходит gRPC-клиентом; к ApiGateway, нодам 9Router, OpenRouter, ЦБ РФ, Rollypay и Brevo — HTTP. **Доменной БД нет** — единственное прямое подключение к Postgres это аналитический синк `orr_analytics` (продуктовые события).

## Bootstrap ([Program.cs](Program.cs))

- `AddSeqLogging("webapp")` + `AddOpenTelemetryMetrics` (`MapOpenTelemetryEndpoints`), `GET /health`.
- **Локализация**: `AddLocalization(ResourcesPath = "Resources")` + `AddViewLocalization` +
  DataAnnotations через `SharedResource`. Культуры — из
  [`SupportedCultures`](Services/Localization/SupportedCultures.cs) (`ru` по умолчанию, `en`),
  провайдеры только **cookie → Accept-Language** (query-string нет).
  `UseRequestLocalization()` стоит после `UseStaticFiles` и **до** `UseAuthentication`.
- **Cookie-auth**: основная схема `Cookies` (LoginPath/AccessDeniedPath `/Login`, HttpOnly,
  SameSite=Lax, 30 дней, sliding) + вторая схема `External` (`.orr.ext`, Path=/, SameSite=Lax, SecurePolicy=Always) для OAuth.
- **Внешний логин регистрируется условно** — Google при заданных `Google:ClientId`/`ClientSecret`
  (callback `/signin-google`), Yandex при `Yandex:ClientId`/`ClientSecret` (callback `/OAuth-yandex`),
  оба с `SignInScheme = "External"`. Без гварда OAuth-хендлер падает 500 на `/Login`
  («ClientId option must be provided»).
  Канонический `redirect_uri` (`https://<host>/signin-google` и `https://<host>/OAuth-yandex`) принудительно
  нормализуется в `OnRedirectToAuthorizationEndpoint` без префикса локали `PathBase` (`/en`), чтобы
  провайдеры не выдавали `redirect_uri_mismatch`, а выбранная культура прокидывается через `AuthenticationProperties.Items["culture"]`
  и сохраняется в куку `.AspNetCore.Culture` в `ExternalCallback`.
  `CorrelationCookie` обязана иметь `Path = "/"`, `SameSite = None`, `SecurePolicy = Always`, чтобы кука корреляции
  не привязывалась к префиксу `/en` при старте с английской локали и успешно возвращалась браузером на callback.
  `OnRemoteFailure` ловит ошибки/отмены OAuth и мягко редиректит на `/login?error=oauth_failed`.
- **Telegram-вход (только администраторы)** — отдельный Telegram Login Widget, не OAuth-схема.
  Включается только при заданных `Telegram:BotToken` и `Telegram:BotUsername`; иначе виджет
  скрыт, POST-обработчики возвращают 404, а CSP не расширяется. Проверка подписи, привязка
  и ограничения — в разделе «Telegram-вход (только администраторы)» ниже.
- **gRPC-клиенты**: Auth(5001), Billing(5002), ControlPlane(5003), Collector(5005), Content(5007) —
  keep-alive `SocketsHttpHandler` + `GrpcDeadlineInterceptor` (`GrpcServices:CallDeadlineSeconds`,
  дефолт 30). Billing и Content дополнительно с `ServiceAuthClientInterceptor`:
  **`ServiceAuth:BillingToken` обязателен — без него сервис падает на старте**; Content по умолчанию
  переиспользует те же caller/token (`ServiceAuth:ContentCaller`/`ContentToken` переопределяют),
  и у его канала лимит сообщения поднят до 8 MiB (картинки инструментов ≤ 1 MiB).
- **Именованные `HttpClient`**: `ApiGateway` (`ApiGatewayUrl`, 120с), `RouterNode`
  (HTTP/1.1 exact, 20с), `DirectNodeChat` (HTTP/1.1, 120с — прямой чат с нодой из `/admin/nodes`),
  `OpenRouterDirect` (`https://openrouter.ai`, 20с), `Cbr`, клиент Rollypay, клиент Brevo,
  `YandexPay` (sandbox Merchant API, 15с).
- `AddEmailInfrastructure`, `AddProductAnalytics` (BuildingBlocks),
  currency-слой, платежи, rate-limit политика вебхука.
- **Hosted services**: `EmailDispatchWorker`, `CbrRateRefresher`, `PaymentReconciliationWorker`,
  `ReasoningEnrichmentWorker`.
- **`UseForwardedHeaders` — самый первый middleware** (XFF/Proto/Host от Caddy, `KnownNetworks`/
  `KnownProxies` очищены, `ForwardLimit = 1`). Обрабатывается только ближайший hop Caddy: это не даёт
  подставленным клиентским частям `X-Forwarded-For` создавать новые bucket'ы rate limit вебхука, сохраняя
  forwarding схемы и host для OAuth `redirect_uri` и абсолютных URL.
- **Data Protection** персистится в файловое хранилище по пути `DataProtection:KeyRingPath`
  (env `DataProtection__KeyRingPath`, в compose — named volume `webapp_keys` →
  `/var/lib/orr/dataprotection-keys`). Без этого ключи живут в ephemeral-ФС контейнера, каждый
  рестарт генерирует новое кольцо → выкидывает залогиненных (cookie-auth ticket защищён этими
  ключами) и плодит `AntiforgeryValidationException` ("key {guid} was not found in the key ring")
  на оставшихся антифоргери-куках. `SetApplicationName("OpenRussiaRouter.WebApp")` фиксирует
  дискриминатор. В unit-тестах (`WebAppFactory`) путь пуст — антифоргери там глобально выключен.
- `PaymentStartupGuard.Validate(...)` сразу после `builder.Build()`.
- **Security headers** (`Program.cs`): сразу после `UseForwardedHeaders` — `UseHsts()`
  (HSTS, работает только для HTTPS, localhost исключён ASP.NET Core по умолчанию)
  + inline middleware с `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`,
  `Referrer-Policy: strict-origin-when-cross-origin`,
  `Content-Security-Policy: default-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; script-src 'self' 'unsafe-inline' https://pay.yandex.ru; frame-src https://pay.yandex.ru; connect-src 'self' https://pay.yandex.ru; frame-ancestors 'none'`.
  Базовые записи аналитики (GA4: `*.google-analytics.com` + голый `analytics.google.com` +
  `googletagmanager.com`; Яндекс: `mc.yandex.ru|com`, `mc.webvisor.org|com`, `yastatic.net`,
  `wss://` в `connect-src`) дописываются условно по секции `Analytics` — см. раздел
  «Веб-аналитика» ниже. При заданных `Telegram:BotToken` и `Telegram:BotUsername` в
  `script-src` добавляются `https://telegram.org` и `'unsafe-eval'`, а в `frame-src` —
  `https://oauth.telegram.org`; с пустыми ключами CSP остаётся прежней. `'unsafe-eval'` нужен
  скрипту Telegram Login Widget: он разбирает `data-onauth` через `eval` и без разрешения падает
  до вставки iframe.
  Это первый эшелон защиты clickjacking и второй эшелон для T-013 (XSS через markdown).
  `UseHsts` автоматически неактивен в Development.
- **Канонизация URL** — инлайн-middleware сразу **после `UseStaticFiles`**, отдаёт 301 через
  [`CanonicalUrlNormalizer`](Services/Seo/CanonicalUrlNormalizer.cs). Снимает хвостовой `/` и
  понижает регистр у **закрытого списка** статических публичных путей. Понижать регистр всего
  подряд нельзя: `/providers/logo/{id}`, `/tools/image/{guid}` и слаги моделей сравниваются
  ordinal ниже по стеку (у моделей своя канонизация — `ModelDetailRoute`). Только GET/HEAD:
  301 на POST выкинул бы тело запроса. После `UseStaticFiles` — чтобы статика отдавалась нетронутой.
- Маппинг эндпоинтов: `MapRazorPages`, `MapControllers`, `MapOpenTelemetryEndpoints`,
  `PaymentWebhookEndpoint.Map`, `AlertWebhookEndpoint.Map`, `BotDailySummaryEndpoint.Map`,
  `BotNodesEndpoint.Map`, `SitemapEndpoint.Map`
  (динамический XML-sitemap, `Api/SitemapEndpoint.cs`). `UseRateLimiter()` — **до** маппинга.

## Структура

| Папка | Содержимое |
|---|---|
| `Pages/` | Razor Pages (`.cshtml` + `.cshtml.cs`), [`PageModelBase`](Pages/PageModelBase.cs) (`CurrentUser`). Layout'ы: `_Layout` (общий), `_CatalogLayout` (публичные), `_WorkspaceLayout` (кабинет), `_AdminLayout` (админка), партиал `_IntegrationExamples` |
| `Api/` | Minimal-API эндпоинты: [`PaymentWebhookEndpoint`](Api/PaymentWebhookEndpoint.cs), [`AlertWebhookEndpoint`](Api/AlertWebhookEndpoint.cs), [`BotNodesEndpoint`](Api/BotNodesEndpoint.cs) (список нод и квоты провайдеров для Telegram-бота), `BotDailySummaryEndpoint`, общий гейт [`BotEndpointAuth`](Api/BotEndpointAuth.cs), `SitemapEndpoint` |
| `Controllers/` | MVC-контроллеры для того, что нужно с любой страницы или отдаёт бинарь: `PreferencesController`, `PublicProviderLogoController`, `PublicToolLogoController`, `PublicToolImageController`, `Admin/ProviderLogoController`, `Admin/GatewayTestController` |
| `Services/Auth` | `AuthProvider` (gRPC→Auth) + DTO, `AuthException`; `TelegramLoginVerifier` (проверка Telegram Login Widget), `TelegramAuthOptions`, `TelegramLoginInput`, `LinkedExternalProviderInfo` |
| `Services/Billing` | `BillingProvider` (gRPC→Billing) + DTO (balance, usage, models, providers, anomalies, tags, payments, лимиты ключей), `PlatformSettingKeys`, `TelegramChannelBonusStatusInfo`, `BillingException`; `Services/Promotions/TelegramChannelBonusSettings` — модель и валидация настроек бонуса за Telegram-канал |
| `Services/Catalog` | [`ModelDetailRoute`](Services/Catalog/ModelDetailRoute.cs) — единственный источник истины URL-контракта `/models/{provider}/{slug}` (построение ссылок, канонизация, матчинг старых форм) |
| `Services/Content` | `ContentProvider` (gRPC→Content) — каталог Tools, логотипы/картинки, `ContentException` |
| `Services/ControlPlane` | `ControlPlaneProvider` (gRPC) + `RouterNodeApiProvider` (прямой HTTP к admin API нод и `/v1/chat/completions`) |
| `Services/Collector` | `CollectorProvider` (gRPC→Collector) |
| `Services/Payments` | Чекаут, провайдеры, вебхук-процессор, гвард, воркер сверки, `Rollypay/`, `YandexPay/` |
| `Services/Currency` | Display-only слой курсов ЦБ РФ: `CbrClient`, `CbrRateSnapshot`, `CbrRateRefresher`, `CbrExchangeRateProvider`, `CurrencyFormatter`, `DisplayCurrency` |
| `Services/Enrichment` | `OpenRouterCatalogClient` (обогащение каталога моделей), `ReasoningEnrichmentWorker` |
| `Services/Legal` | `LegalDocumentService` — рендер `docs/mandatory/*.md` в страницы `/legal/*` |
| `Services/Markup` | `MarkdownRenderer` (санитизация недоверенного markdown), `MonogramSvg` (фолбэк-логотип) |
| `Services/State` | `UserSession`, `ClaimsExtensions` (`GetUserId`, `GetSessionToken`); рядом `Services/ApiBaseUrlResolver.cs`, `Services/SiteBaseUrlResolver.cs`, `Services/ColorContrast.cs` |
| `Email/` | Очередь + воркер + два транспорта (SMTP/Brevo API), шаблоны, рассылки |
| `Resources/` | `.ru.resx`/`.en.resx`: `SharedResource` + per-page ресурсы, путь зеркалит путь страницы (`Resources/Pages/Workspace/Credits.*.resx`) |
| `Support/` | `SupportSettings` (секция `Support`) + канал Telegram-бота (BOT-001): `SupportBotSettings`, `SupportBotEvent`/`SupportBotEventQueue`, `SupportBotNotifier`, `SupportBotEventWorker`; `TelegramChannelMembershipClient` — HTTP-клиент проверки членства в Telegram-канале через `tg_bot` (`POST /v1/telegram/channel-member`) |
| `wwwroot/` | `app.css` + его минифицированная копия `app.min.css` (layout подключает только вторую — править согласованно), локальный `bootstrap/`, `favicon.png`, `icons/`, `js/tool-editor.js`, `js/stats-heatmap.js`, `robots.txt`, `og-image.png` (OG-баннер 1200×630). Своего фронтенд-билда нет, CDN не используется |

## Карта маршрутов

**Кебаб-кейс не выводится автоматически**: маршрут — это либо явная директива `@page "..."`, либо
PascalCase-путь файла. Источник истины — директивы `@page`; в корневом `CLAUDE.md` часть путей
записана в «причёсанном» виде.

| Группа | Маршруты |
|---|---|
| Публичные | `/` (лендинг, `Pages/Index`), `/models`, `/models/{provider}/{slug}`, `/providers`, `/providers/{id}`, `/tools`, `/tools/{id}`, `/docs`, `/support`, `/legal/offer`, `/legal/privacy`, `/error` |
| Аутентификация | `/login`, `/signup` → `/verify-email`, `/forgot-password` → `/reset-password`, `/invite/{token}`, `/logout`, `/login/externalcallback` |
| Кабинет (`[Authorize]`) | `/workspace` (редирект на `/workspace/apikeys`), `/workspace/apikeys`, `/workspace/apikeys/limits`, `/workspace/activity`, `/workspace/credits`, `/workspace/paymentsuccess`, `/workspace/settings`, `/workspace/stats`, `/workspace/stats/{userId}` |
| Админка (`[Authorize(Roles = "Admin")]`) | `/admin`, `/admin/users`, `/admin/users/{userId}/edit`, `/admin/topups`, `/admin/models`, `/admin/models/sync`, `/admin/models/prices`, `/admin/tags`, `/admin/providers`, `/admin/tools`, `/admin/tools/edit/{id?}`, `/admin/nodes`, `/admin/nodes/{nodeId}`, `/admin/nodes/{nodeId}/edit`, `/admin/nodes/{nodeId}/provider-limits`, `/admin/subscriptions`, `/admin/anomalies`, `/admin/requests`, `/admin/broadcast`, `/admin/gatewaytest` |
| Платежи | `/pay/mock/{paymentId}` (dev-заглушка, `[Authorize]`), `POST /workspace/credits/yandexpay/checkout` (admin-only, JSON), `POST /v1/webhook` (Yandex Pay JWT ES256, анонимный) |
| Контроллеры | `POST /preferences/currency` (`[Authorize]`), `POST /preferences/language` (анонимно, ставит culture-cookie), `GET /providers/logo/{id}`, `GET /tools/logo/{id}` (фолбэк — монограмма), `GET /tools/image/{id:guid}`, `GET /admin/providers/logo/{id}`, `POST /admin/gatewaytest/stream` (SSE) |
| Служебные | `POST /webhook/{provider}`, `POST /internal/alerts/grafana`, `GET /internal/bot/daily-summary`, `GET /internal/bot/nodes`, `GET /internal/bot/nodes/{nodeId}/provider-quotas`, `GET /health`, `GET /sitemap.xml` (динамический XML-sitemap, `Api/SitemapEndpoint.cs`), OTel-эндпоинты |

Все POST-контроллеры под `[ValidateAntiForgeryToken]`.

### Telegram-вход (только администраторы)

Вход через Telegram Login Widget разрешён только уже привязанному Telegram-аккаунту
администратора: регистрация, автосоздание пользователя и автолинковка по email для Telegram
запрещены. Конфигурация — `Telegram:BotToken` + `Telegram:BotUsername` (в prod compose — env
`Telegram__BotToken`/`Telegram__BotUsername` из `TELEGRAM_LOGIN_BOT_TOKEN`/`TELEGRAM_LOGIN_BOT_USERNAME`).
Оба ключа обязательны: при пустом любом из них виджет не рендерится, а POST-обработчики
возвращают 404. `Telegram:BotToken` — секрет, в репозиторий и логи не попадает; username
указывается без `@`.

- **Проверка виджета.** [`TelegramLoginVerifier`](Services/Auth/TelegramLoginVerifier.cs) проверяет
  payload: `id` — канонический положительный int64; `hash` — 64 hex; HMAC-SHA256 с ключом
  `SHA256(bot_token)` по data-check-string из отсортированных по алфавиту `id`, `auth_date`,
  `first_name`, `last_name`, `username`, `photo_url` (`hash` исключён, пустые поля не входят);
  сравнение constant-time (`CryptographicOperations.FixedTimeEquals`). `auth_date` не старше
  5 минут (`MaxAge`), допустимый будущий перекос — 1 минута; иначе `expired`. Коды ошибок:
  `not_configured`, `invalid_payload`, `invalid_signature`, `expired`. Токен и присланный hash
  не логируются.
- **`/login`.** При включённом виджете рендерятся скрипт `telegram-widget.js?22` и скрытая
  POST-форма с `TelegramInput.*`; `data-onauth` переносит поля пользователя в форму и отправляет
  её на `?handler=Telegram`. `OnPostTelegramAsync` при выключенной функции отдаёт 404, проверяет
  подпись и свежесть, затем вызывает `AuthProvider.LoginWithLinkedExternalProviderAsync("telegram", id)`.
  AuthService сам проверяет, что аккаунт привязан и имеет роль Admin; ошибки
  `external_login_not_linked`, `telegram_admin_only`, `user_disabled` показываются сообщением.
  Cookie-сессия выдаётся только после успешного RPC; `IsNewUser` всегда `false`.
- **`/workspace/settings`.** Панель Telegram-входа показывается только при `IsAdmin && TelegramEnabled`.
  Администратор привязывает Telegram виджетом (`?handler=LinkTelegram` → `LinkExternalProviderAsync`),
  отвязывает формой (`?handler=UnlinkTelegram` с `providerSub` → `UnlinkExternalProviderAsync`).
  Список привязок читается `ListExternalProvidersAsync` и фильтруется по `provider = "telegram"`.
  Оба POST-обработчика возвращают 404 при выключенной функции и 403 не-администратору;
  AuthService повторно проверяет статус при привязке/отвязке и роль при входе, поэтому скрытие UI
  не является защитой. Конфликты показываются сообщением: `external_login_already_linked` — уже
  привязан к своему аккаунту, `external_login_conflict` — к чужому, `external_login_not_found` —
  отвязывать нечего. Отдельная карточка «Telegram-канал» в этом же кабинете управляется бонусом и
  доступна не только администратору — см. раздел «Бонус за Telegram-канал» ниже.
- **CSP и POST.** При включённом Telegram в CSP добавляются `https://telegram.org` и
  `'unsafe-eval'` (`script-src`), а также `https://oauth.telegram.org` (`frame-src`); при пустых
  ключах политика не меняется. `'unsafe-eval'` обязателен самому `telegram-widget.js` (`data-onauth`
  разбирается через `eval`). Виджет и скрытые формы отправляются обычным POST Razor Pages: antiforgery-токен добавляется
  тег-хелпером формы и проверяется автоматически (без токена — 400). Inline-обработчики
  `onOrrTelegramAuth`/`onOrrTelegramLink` живут в разметке страниц и разрешены текущей
  `script-src 'self' 'unsafe-inline'`. Все три виджета (вход, привязка администратора и карточка
  бонуса) встраиваются без `data-request-access="write"`: бот не запрашивает право писать
  пользователю, а `data-onauth` получает только публичные поля Telegram для привязки и проверки.
- **Ограничения.** Нет Telegram-регистрации и автосоздания аккаунта, входа по Telegram для
  не-администраторов и отдельного Telegram-провайдера в cookie-схеме `External` (это не OAuth).
  Привязка/отвязка Telegram в AuthService разрешена любому `Active`-аккаунту (нужна для бонуса за
  канал), но вход и панель Telegram-входа в `/workspace/settings` остаются только для
  администраторов. Домен для Login Widget задаётся владельцем в BotFather (`/setdomain`); без него
  Telegram отвечает `Bot domain invalid` даже при корректных ключах. Порядок запуска — в корневом
  [CLAUDE.md](../../CLAUDE.md).

### Бонус за Telegram-канал

Отдельный от Telegram-входа поток: пользователь привязывает Telegram и получает однократный
денежный бонус, если состоит в настроенном канале. Настройки — в Admin → `/admin` → Promotions
(`Pages/Admin/Index.cshtml{,.cs}`), секция Telegram Channel Bonus; хранятся в
`billing.platform_settings` под ключами `promotions.telegram_channel.enabled` (дефолт `false`),
`amount_usd` (дефолт `0.40`, `0.01..100`), `url` (`t.me`/`telegram.me`, нормализуется в `https`,
query/fragment отбрасываются), `chat_id` (`@username` 5..32 или числовой Telegram id, включая
`-100…`) и `admin_only` (дефолт `true`). Валидация — общая
[`TelegramChannelBonusSettingsRules`](Services/Promotions/TelegramChannelBonusSettings.cs); при
ошибке `SavePromo` ничего не сохраняет и перезагружает прежние значения. Старые промо-ключи
(`start_balance`, `first_top_up`) и стартовый/первый бонусы не меняются. Секция в админке видна
администратору всегда, даже при `Enabled=false`.

- **Приглашение на главной (`/`, «Быстрый старт»).** Блок `quickstart-telegram` с иконкой
  Telegram и ссылкой на `https://t.me/rawrter` показывается в панели «Начните за 5 шагов».
  При активном публичном бонусе текст и сумма берутся из настроек (`Home_QuickstartTelegram_DescBonus`),
  иначе рендерится нейтральное приглашение. Если авторизованный пользователь уже получил
  `TelegramChannelBonus`, блок не рендерится; статус запрашивается через
  `BillingProvider.GetTelegramChannelBonusStatusAsync` только при активном приглашении, а ошибка
  или недоступность Billing оставляет блок видимым. Анонимные посетители видят приглашение всегда.
- **Карточка «Telegram-канал» (`/workspace/settings`).** Отдельная от admin-only карточки
  Telegram-входа. Видна только при `Enabled && настроены URL и chat_id && User.Status == Active &&
  (IsAdmin || !AdminOnly)`. При выключенном/недостроенном бонусе POST-обработчики
  `LinkChannelTelegram` и `CheckTelegramChannel` возвращают 404, при неподходящем пользователе
  (`PendingVerification`/`Disabled`, либо non-admin при `admin_only=true`) — 403 до вызова
  проверки членства и начисления. `LinkChannelTelegram` дополнительно возвращает 404, если не
  настроен Telegram-вход (`Telegram:BotToken`/`Telegram:BotUsername`, нет `TelegramLoginVerifier`):
  без виджета привязать Telegram нельзя, но для уже привязанного аккаунта `CheckTelegramChannel`
  продолжает работать. Проверка на сервере повторяется в каждом POST-обработчике, а не только
  скрытием блока.
- **Поток.** Если Telegram ещё не привязан, карточка рендерит Telegram Login Widget (подпись
  проверяет тот же `TelegramLoginVerifier`) и скрытую POST-форму `?handler=LinkChannelTelegram`;
  после валидной подписи вызывается `AuthProvider.LinkExternalProviderAsync(userId, "telegram",
  id)` (уже существующая своя привязка не ошибка) и сразу проверяется членство. Для уже
  привязанного Telegram показывается кнопка «Проверить подписку» (`?handler=CheckTelegramChannel`),
  для уже начисленного бонуса — статус без виджета и кнопки. Сумма берётся только из серверных
  настроек; повторное начисление невозможно (Billing идемпотентен). Не-участник получает
  сообщение без начисления. Однократная привязка Telegram обязательна: без numeric Telegram ID
  бот не может вызвать `getChatMember` (список участников канала Bot API не отдаёт); виджет при
  этом не запрашивает `request_access=write`.
- **Клиент членства.** [`TelegramChannelMembershipClient`](Support/TelegramChannelMembershipClient.cs)
  (`ITelegramChannelMembershipClient`) шлёт `POST {origin(Support:Bot:Endpoint)}/v1/telegram/channel-member`
  с `Authorization: Bearer <Support:Bot:AuthToken>` и JSON `{chatId,userId}`; использует
  named-HttpClient `SupportBotEventWorker` и истекает вместе с запросом. **Новых env-ключей
  WebApp не требуется** — переиспользуются существующие `Support:Bot:Endpoint`/`Support:Bot:AuthToken`
  (в prod compose уже заданы); отдельный токен бота-проверяющего живёт в `tg_bot`
  (`TELEGRAM_CHANNEL_BOT_TOKEN`). Клиент **fail-closed**: не задан endpoint/токен, не-200,
  network/timeout, невалидный или противоречивый JSON (`isMember`/`status` не согласованы) →
  `Succeeded=false` с кодом (`not_configured`/`unavailable`/`http_error`/`invalid_response`/
  `network_error`/`invalid_request`), начисление не выполняется. В лог пишутся только HTTP-статус
  и код ошибки, без токена и тела ответа Telegram.
- **Локализация и UI.** Все строки карточки/ошибок — в `Resources/SharedResource.{ru,en}.resx`
  (`Settings_TelegramChannel*`) и `Resources/Pages/Workspace/Settings.{ru,en}.resx`; оба языка
  обязательны. Inline-обработчик `onOrrTelegramChannelLink` разрешён текущей
  `script-src 'self' 'unsafe-inline'`; POST-форма защищена antiforgery тег-хелпером. Виджет
  использует `telegram.org`/`oauth.telegram.org`, которые добавляются в CSP только при включённом
  Telegram-входе (`Telegram:BotToken`+`Telegram:BotUsername`); без него виджет в карточке не
  рендерится (показывается предупреждение о недоступности).

### Личная статистика (`/workspace/stats`)

`Pages/Workspace/Stats.cshtml` (`@page "/workspace/stats/{userId?}"`, `[Authorize]`, `_WorkspaceLayout`)
показывает статистику по `BillingService.GetUserUsageStats`. Ссылки на неё есть в меню
пользователя (`_Layout`, «Моя статистика»), в боковом меню кабинета (`_WorkspaceLayout` — пункт
активен и на `/workspace/stats/{userId}`) и в списке `/admin/users` (email пользователя ведёт на
`/workspace/stats/{userId}`).

- **Доступ.** Свой `userId` или пустой сегмент — статистика владельца. Администратор может
  открыть существующего пользователя: `AuthProvider.GetUserAsync` подтверждает существование,
  для известного рендерится режим просмотра с плашкой и ссылкой назад, для неизвестного —
  `Response.StatusCode = 404` и штатный HTML-блок «не найден» (глобального `UseStatusCodePages`
  нет, голый `NotFound()` не используется). Чужой не-админ получает `Response.StatusCode = 403`
  с сообщением на странице и **без редиректа**: `Forbid()` в WebApp уводит на
  `AccessDeniedPath = "/Login"`, то есть залогиненный пользователь увидел бы форму входа вместо
  честного 403. Гость без cookie до страницы не доходит — `[Authorize]` отправляет его на
  `/Login` штатным challenge. Ошибки Auth/Billing перехватываются и показываются алертом, а не 500.
- **Периоды и окна.** `?period=1d|7d|30d` (дефолт `30d`, неизвестное значение нормализуется в
  `30d`) задаёт окно сводки и таблицы «По моделям»: `now − 24 ч` / `7 сут` / `30 сут` до `now`
  UTC, границы включительно. Heatmap от периода не зависит — всегда последние 30 календарных
  дней UTC включая сегодня, от `00:00 UTC` первого дня до `now`; сетка раскладывается по
  неделям Пн–Вс. Смена периода — GET-форма, без клиентского роутинга.
- **Контракт `GetUserUsageStats`.** Читающий RPC в `billing.proto`: запрос
  `GetUserUsageStatsRequest{user_id, summary_from_utc, summary_to_utc, heatmap_from_utc,
  heatmap_to_utc}` (ISO-8601 round-trip строки, оба окна с включительными границами), ответ
  `GetUserUsageStatsResponse{total_requests, total_input_tokens, total_output_tokens,
  total_cache_tokens, total_cost_usd, models, daily_buckets}`. `models` — существующий
  `ActivityModelSummary` за summary-окно; `daily_buckets` — `DailyTokenUsageBucket` на каждую
  календарную дату UTC (`YYYY-MM-DD`) с `DailyModelUsage models` внутри (отсортированы по
  `cost_usd` desc, `requests` desc, `model_id`). Деньги — invariant-строки. Пустой `user_id`
  даёт пустой ответ; при отсутствии границ Billing подставляет `UnixEpoch`/`UtcNow`, а
  heatmap-границы наследуют summary-границы.
- **Агрегация по `user_id`, а не по ключам.** Источник — `billing.usage_records`, фильтр
  `where user_id = @UserId`; список `api_key_ids` не собирается, поэтому в статистику попадает
  расход по удалённым и отключённым API-ключам. Три SQL-запроса (итоги, модели за summary-окно,
  дневные модели за heatmap-окно) выполняются одним `QueryMultipleAsync`; дневная группировка —
  `(created_at_utc AT TIME ZONE 'UTC')::date`. Все три фильтруют по `(user_id, created_at_utc)`
  и укладываются в существующий индекс `ix_billing_usage_records_user_created_request` — новых
  SQL-миграций нет.
- **Инвариант токенов.** Как в
  [`TokenUsage`](../OpenRussiaRouter.BuildingBlocks/Usage/TokenUsage.cs): `CacheTokens` —
  подмножество `InputTokens`, поэтому `Total = Input + Output`, кэш повторно не прибавляется.
  Это же закреплено в `UserUsageStatsInfo`, `StatsModel.TotalTokens` и
  `HeatmapDayView.TotalTokens`. Не суммировать input + output + cache на странице.
- **Heatmap-тултип без inline-скриптов.** Данные каждого дня — в серверных `<template
  id="st-day-tpl-{index}">`; `wwwroot/js/stats-heatmap.js` (подключается с `defer`; inline-JS
  избегается из-за CSP) показывает тултип по hover/focus/click, держит его в границах viewport и
  скрывает по Escape, клику вне клетки, scroll/resize. Hover слушается через
  `pointerenter`/`pointerleave` с игнором `pointerType === 'touch'` (фолбэк
  `mouseenter`/`mouseleave`): синтетический `mouseleave` после тапа не должен закрывать
  тултип, касание открывает его через `focus`/`click`. В тултипе до 8 моделей дня + агрегированная
  строка «ещё N».

**`/models/{provider}/{slug}` — не «id, разрезанный по слэшу».** Публичный id модели этому шаблону
не подчиняется: в каталоге живут и голые id (`claude-opus-4-8`, `GPT-5.5`), и префиксные
(`ORR/Gemini-3.1-Pro`), поэтому склейка `$"{provider}/{slug}"` не даёт существующий `model_id` —
именно так страница детали и отдавала 404 на **каждую** карточку. Контракт зафиксирован в
[`ModelDetailRoute`](Services/Catalog/ModelDetailRoute.cs), и все четыре места (каталог `/models`,
`/providers/{id}`, `sitemap.xml`, сама `ModelDetails`) обязаны ходить через него, а не строить путь
руками:

- **Канонический URL** — `{provider}` = `ModelInfo.ProviderId` (стабильный lowercase-id провайдера,
  не отображаемое имя), `{slug}` = часть id после последнего слэша. Фолбэки сегмента провайдера:
  `ProviderId` → префикс id с единственным слэшем → отображаемое имя; если нет ничего, модель
  не адресуема и ссылка не рендерится (`TryBuildPath` → `null`).
- **Резолв** — сперва `GetModelAsync(slug)` (у большинства моделей id и есть слаг), при промахе —
  скан `ListPublicModelsAsync` через `Matches`. **`GetModelAsync` отдаёт и выключенные модели**
  (в отличие от `ListPublicModelsAsync`), поэтому быстрый путь обязан отклонять `Enabled=false`:
  выключенная модель не публична и по любому варианту URL (канонический, legacy-сегмент
  провайдера, полный id в слаге, чужой провайдер) отдаёт 404 без canonical-редиректа.
  Только каталог знает, какому полному id соответствует пара provider+slug: обратно из URL
  префикс не восстановить.
- **Старые формы 301-редиректятся на канонический URL, а не 404-ят**: отображаемое имя провайдера
  в сегменте (`/models/Antropic/…`), префикс id вместо провайдера (`/models/ORR/…`, так строил
  первый sitemap), полный id в слаге (в т.ч. `%2F`), чужой провайдер при верном слаге.
  Проверка каноничности — `IsCanonical`, ordinal, поэтому отличие в регистре тоже редирект.
- Один слаг = одна модель. Если в каталоге появятся `X` и `ORR/X` одного провайдера, второй
  окажется недостижим (шадоуится первым) — это ограничение контракта, а не баг резолва.
- **Sitemap не строит URL моделей сам** — иначе он снова начнёт публиковать ссылки, с которых
  страница редиректит (или которые 404-ят).

### Флагманская витрина на главной

`Pages/Index` параллельно с провайдерами и промо загружает `ListPublicModelsAsync`, поэтому на
витрину по определению попадают только активные модели. Затем оставляет только `IsFlagship` с
полным набором трёх ручных цен OpenRouter, сортирует `Priority DESC, Id` и строит ссылку через
`ModelDetailRoute` (фолбэк `/models`). Ошибка Billing или пустая выборка скрывает секцию целиком и
не ломает лендинг. Цены представлены семантической таблицей с колонками «Тип операции» и «Цена»:
в каждой ценовой ячейке сначала наша нефритовая цена, рядом — серая цена OpenRouter с красным
зачёркиванием. Источник каждой цены указан в локализованном `title`, отдельного заголовка OpenRouter нет.
Формат обеих — invariant `$0.######` за 1 млн токенов. Длинные цены могут переноситься внутри ячейки,
но не обрезаются. Карточка целиком остаётся ссылкой; нижней декоративной стрелки нет.
Бейджа «Флагман» внутри карточки нет. Справа от названия — один крупный зелёный процент:
максимальная скидка среди входа, выхода и кеша, рассчитанная как
`(OpenRouter - наша цена) / OpenRouter * 100` и округлённая до целого (`MidpointRounding.AwayFromZero`).
Нулевые/отрицательные reference-цены, отрицательные наши цены и строки без экономии не участвуют
в расчёте. Если максимум после округления равен нулю, процент не рендерится. Tooltip поясняет
расчёт и ручной источник reference-цен; процент не является скидкой для произвольного профиля потребления.

Витрина рендерит один семантический цикл моделей. Для бесшовной зацикленной ленты JS добавляет только
визуальные клоны: каждый клон обязан иметь `aria-hidden="true"`, а его ссылка — `tabindex="-1"`, чтобы модель не
дублировалась в accessibility tree. **Одного `tabindex="-1"` недостаточно:** клик мышью и вызов `focus()` всё ещё
могут сфокусировать скрытую ссылку. Делегированные `pointerdown`/`mousedown` предотвращают только установку
фокуса на клоне, передавая его оригиналу с `preventScroll`; `focusin` страхует программный фокус и восстановление
браузером. Клон сопоставляется с оригиналом по `data-flagship-original-index`, а не `href` (фолбэк `/models` может
повторяться). Это относится и к отдельным копиям карточек, и к ссылкам внутри клонированного цикла. Native
click/auxclick остаются на исходном `href`, включая Ctrl/средний клик и touch; `inert` на кликабельные клоны
не ставится, поскольку отключил бы переходы. Автопрокрутка со скоростью около 20 px/s работает только пока курсор не
находится над видимым `.flagship-cycle`; пустые края viewport паузу не включают. Hover любого цикла немедленно
останавливает и autoplay, и программную инерцию. Drag мышью или touch-свайп продолжается инерцией с
экспоненциальным затуханием, после её остановки autoplay ждёт ещё 800 ms; новый drag сразу отменяет текущую
инерцию. Горизонтальный wheel/trackpad остаётся нативным, а каждое событие `wheel` откладывает autoplay на 800 ms.
Клик без фактического drag открывает страницу модели, после drag случайный переход блокируется. Стрелок, точек
и собственного keyboard-управления нет. При `prefers-reduced-motion: reduce` отключены autoplay и программная
инерция, но ручная прокрутка остаётся доступной.

**Дробный сдвиг между кадрами нельзя терять.** При скорости 20 px/s один кадр даёт меньше пикселя:
прямое `scrollLeft += speed * elapsed` в Chromium округляется обратно, и лента стоит. `moveBy` сохраняет
в `scrollRemainder` разницу между запрошенным и реально установленным `scrollLeft` для следующего кадра;
это общий путь autoplay и инерции. База каждого сдвига — текущий DOM scrollLeft, чтобы не отменять ручной
скролл. Остаток сбрасывается при rebuild и отмене взаимодействия; scroll-события от самой анимации его
не сбрасывают. Фокус карточки не ставит autoplay на паузу — этим управляет именно hover цикла.

В `/admin/models` группа `OpenRouter reference prices ($/1M)` содержит Input/Output/Cache.
Флагман нельзя сохранить без любого из трёх значений (`0` допустим); тот же инвариант повторён в
BillingService для остальных gRPC-клиентов. Эти значения ручные: синхронизация каталога и
reasoning-enrichment не должны их перезаписывать.

**Detail-страницы каталога отдают настоящий 404, а не soft-404.** `/tools/{id}` и `/providers/{id}`
при отсутствующей или недоступной сущности (в т.ч. черновик tool — публичный `GetTool` возвращает
`null` для `!IsPublished`) выставляют `Response.StatusCode = 404` и рендерят штатный HTML-блок
«не найдено»; страницы пользовательской 404 не имеют, глобального `UseStatusCodePages` нет —
поэтому голый `NotFound()` не используется. Исключение — `ModelDetails`: несуществующая или
выключенная (`Enabled=false`) модель отдаёт пустой `NotFound()` (страница построена на `IActionResult`,
ей нужен ещё и 301 на канонический URL). SEO-следствие: несуществующие URL каталога
индексируются не должны, при необходимости — снять в Search Console.

## Локали и URL (SEO-024)

Публичный сайт **адресует локали путём**: русский под префиксом (`/ru/models`), английский под
префиксом (`/en/models`). Контракт целиком — в
[`Services/Localization/LocaleUrl.cs`](Services/Localization/LocaleUrl.cs); всё, что печатает
публичный URL (canonical, hreflang, sitemap, переключатель языка, tag helper ссылок), обязано
ходить через него, а не склеивать пути руками.

Как это работает и почему так:

- **Префикс переезжает в `PathBase`** ([`LocalePrefixMiddleware`](Services/Localization/LocalePrefixMiddleware.cs)).
  Это ключевое решение: маршруты страниц, `ModelDetailRoute` и подсветка навигации продолжают
  работать с голым путём и про локали ничего не знают, а `UrlHelper`, `LinkGenerator` и
  тильда-пути (`~/app.css`) сами возвращают префикс на место. Ни один `@page` не менялся.
- **`app.UseRouting()` вызван явно и должен таким остаться.** Без явного вызова `WebApplication`
  вставляет свой `UseRouting` в самое начало конвейера — раньше `UseLocalePrefix` — и маршрутизация
  пытается сопоставить ещё не срезанный `/en/models` (или `/ru/models`) с голыми маршрутами: 404 на всём
  дереве. Симптом ровно такой и был при первом прогоне тестов.
- **`UseLocalePrefix` идёт до `UseStaticFiles`** — тильда-ссылки на ассеты приходят уже
  префиксованными (`/en/app.css`, `/ru/app.css`), и без этого статика под `/en` и `/ru` отдавала бы 404.
- **Цепочка культур: `RouteCultureProvider` → `CookieRequestCultureProvider`.**
  URL главнее cookie: пришедший из выдачи на `/en/models` обязан увидеть английский, а на `/ru/models` — русский,
  что бы ни лежало в cookie с прошлого визита. `AcceptLanguageHeaderRequestCultureProvider`
  **удалён намеренно** — с ним один URL отдавал два языка по заголовку, что противоречит
  собственным canonical и hreflang этой страницы. Не возвращать.
- **Приватные разделы (`/workspace`, `/admin`, авторизация) префикса не имеют** и остаются
  cookie-driven: индексируемого URL у них нет, префиксовать нечего.
- **Ссылки в разметке — сырые `href="/..."`, `asp-page` в проекте не используется.** Литеральный
  путь — единственный вид URL, который ASP.NET Core сам `PathBase`'ом не переписывает, поэтому
  ссылки чинит [`LocalePathTagHelper`](TagHelpers/LocalePathTagHelper.cs) (зарегистрирован в
  `Pages/_ViewImports.cshtml`). Он смотрит на `PathBase`, а не на культуру, — ссылки остаются
  в том контуре, где посетитель уже находится. Новые ссылки локализуются автоматически;
  помнить об этом при их добавлении не нужно.
- **`/docs` из контура исключён.** VitePress держит своё двуязычное дерево внутри собственной базы
  (`/docs/` и `/docs/en/`), поэтому `/en/docs*` отдаёт 301 на `/docs/en*`, а `/ru/docs*` — на `/docs/*`, в sitemap `/docs/`
  идёт одной нелокализованной записью, и hreflang на нём layout не печатает — их ставит сам
  VitePress. Иначе кластер документации разъехался бы по двум URL.
- **`x-default` → английский, не русский.** Это версия для тех, чей язык не совпал ни с одной
  нашей; за пределами русскоязычного рынка английский — заведомо лучшая посадка.
- **Дубли и голые пути схлопываются 301-редиректом**: голый `/models` → `/ru/models`, `/` → `/ru`, `/ru/` → `/ru`,
  `/en/` → `/en`, `/EN/...` → `/en/...`, `/RU/...` → `/ru/...`. Редирект канонического нормализатора **обязан** нести `PathBase` — без него любой
  неаккуратный URL молча терял бы префикс.
- Правило зеркальности то же, что у документации: набор альтернатив в hreflang и в sitemap
  обязан быть взаимным и self-referencing на каждой странице кластера. Несимметричный набор
  поисковики отбрасывают целиком, поэтому оба места генерируются из одного `LocaleUrl`.

Что осталось за рамками задачи: английский контент — это перевод русских текстов под русский
спрос. Ранжироваться на новых рынках он сам по себе не будет, для этого нужны отдельные
англоязычные посадочные под свою семантику (переразметка SEO-010/011).

## SEO-метаданные в layout ([_Layout.cshtml](Pages/Shared/_Layout.cshtml))

Общий механизм SEO-метаданных живёт в `_Layout.cshtml` и применяется ко всем страницам
(в т.ч. `_CatalogLayout`/`_WorkspaceLayout`/`_AdminLayout` — они рендерятся внутри общего layout):

- **Self-referencing canonical, отдельный на каждую локаль** — `ViewData["CanonicalUrl"]`, если
  задан; иначе `SiteBaseUrlResolver` base + `Request.PathBase` + `Request.Path` **без query**
  (`/tools?category=x` → `/tools`, UTM не попадают). `PathBase` здесь обязателен: `/en/models`
  канонизируется на себя, а не на `/models` — иначе английское дерево объявлено дублем и
  вылетает из индекса сразу после обхода. Рендерится только на индексируемых страницах (не на noindex).
- **`hreflang` ru/en/x-default** — взаимный self-referencing набор из `LocaleUrl.Alternates`,
  на индексируемых страницах кроме `/docs`. Подробности и причины — в разделе «Локали и URL».
  **`SiteBaseUrlResolver` — только для crawler-метаданных** (canonical, `og:url`, `og:image`,
  `twitter:image`, `<loc>` sitemap): резолвит `PublicSiteBaseUrl` (прод: `https://rawrter.com`)
  с фолбэком на request origin и **никогда не читает `PublicApiBaseUrl`/админскую настройку** —
  иначе в canonical/og/sitemap утёк бы api-поддомен. API-примеры (`base_url` в `_IntegrationExamples`,
  страницы `/docs`) по-прежнему берут адрес из `ApiBaseUrlResolver`.
- **`meta robots="noindex,follow"`** — на приватных/служебных префиксах
  (`/login`, `/signup`, `/forgot-password`, `/reset-password`, `/verify-email`, `/invite/`,
  `/workspace`, `/admin`, `/pay/`, `/error`, `/webhook/`, `/internal/`, `/health`, `/metrics`,
  `/.well-known`) и при `Response.StatusCode >= 400` (страницы каталога с 404 получают noindex,
  canonical и `og:url` при этом не выводятся).
- **`ViewData["NoIndex"] = true`** — точечный отказ от индексации для страницы, которая
  отрезолвилась, но показывать ей нечего. Единственный потребитель — `ProviderDetails` у провайдера
  с нулём включённых моделей: `SitemapEndpoint` такие страницы и так не публикует, а без noindex
  сайт слал бы два противоположных сигнала (в sitemap нет, внутренняя ссылка с `/providers` есть).
- **`meta description`** — `ViewData["MetaDescription"]` (string или IHtmlContent), иначе
  брендовый дефолт `Seo_DefaultDescription` из `_Layout.{ru,en}.resx`. ⚠️ Ключи SEO-дефолта кладутся
  в ресурсы **вьюхи layout**, а не в `SharedResource` — `IViewLocalizer` в layout резолвит ключи
  через `Resources/Pages/Shared/_Layout.*.resx`.
- **Per-page description** — публичные страницы (`/`, `/models`, `/providers`, `/tools`, `/docs`,
  `/support`, `/legal/*`, `/login`, `/signup`) ставят `ViewData["MetaDescription"] = Localizer["MetaDescription"]`
  из своего per-page `{ru,en}.resx`. Detail-страницы строят описание из данных сущности формат-строкой:
  `ModelDetails` — `Localizer["MetaDescription", DisplayName, ProviderTitle, InputPrice, OutputPrice,
  ContextDisplay, PublicModelId]`; `ProviderDetails` — по имени провайдера; `ToolDetails` — по имени и
  tagline (если tagline пуст — фолбэк-ключ `MetaDescriptionNoTagline`). `/login` и `/signup` noindex,
  но описания им тоже задаются. Юридические страницы получили собственные
  `Resources/Pages/Legal/{Privacy,Offer}.{ru,en}.resx` с `Footer_Privacy`/`Footer_Offer`
  (раньше title резолвился как сырой ключ) и `MetaDescription`.
- **Open Graph + Twitter Card** — `og:site_name`, `og:type=website`, `og:title`,
  `og:description`, `og:url` (= canonical), `og:image` и `twitter:card/title/description/image`;
  `og:image`/`twitter:image` = `{baseUrl}/og-image.png` (`wwwroot/og-image.png`, 1200×630 —
  сгенерированный брендовый баннер, правки картинки — через генерацию PNG, не текстом).
- **JSON-LD** — [`Services/Seo/StructuredData.cs`](Services/Seo/StructuredData.cs). Layout сам
  выводит `Organization` + `WebSite`, страницы добавляют свои блоки через
  `ViewData["StructuredData"]` (`IEnumerable<string>` с готовым JSON). Выводится **только на
  индексируемых** страницах. `ModelDetails` — `Product` + `Offer` (цены за токены как
  `UnitPriceSpecification` на 1M), `ModelDetails`/`ProviderDetails` — `BreadcrumbList`.
  Абсолютные URL берутся из **`SiteBaseUrlResolver`**, не из `ApiBaseUrlResolver`: иначе
  структурированные данные разъедутся с canonical и утащат в индекс api-поддомен. Сериализация —
  `System.Text.Json` дефолтным энкодером, он экранирует `<`, `>`, `&`, поэтому недоверенный текст
  каталога внутри `<script type="application/ld+json">` безопасен. CSP не трогали: `script-src`
  уже содержит `'unsafe-inline'`.
- Кириллица в `content` атрибутов кодируется Razor в числовые сущности `&#x...;` — это норм
  (браузер декодирует); при проверках рендера в тестах декодируй `WebUtility.HtmlDecode`.
- **`Context` в Razor Pages не существует** — это свойство layout'ов (`RazorPage`), страницы
  наследуются от `RazorPages.Page`. В `.cshtml` страницы бери запрос через `Model.Request`.

## Перелинковка каталога — обязательное условие индексации

Таблицы каталога кликаются по строке (`onclick="location.href=..."` на `<tr>`), но **поисковик
onclick ссылкой не считает**. Пока имена моделей не были обёрнуты в `<a href>`, все detail-страницы
моделей были сиротами: ни одной входящей ссылки, только sitemap. Инварианты:

- В `Models.cshtml` и `ProviderDetails.cshtml` имя модели — настоящий `<a href>`, путь строит
  **только** `ModelDetailRoute.TryBuildPath`. В `Models.cshtml` провайдер в строке — ссылка на
  `/providers/{ProviderId}`.
- `TryBuildPath` может вернуть `null` (модель не адресуема) — тогда рендерится обычный текст, а
  `onclick`/`tabindex`/`role` **не выводятся вовсе**: Razor опускает атрибут, если его значение
  целиком `null`, иначе получался бы `location.href=''`.
- `ModelDetails` тянет соседние модели того же провайдера (`RelatedModels`, максимум 8, сортировка
  по `Priority`) и рендерит блок ссылок — **единственный** исходящий путь со страницы модели
  в остальной каталог. Ошибка загрузки просто убирает блок, страница живёт.

## Веб-аналитика (Yandex Metrika / GA4) в layout

После `UseAuthentication` работает `YandexMetrikaIdentityMiddleware`: только для
аутентифицированного пользователя с `orr_consent=1` он валидирует числовой `_ym_uid` и сохраняет
его через `IYandexMetrikaIdentityStore`; ошибки analytics-БД не ломают запрос. Запись кэшируется
на час, ClientID не логируется. `Analytics:YandexTopUpCompletedClientEnabled` управляет только
браузерным `ym(..., 'topup_completed')`: событие GA4 при выключенном флаге сохраняется.

Внешние счётчики живут в `_Layout.cshtml` и включаются по секции `Analytics`
([`AnalyticsOptions`](Services/Analytics/AnalyticsOptions.cs), env `Analytics__*`):

- **gated по пустым ID**: пустой `GoogleTagId`/`YandexCounterId` → соответствующий сниппет не
  рендерится вообще (dev и тесты остаются чистыми). Теги в `<head>` после OG-блока.
- **CSP расширяется условно** (`Program.cs`, блок security headers): хосты GA добавляются только
  при `GoogleTagId`, хосты Метрики — только при `YandexCounterId`. Без аналитики политика остаётся
  прежней — не «расширять навсегда».
- **GA4 — это не только `www.google-analytics.com`.** В `script-src` идёт `googletagmanager.com`,
  в `img-src` — `www.google-analytics.com`, а в `connect-src` — `googletagmanager.com`,
  **wildcard `*.google-analytics.com`** и **отдельно голый `analytics.google.com`**. Wildcard
  нужен ради региональных collect-endpoint'ов GA4 (`region1..N.google-analytics.com`; какой
  `regionN` выберет gtag.js, определяют настройки свойства/consent, а не IP посетителя), а голый
  родительский домен пишется отдельной записью — **CSP-wildcard матчит только поддомены**.
- **Метрика — это не один `mc.yandex.ru`.** Тег грузится с `mc.yandex.ru`, но дальше сам ходит
  на `mc.yandex.com` (пиксель `sync_cookie_image_check` → `img-src`, транспорт
  `wss://mc.yandex.com/solid.ws` → `connect-src`) и на `mc.webvisor.org`/`mc.webvisor.com`
  (вебвизор); `yastatic.net` отдаёт ассеты вебвизора/кликмапы. Все они перечислены в
  `yandexMetrikaHosts` в `Program.cs` и уходят сразу в `script-src`/`img-src`/`connect-src`.
  **`wss:` пишется отдельной записью** (`yandexMetrikaWssHosts`, только `connect-src`): браузер
  не считает `https://host` покрывающим `wss://host`, и без неё в консоли висит
  «Connecting to 'wss://mc.yandex.com/solid.ws' violates … connect-src».
- **Баннер согласия гейтится по любому счётчику, не только по GA.** Условие в `_Layout` —
  `googleTagId || yandexCounterId`, а `gtag('consent','update',…)` внутри его обработчика обёрнут
  в проверку `googleTagId`. Раньше и то и другое зависело только от GA: при работе одной Метрикой
  баннер не показывался вовсе, `rwt_consent` никогда не выставлялся, и вебвизор с кликмапой
  оставались выключены навсегда. Не «упрощать» обратно.
- **`ecommerce:"dataLayer"` в init убран** — в `dataLayer` никто не пушил, а сама переменная
  существует только внутри GA4-блока. Ценность цели едет параметрами `reachGoal`.
- **Прод-значения продублированы** в `appsettings.json` и `deploy/compose/compose.prod.yml`
  (`Analytics__*`) — это не секреты, они и так уходят в публичный HTML. **В
  `appsettings.Development.json` секция намеренно пустая**: без неё любой локальный `dotnet run`
  льёт хиты и достижения целей в боевой счётчик. Полный runbook подключения —
  `docs/seo/webmasters-analytics-runbook.md`.

### Цели (`Services/Analytics/`)

**Единственный источник истины имён — [`AnalyticsGoals`](Services/Analytics/AnalyticsGoals.cs)**
(константы + `All` + `Macro`). Инлайн-строк имён в коде быть не должно: счётчик матчит имя
буквально, опечатку не поймает ни компилятор, ни отчёт. Раннбук — производное зеркало реестра.
Не путать с `BuildingBlocks/Analytics/AnalyticsEvents` — то внутренний конвейер `analytics.events`,
имена и формы у них разные намеренно.

- **Серверные цели** — `PageModelBase.TrackGoal(...)` / `TrackGoals(...)`, накапливаются
  **списком** в `ViewData[AnalyticsGoal.ViewDataKey]`. Именно накопление, а не одно поле:
  раньше `email_verified` и `api_key_created` стояли под `else if` и были взаимоисключающими.
- **Перенос через редирект** — [`AnalyticsTempData`](Services/Analytics/AnalyticsTempData.cs)
  (`Enqueue`/`Dequeue`, `SetPendingTopUp`/`TakePendingTopUp`). Хранит **строку с JSON**:
  `CookieTempDataProvider` умеет только примитивы и падает на сложном объекте. `Dequeue`/`Take*`
  после чтения ещё и `Remove` — чтение через индексатор снимает ключ для следующего запроса,
  `Remove` для текущего.
- **Ошибочные ветки POST не должны звать GET-хендлер.** В `ApiKeys` загрузка данных вынесена
  в `LoadAsync()`; проход через `OnGetAsync` съедал pending-цель и засчитывал конверсию на
  странице с ошибкой валидации.
- **`topup_completed` — с ценностью.** `OnPostTopUpAsync` кладёт `ProviderAmount`/`ProviderCurrency`
  (реальную сумму списания, не набранную в форме), возврат на `?topup=success` забирает её,
  ставит цель и **редиректит на чистый URL** — это и есть дедупликация по F5. Если cookie не
  доехала, цель ставится **без** суммы: платёж состоялся, терять конверсию нельзя. Admin-only
  чекаут Yandex Pay всегда идёт по этой ветке — это не баг.
- **OAuth-регистрация закрывает `signup` + `email_verified` одним рендером** из
  `ExternalCallback`, по новому полю `LoginResponse.is_new_user` (`auth.proto`, номер 6).
  У внешнего провайдера нет отдельного шага ввода кода (провайдер гарантирует подлинность email),
  поэтому при создании нового аккаунта сразу начисляется стартовый промо-баланс (`GrantStartBalanceAsync`),
  а в аналитику уходят события `signup` и `email_verified`. Линковка провайдера к существующему
  аккаунту новой регистрацией не считается.
- **Клиентские микро-цели — атрибут `data-goal="<имя>"`**, один делегированный обработчик
  в `_Layout`. Он **обязан быть в capture-фазе**: `copyModelId` вызывает `stopPropagation()`,
  и слушатель на всплытии не увидит кликов по кнопкам копирования — самых ценных здесь целей.
  Дедуп в пределах страницы — `dataset.goalFired`.
- **Уводящие ссылки намеренно не задерживаются `preventDefault`** (сломало бы ctrl/средний клик
  и добавило задержку каждому CTA). Клик в первые ~200 мс, пока `tag.js` не приехал, теряется —
  осознанный размен, ни одна **макро**-цель на клик не завязана.
- **Рендер — JSON-остров + статический раннер**: `<script type="application/json"
  id="orr-analytics-goals">` c payload'ом (`AnalyticsGoalScript.BuildPayloadJson`) и скрипт,
  в котором нет ни одного серверного значения. Разведение форматов (`value`/`currency` у GA4 vs
  `order_price`/`currency` у Метрики) живёт **только** в раннере — page model называет сумму один
  раз. Сериализация — `System.Text.Json` дефолтным энкодером (экранирует `<`, `>`, `&`, из
  `<script>` не выйти) и инвариантным `decimal` (под `ru-RU` склейка строк дала бы `1500,50`
  и синтаксическую ошибку JS).
- **`setUserID` — только псевдоним** ([`AnalyticsUserIdProvider`](Services/Analytics/AnalyticsUserIdProvider.cs)),
  только для авторизованных и только при `hasConsent`. Резолвить `UserPseudonymizer` из layout
  напрямую **нельзя** — его фабрика бросает при пустом `ProductAnalytics:IdentitySalt`, а он пуст
  в dev и тестах, так что упали бы все страницы; обёртка возвращает `null`. **Ротация соли рвёт
  связь с уже накопленными профилями** в Метрике и GA4.

## Платежи ([Services/Payments](Services/Payments))

Границы ответственности жёсткие (см. корневой CLAUDE.md), в коде это выглядит так:

- **Страницы вызывают только [`PaymentCheckoutService`](Services/Payments/PaymentCheckoutService.cs)**,
  никогда `BillingProvider.CreatePayment` / `AttachProviderRef` напрямую. Флоу: Billing создаёт строку
  и `payment_id` (= `order_id`, считает `credited_usd` по своей FX-котировке) → провайдер отдаёт свой id
  и pay URL → `AttachProviderRef` атомарно привязывает id/URL/expiry.
- **Кросс-курсовая конверсия — по котировкам Billing** (`GetFxQuoteAsync`), а не по CBR-снапшоту
  WebApp: если провайдер пинит `SettlementCurrency` (Rollypay = RUB), Billing позже сверяет
  подтверждённую провайдером сумму со своей записью, и расхождение курсов даст аномалию
  `payment_amount_mismatch` вместо зачисления.
- `Payments:MinTopUpUsd`/`MaxTopUpUsd` — **только UI-подсказка**, авторитетная проверка в Billing.
- Первый топап с бонусом: `PlatformSettingKeys.PromotionsFirstTopUp*` из Billing +
  `HasUserHadPaidTopUpAsync`; ошибка чтения настройки просто отключает бонус.
- **Реестр провайдеров** `PaymentProviderRegistry` + `IPaymentProvider`: `MockPaymentProvider`
  регистрируется **только в Development**, `RollypayPaymentProvider` — всегда, но активен лишь при
  `Payments:ActiveProvider="rollypay"`, `YandexPayPaymentProvider` — всегда, но используется
  только через admin-only эндпоинт чекаута (не зависит от `ActiveProvider`). Пустой `ActiveProvider`
  просто выключает публичные платежи.
- **[`PaymentStartupGuard`](Services/Payments/PaymentStartupGuard.cs)** вне Development падает при:
  `ActiveProvider="mock"`, неизвестном провайдере и **`Payments:Rollypay:TestMode=true`**
  (тестовый платёж денег не двигает, но Billing зачисляет реальные USD). Не ослаблять.
- **Вебхук** `POST /webhook/{provider}`: анонимный, политика rate-limit `payment-webhook`
  (per-IP fixed window 60/мин), тело ≤ 64 KB (`LimitedStream` работает и без `Content-Length`),
  **verify-then-parse по сырому телу** (`RollypayWebhookVerifier`:
  `HMAC-SHA256(secret, "{X-Timestamp}.{raw_body}")` в `X-Signature`) → 401 при провале
  подписи, 400 при неразбираемом теле, 200 `ok`/`ignored`, 422 при отказе Billing.
  Незаконфигуренный `SigningSecret` → все вебхуки 401 (fail safe), пустой `ApiKey` → исходящие
  вызовы бросают.
- **Robokassa** (`Services/Payments/Robokassa/`, Name=robokassa, SettlementCurrency=RUB) — платёжная ссылка,
  подписываемая `Password1` по формуле `MerchantLogin:OutSum:InvId:Receipt:Password1:Shp_order={orderId}`. Кастомный
  параметр `Shp_order` несёт billing payment ID. Поддерживает выбор способа оплаты через `PaymentMethodHint`
  (передаётся в `IncCurrLabel`, например `SBP` для моментального открытия QR-кода СБП). Уведомление об оплате
  приходит на `ResultURL` (`/webhook/robokassa`) как `application/x-www-form-urlencoded` POST, верифицируется через
  `MD5(OutSum:InvId:Password2:Shp_order=...)`, в ответ отправляется plain text `OK{InvId}`. Также сохранена обратная
  совместимость с уведомлениями ResultUrl2 (JWS RS256 с зашитым сертификатом Robokassa).
  **Пока админская**: на `/workspace/credits` кнопки «Иностранные карты (admin)» (handler `TopUpRobokassa`) и
  «СБП Robokassa (admin)» (handler `TopUpRobokassaSbp`), обе с проверкой роли `IsAdmin` в разметке и хендлере, создают платёж
  с `providerName="robokassa"`, не трогая `ActiveProvider`. Вебхук `/webhook/robokassa` работает всегда.
- **Yandex Pay (sandbox)** — альтернативный платёжный провайдер (только карта, только sandbox,
  только для админов). Состав: `YandexPayPaymentProvider` (IPaymentProvider, Name=yandexpay,
  SettlementCurrency=RUB), `YandexPayClient` (HTTP к Merchant API, sandbox URL,
  `Authorization: Api-Key {merchantId}`), `YandexPayJwkProvider` (кеш JWK-ключей из
  `https://sandbox.pay.yandex.ru/api/jwks`), `YandexPayWebhookVerifier` (ES256 JWT
  верификация + `merchantId` валидация + подтягивание суммы из API для `CAPTURED`).
  Эндпоинты: `POST /workspace/credits/yandexpay/checkout` (admin-only, JSON),
  `POST /v1/webhook` (JWT ES256, анонимный). Включается через `Payments:YandexPay:Enabled=true`
  + `Payments:YandexPay:MerchantId`. Sandbox merchantId = API key. Секреты — только env/secret.
  `_WorkspaceLayout` не поддерживает `@section Scripts` — скрипт Yandex Pay инлайнов.
  Механика — **платёжная ссылка без Web SDK**: SDK не подключён и не нужен, кнопка своя, с
  официальным лого (`wwwroot/icons/yandex-pay.png`, стиль `.btn-yapay` — белая плашка, потому что
  бренд-лого тёмное на прозрачном). Записи `pay.yandex.ru` в `script-src`/`frame-src`/`connect-src`
  сейчас ни на что не влияют — оплата это обычный top-level редирект на `paymentUrl`; они
  понадобятся, только если появится SDK или бейджи (тогда же придётся добавить `img-src`).
- **Ответ Yandex Pay вебхука — свой контракт, не общий с Rollypay.** Успех — 200
  `{"status":"success"}`, отказ — не-200 с `reasonCode` из закрытого списка Яндекса
  (`UNAUTHORIZED`, `ORDER_NOT_FOUND`, `ORDER_AMOUNT_MISMATCH`, `CONFLICT`); маппинг
  Billing-кодов — `YandexPayWebhookEndpoint.ToReasonCode`. **`RejectedPermanent` намеренно
  отдаёт 200**: Яндекс читает любой не-2xx как «повторить» и долбит 24 часа с backoff, а вердикт
  Billing окончателен — причина уезжает в `LogError`, в теле ack'а поля под неё нет.
  `MapNotification` обязан совпадать с `YandexPayPaymentProvider.MapStatus`: статус, разобранный
  там, но не здесь, ждёт целый цикл реконсиляции (`VOIDED`, `PARTIALLY_REFUNDED` — как раз этот
  случай).
- **`PaymentReconciliationWorker`** добирает статусы: раз в `Reconciliation:Interval` берёт
  `Created`-платежи старше `OlderThanMinutes` через Billing (`SKIP LOCKED` + лиза), спрашивает
  провайдера и **прогоняет ответ через тот же `PaymentWebhookProcessor`**, замапив статус
  в webhook-подобное событие (succeeded/expired/…). Отдельного RPC на release лизы нет — успешный
  переход состояния в Billing её снимает; иначе лиза истекает сама.

## Валюта отображения ([Services/Currency](Services/Currency))

Секция `ExchangeRates` (`Source`, `RefreshHourMsk`, `MarkupPercent`, `Fallback.RubPerUsd/RubPerEur`).
`CbrRateRefresher` раз в сутки обновляет `CbrRateSnapshot`, `CurrencyFormatter` печатает баланс
в RUB/USD/EUR. **Это слой только отображения**: реальные деньги, зачисления и суммы чекаута считает
BillingService своей котировкой.

## Email ([Email/](Email))

- `AddEmailInfrastructure`: `EmailSettings` (секция `Email`), singleton-очередь
  `EmailDispatchQueue`/`IEmailDispatchQueue` + `EmailDispatchWorker`, `EmailBroadcastService`.
- **Транспорт по `Email:Transport`**: `brevoApi` → [`BrevoApiEmailSender`](Email/BrevoApiEmailSender.cs)
  (HTTPS `api.brevo.com`, ключ в `Email:BrevoApiKey`), иначе (дефолт `smtp`) MailKit
  [`SmtpEmailSender`](Email/SmtpEmailSender.cs). **Креды SMTP умышленно не в `EmailSettings`** —
  `SmtpUsername`/`SmtpPassword` читаются из секретов/env, чтобы не утечь в лог сериализацией опций.
  На прод-хосте исходящий SMTP закрыт → там обязателен `Transport=brevoApi`.
- Воркер дренит очередь последовательно: до **3 попыток** с backoff 1с/2с/4с, на финальном провале
  сообщение **отбрасывается** (log error), после каждого — пауза `EmailSettings.BatchDelayMs`
  (дефолт 1000мс ≈ 1 msg/s). Без настроенного транспорта коды верификации/инвайты не уходят.
- Через ту же очередь идут: письма верификации/инвайтов/сброса пароля (`EmailTemplates`),
  рассылка из `/admin/broadcast`, форма `/support` (Reply-To = отправитель, тикеты нигде не хранятся)
  и алерты Grafana.

## Канал Telegram-бота поддержки, регистраций, платежей и пополнений (BOT-001, BOT-003)

Принятое обращение `/support`, успешная регистрация пользователя (`/verify-email` и `is_new_user` при OAuth — с проверкой мультиаккаунтинга через `IYandexMetrikaIdentityStore.FindRelatedUserIdsAsync` и передачей связанных аккаунтов с их балансами), создание платежа (`payment_created` в `PaymentCheckoutService`) и подтверждённое пополнение баланса (`topup_completed` в `PaymentWebhookProcessor`) уходят в отдельный TypeScript-сервис бота (`tg_bot`) по закрытому HTTP API. Путь: `SupportModel` / `VerifyEmailModel` / `ExternalCallbackModel` / `PaymentCheckoutService` / `PaymentWebhookProcessor` → `ISupportBotNotifier.Notify*` → ограниченная in-memory очередь (`SupportBotEventQueue`, 500, переполнение — drop с warning) → `SupportBotEventWorker` → `POST <Support:Bot:Endpoint>` (для тикетов), `/v1/events/registration` (для регистраций), `/v1/events/payment-created` (для создания платежей) или `/v1/events/topup` (для пополнений) с `Authorization: Bearer <Support:Bot:AuthToken>`.

- **Эндпоинт утренней сводки:** `GET /internal/bot/daily-summary` (гейт `BotEndpointAuth` с `Support:Bot:AuthToken`) — отдаёт JSON со статистикой за 24 часа (новые регистрации, число и суммы пополнений в RUB и USD, количество уникальных пользователей из `analytics.events`, количество пользователей API из `billing.usage_records`) для утреннего дайджеста в 10:00 UTC+3.
- **Bot-эндпоинты нод и квот ([BotNodesEndpoint.cs](Api/BotNodesEndpoint.cs)):** `GET /internal/bot/nodes` возвращает `{"nodes":[{"nodeId","name","status"}]}` по `ControlPlaneProvider.ListRouterNodesAsync`; `GET /internal/bot/nodes/{nodeId}/provider-quotas` — `{"nodeId","nodeName","apiError","providers":[{"connectionId","provider","name","isActive","quotaSupported","error","quotas":[{"label","remainingPercentage","resetAt","unlimited"}]}]}`. Поля проецируются вручную: `controlToken`, `endpointUrl`, ключи интеграции и прочие детали `RouterNodeInfo`/`RouterNodeDetails` в JSON не попадают. Квоты разбираются из `UsageJson.quotas` (объект; имя свойства → `label`, значения `remainingPercentage`, `resetAt`, `unlimited`); пустой/невалидный `UsageJson` или отсутствие `quotas` дают пустой список с warning, а не ошибку эндпоинта.
- **Авторизация и ошибки bot-эндпоинтов:** общий гейт `BotEndpointAuth` использует `Support:Bot:AuthToken`: токен не задан → `503 {"error":"service_unavailable"}`, неверный/отсутствующий → `401 {"error":"unauthorized"}`; принимается `Authorization: Bearer <token>` или `X-Bot-Token`, сравнение constant-time. Для `/internal/bot/nodes*`: `503 {"error":"control_plane_unavailable"}` при gRPC `Unavailable`/`DeadlineExceeded`, `502 {"error":"control_plane_error"}` при прочих ошибках ControlPlane, `404 {"error":"node_not_found"}` для неизвестной ноды (`validation_failed` из `GetRouterNodeDetails`, `ControlPlaneProviderException`). Ошибки отдаются JSON, не HTML.
- **Каналы независимы и best-effort.** Нотификатор никогда не бросает и не делает I/O: бот не может сломать форму, платёж или email-путь. Повторная отправка email или повтор зачисления из-за ошибки бота невозможны. Очередь в памяти: при рестарте недоставленные события теряются.
- **Стабильный `id`** генерируется один раз на событие (`Guid N` или `topup-{paymentId}`), переиспользуется во всех попытках — бот дедуплицирует повторы, а не создаёт второе уведомление.
- **Контракт ответов:** `202` — принято в очередь (не доставка!), `200` — дубль — оба терминальный успех; `503` — повтор в пределах `MaxAttempts` (дефолт 4); прочие коды — перманентный отказ без повторов.
- **Секреты и логи.** `Support:Bot:AuthToken` — только env/secret. Логи канала несут только id события, код статуса и счётчик попыток.
- **Выключено по умолчанию** (`Support:Bot:Enabled=false`): нотификатор — no-op, воркер простаивает на пустой очереди.

## Алерт-вебхук Grafana ([AlertWebhookEndpoint.cs](Api/AlertWebhookEndpoint.cs))

`POST /internal/alerts/grafana` — почему так, а не SMTP-contact point, см. корневой CLAUDE.md.

- Анонимный, но гейтится shared-токеном `Alerting:WebhookToken`: читается из
  `Authorization: Bearer` **или** `X-Alert-Token`, сравнение constant-time.
- **Без `Alerting:WebhookToken`/`Alerting:EmailTo` эндпоинт отдаёт 503**, а не остаётся открытым.
  Обеих ключей в `appsettings.json` нет — только env/secret.
- Тело ≤ 256 KB. Парсинг защитный: сломанный JSON уезжает письмом «как есть» (обрезка до 4000
  символов), алерт не теряется.
- В письмо идут `annotations.summary` (фолбэк — `alertname`), `description` и **доменные лейблы**;
  выкидываются `alertname`, `grafana_folder`, `severity`, `connection_id`, `node_id`, всё `__*`
  и внутренний `valueString`.

## Трафика сайта здесь больше не считают

Собственный трекинг визитов удалён: трафик меряет **Яндекс.Метрика** (счётчик в `_Layout.cshtml`,
секция `Analytics`). Вместе с `Services/SiteStats/` ушли `SiteVisitTrackingMiddleware`, ридеры и
админские страницы `/admin/visitors`, `/admin/sessions`, `/admin/sessions/{id}`; таблицы
`analytics.site_visits`/`visit_sessions` дропает `db/migrations/analytics/004_drop_site_visits.sql`,
секция «Посетители сайта» вырезана из дашборда `ORR Users`. Заводить заново не надо — Метрика
покрывает и посетителей, и источники, и UTM. Продуктовая аналитика (`analytics.events`,
`AddProductAnalytics`) — отдельный конвейер, он живой.

## Фильтр пополнений в админке ([TopUps.cshtml](Pages/Admin/TopUps.cshtml))

`/admin/topups?userQuery=...` сначала сопоставляет запрос с пользователями через Auth. Отсутствие
фильтра представляется как `null` и загружает общий список из Billing; непустой фильтр без
совпадений возвращает пустую страницу **без** вызова Billing. Пустой список идентификаторов нельзя
передавать в Billing как отсутствие фильтра, иначе администратору раскроется чужая финансовая история.

## Страница подписок ([Subscriptions.cshtml](Pages/Admin/Subscriptions.cshtml))

`/admin/subscriptions` — расход купленных нами подписок провайдеров (SUB-002). Конвейер сбора и
расчёт стоимости живут в Billing/Collector, здесь только отображение и одна правка.

- **Прогноз и цена подписки — про ОДИН период.** `SubscriptionForecast.ProjectedTotal*` — ёмкость
  оплаченного **месяца**, а не одного окна квоты: Billing уже умножил ёмкость окна на число окон
  в месяце. Поэтому вердикт `PaysForSubscription(MonthlyPriceUsd)` корректен только по
  `ProjectedTotal*`; брать `ProjectedWindow*` для сравнения с ценой нельзя — получится «неделя
  против месяца» и занижение в 4.348 раза (именно этот ложный вердикт и был).
- **`ProjectedWindow*` — база пересчёта, а не ответ.** Показывается подписью
  «× N окон по M токенов», чтобы видно было происхождение числа.
- **Редактирование цены — на той же странице**, отдельного перехода нет. `UpsertSubscription`
  заменяет строку целиком, поэтому `BillingProvider.UpdateSubscriptionPriceAsync` сперва читает
  текущее состояние: иначе слетели бы `connection_ids`, окно сброса и статус.
- Модели внутри подписки раскрываются `<details>`, **не** `data-bs-toggle="collapse"`:
  Bootstrap JS в проект не подключён, и бутстраповский аккордеон молча не работал бы.
- Различие «нет цены» и «цена ноль» доходит сюда как `null` → «—». Смешивать нельзя.

## Конфигурация

| Ключ / секция | Назначение |
|---|---|
| `ApiGatewayUrl` | база для named-клиента `ApiGateway` (тест шлюза из админки) |
| `DataProtection:KeyRingPath` | путь к persistent-кольцу ключей Data Protection; пусто → ephemeral-дефолт (только локал/тесты) |
| `PublicApiBaseUrl` | фолбэк для `ApiBaseUrlResolver` (примеры интеграции, `/docs`) |
| `PublicSiteBaseUrl` | канонический сайт для `SiteBaseUrlResolver` (canonical/og/sitemap); пусто → фолбэк на request origin. Прод: `https://rawrter.com` |
| `GrpcServices:{Auth,Billing,ControlPlane,Collector,Content}` | адреса сервисов; `CallDeadlineSeconds` — дедлайн всех gRPC-вызовов |
| `ServiceAuth:{BillingCaller,BillingToken,ContentCaller,ContentToken}` | s2s-креды; **`BillingToken` обязателен**, Content-пара по умолчанию наследует Billing |
| `Google:*`, `Yandex:*` | внешний логин; провайдер не регистрируется, пока не заданы оба значения |
| `Telegram:{BotToken,BotUsername}` | Telegram Login Widget (только администраторы); оба ключа обязательны, пусто → виджет скрыт, POST-обработчики 404, CSP не расширяется. `BotToken` — секрет (env/secret), `BotUsername` без `@`. В prod compose — `Telegram__BotToken`/`Telegram__BotUsername` из `TELEGRAM_LOGIN_BOT_TOKEN`/`TELEGRAM_LOGIN_BOT_USERNAME` |
| `Email:*` | транспорт, SMTP-хост/порт/SSL, отправитель, `BatchDelayMs`; секреты (`BrevoApiKey`, SMTP-логин/пароль) — только env/secret |
| `Support:{Inbox,TelegramUrl}` | получатель формы `/support` и альтернативный канал |
| `Support:Bot:{Enabled,Endpoint,AuthToken,RequestTimeoutSeconds,MaxAttempts,RetryDelaySeconds}` | канал Telegram-бота BOT-001 (`Enabled=false` по умолчанию, `AuthToken` — только env/secret, в `appsettings.json` отсутствует); те же `Endpoint`/`AuthToken` переиспользует `TelegramChannelMembershipClient` для `POST {origin}/v1/telegram/channel-member` (новых env-ключей бонуса нет) |
| `ProductAnalytics:*` | синк `orr_analytics` (`Enabled`, `ConnectionString`, `IdentitySalt`, `Environment`, размеры очереди) |
| `Analytics:{GoogleTagId,YandexCounterId}` | теги веб-аналитики в layout; пусто → сниппет не рендерится, CSP остаётся строгим |
| `ExchangeRates:*` | display-only курсы ЦБ РФ + фолбэки |
| `Payments:*` | `ActiveProvider`, `Min/MaxTopUpUsd`, `Mock.SharedSecret`, `Rollypay.*`, `YandexPay.*` (Enabled, Sandbox, MerchantId, SuccessRedirectUrl, FailRedirectUrl, OrderTtlSeconds), `Reconciliation.*` |
| `Alerting:{WebhookToken,EmailTo}` | алерт-вебхук; **в `appsettings.json` отсутствуют** |

`appsettings.Development.json` включает mock-провайдер, dev s2s-токен и dev-креды Yandex —
в прод это не уезжает (`PaymentStartupGuard` + отдельные секреты).

## Подводные камни

- **Только gRPC/HTTP-клиенты** — доменной БД у WebApp нет, вся логика в backend-сервисах.
  Единственное прямое подключение к Postgres — аналитический синк (`analytics.events`);
  для доменных данных так делать нельзя.
- **`app.css` и `app.min.css` меняются согласованно.** `_Layout` подключает только
  `~/app.min.css` (`asp-append-version`), а сборки/минификатора в проекте нет: `app.css` —
  исходник, `app.min.css` — вручную поддерживаемая минифицированная копия. Новые классы и
  исправления добавляй в оба файла, иначе в браузере изменится только один из них.
- **Новая строка UI = две `.resx`** (`.ru.resx` + `.en.resx`) в пути, зеркалящем путь страницы,
  иначе на второй культуре останется ключ. Новый маршрут — не забыть ссылку в соответствующем
  layout'е и что кебаб-кейс сам не появится (нужна директива `@page "..."`).
- **Английская версия адресуема префиксом `/en` (SEO-024).** Русский живёт на голом пути
  (`/models`), английский — под `/en/models`. Русский намеренно **без** префикса: все уже
  проиндексированные URL сохранили адрес, так что английский контур не стоил ни одного редиректа
  на стороне, которая приносит трафик. Как это устроено — см. раздел «Локали и URL» ниже.
  Разворачивать обратно на cookie-локализацию нельзя: это ровно то состояние, из-за которого
  EN-контент был непроиндексируем (Googlebot краулит с US-IP и `Accept-Language` не шлёт).
- **У основной auth-cookie и cookie TempData явно задан `Path=/`.** Не убирать: на английском URL
  `LocalePrefixMiddleware` переносит `/en` в `Request.PathBase`, а провайдеры кук без
  явного пути используют текущий `PathBase`. Тогда `/en/logout` удаляет несуществующую cookie с `Path=/en`,
  оставляя реальную корневую сессию активной, а `TempData` (созданный ключ API `NewKeyValue`, цели аналитики)
  не доезжает между запросами.
- **Юридические документы живут только в WebApp.** `/legal/privacy` и `/legal/offer` рендерит
  `LegalDocumentService` из `docs/mandatory/*.md` с подстановкой плейсхолдеров `ORR_*`. Копии
  в `docs-site/legal/` удалены: они отставали по содержанию (не было пунктов про «Яндекс Пэй»),
  дублировали контент на втором URL и показывали сырые `{{ORR_SERVICE_NAME}}` — подстановки
  в VitePress нет. Меню документации ведёт абсолютными ссылками на `/legal/*`. Не заводить заново.
- **`RouterNodeApiProvider`** ходит в admin API нод (`/api/integrations/*`) со **значением
  `control_token` из ControlPlane-БД** (`Authorization: Bearer` + дублирующий `X-ORR-Node-Token`).
  Никакого маппинга токенов через конфиг здесь нет и не надо реинтродьюсить. Для чат-теста
  (`/admin/gatewaytest`, прямой чат в `/admin/nodes`) bearer'ом идёт первый активный `sk-or-*`
  ключ текущего админа.
- **`LegalDocumentService`** читает `docs/mandatory/{privacy-policy,public-offer}.md`, которые
  копируются в output через `<Content Include="../../docs/mandatory/*.md">` в
  [csproj](OpenRussiaRouter.WebApp.csproj), и подставляет плейсхолдеры `ORR_*`. Переименование или
  удаление файла ломает `/legal/*`; whitelist имён — в самом сервисе.
- **`MarkdownRenderer`** — для недоверенного markdown (описания моделей из OpenRouter, админские
  textarea): строгий pipeline с `DisableHtml()` + regex-скраббер. Скраббер не HTML-парсер, не
  полагаться на него как на единственную защиту.
- `ApiBaseUrlResolver`: `platform_settings` (админская настройка) → `PublicApiBaseUrl` → origin
  запроса. Ошибка Billing не валит страницу, просто уводит на фолбэк. Используется только для
  **API-примеров** (`base_url`, `/docs`, плейсхолдер `{{API_BASE_URL}}` в описании и гайде
  подключения `/tools/{id}` — `ToolDetailsModel.ApiBaseUrlPlaceholder`, подстановка до
  `MarkdownRenderer`) — не для SEO. Для crawler-метаданных отдельный
  `SiteBaseUrlResolver` (`PublicSiteBaseUrl` → origin), чтобы api-поддомен не утекал в
  canonical/og/sitemap.
- `ReasoningEnrichmentWorker` крутится **в каждой реплике**, идемпотентен по `model_id` и **не
  перетирает** админскую разметку reasoning-возможностей (патчит только не отмеченные модели или
  отмеченные с пустым списком efforts).
- `UseForwardedHeaders` должен остаться первым middleware, иначе за Caddy ломаются OAuth и
  абсолютные ссылки. `ForwardLimit = 1` ограничивает обработку ближайшим Caddy hop, чтобы
  подставленный клиентом `X-Forwarded-For` не обходил per-IP rate limit платёжного вебхука;
  не фиксировать для этого Docker-подсеть и не убирать forwarding схемы/host.
- Внешний логин не появится, пока не заданы оба секрета соответствующего провайдера. Для
  Telegram это `Telegram:BotToken` и `Telegram:BotUsername`, плюс домен в BotFather (`/setdomain`);
  без ключей виджет скрыт и POST-обработчики отдают 404.
- **Telegram-вход — только для администраторов, и это проверяет AuthService.** Скрытие панели
  в `/workspace/settings` и виджета — не граница безопасности: `LoginWithLinkedExternalProvider`
  отклоняет не-Admin с `telegram_admin_only`, а legacy
  `LoginOrRegisterWithExternalProvider(provider = "telegram")` — всегда. Привязка/отвязка
  Telegram (`LinkExternalProviderAsync`/`UnlinkExternalProviderAsync`) разрешена любому
  `Active`-аккаунту — на ней работает бонус за Telegram-канал; поэтому границу входа держит
  именно login RPC/legacy-путь, а доступ к бонусу перепроверяется на сервере в POST-обработчиках
  `LinkChannelTelegram`/`CheckTelegramChannel` (404/403). Не ослаблять и не добавлять автосоздание
  или автолинковку Telegram.
- **`<img src="/providers/logo/{id}">` можно рендерить безусловно** — `PublicProviderLogoController` сам отдаёт либо загруженный лого (`LogoBytes`), либо сгенерированную SVG-монограмму. Не дублируйте на вызывающей стороне проверку «`HasLogo`?» перед вставкой тега: это ровно тот баг, из-за которого на `/models` провайдеры без загруженного лого (DeepSeek, Z.ai, MiniMax, …) показывали уродливые текстовые инициалы, а на `/providers/{id}` и `/` — нормальный бренд-бейдж. Проверка нужна только там, где по факту отсутствия лого **меняется поведение** (например, фильтр-кнопка в шапке каталога рендерит инициал вместо картинки, чтобы не возиться со стилями).
- **`AddMemoryCache()` — без `SizeLimit`, и возвращать его нельзя.** С заданным `SizeLimit`
  ASP.NET требует `Size` у **каждой** записи, а забытый `Size` не деградирует, а бросает
  `InvalidOperationException` прямо из `Set`/`GetOrCreateAsync` — так `/models` целиком уходила
  в «Failed to load public model catalog» из-за одной записи каталога. Кеш ограничивается только
  временем жизни записей (каталог нод 60 мин, список провайдеров 1 ч, логотипы 24 ч).

## Тесты

- **`tests/OpenRussiaRouter.WebApp.Tests`** — xUnit + FluentAssertions + Moq;
  [`WebAppFactory`](../../tests/OpenRussiaRouter.WebApp.Tests/WebAppFactory.cs) —
  `WebApplicationFactory<Program>` с глобально выключенным antiforgery, плюс
  `TestAuthenticationHandler` для залогиненных сценариев. Покрыто: платежи (чекаут, реестр, гвард,
  вебхук-эндпоинт и процессор, Rollypay-верификатор), email (очередь, воркер, шаблоны),
  локализация и переключение языка, юридические страницы/согласие/`LegalDocumentService`,
  markdown, курсы ЦБ, activity, support, страницы Tools,
  SEO-заголовки layout (`SeoHeadTests` — canonical без query, noindex на /login и /signup,
  description и OG/Twitter-теги), Telegram-вход (подпись/auth_date, handler'ы, CSP и виджет,
  antiforgery — `TelegramLoginVerifierTests`, `TelegramLoginHandlerTests`, `TelegramWebTests`),
  бонус за Telegram-канал (`TelegramChannelBonusSettingsTests`, `TelegramChannelBonusSettingsPageTests`,
  `TelegramChannelBonusWebTests`, `TelegramChannelMembershipClientTests` — видимость, 404/403,
  fail-closed клиент, однократное начисление).
- **E2E** — Playwright, opt-in (`tests/OpenRussiaRouter.E2ETests`). База —
  `ORR_E2E_BASE_URL` / `e2e.local.json` (дефолт `http://localhost:5004`), креды —
  `ORR_E2E_USER_EMAIL`/`ORR_E2E_USER_PASSWORD`; **без кредов тесты тихо скипаются**.
- `FlagshipCarouselFocusTests` — изолированные браузерные регрессии с production JS, локальной HTML-фикстурой и
  перехватом всех URL `carousel.test` (нет логина или обращений к сервисам). Они проверяют оба типа клонов,
  реальный pointer/programmatic focus, отсутствие предупреждений Chromium Accessibility, клики, touch и drag.
  Там же проверяются скорость autoplay на контролируемых и реальных кадрах, hover/resume, инерция и loop:
  тесты фокуса с `ReducedMotion.Reduce` сами по себе не доказывают работоспособность автопрокрутки.
  Для выполнения через существующий opt-in runner: `rtk dotnet test tests/OpenRussiaRouter.E2ETests --no-restore
  -nr:false -m:1 --filter FullyQualifiedName~FlagshipCarouselFocusTests --environment CI=true
  --environment ORR_E2E_USER_EMAIL=offline-fixture --environment ORR_E2E_USER_PASSWORD=unused`.
  Требуется Chromium версии Playwright проекта; тестовые значения используются только для запуска fixture.
# Reasoning catalog sync (2026-08-29)

`/admin/models?action=edit` получает уровни reasoning из Collector-каталога 9Router.
`OnPostSyncReasoningAsync` только заполняет форму и требует последующего Save. Администратор
может сузить список, но не добавить уровень, которого нет у ноды; `ReasoningEffortsOverridden`
отличает это подмножество от полностью синхронизированной конфигурации.
Для combo в том же ответе доступны `ComboReasoningMembers`: после синхронизации форма показывает
каждую fallback-модель и её уровни. Пустое итоговое пересечение означает, что reasoning combo
не управляется: форма очищает список и default.
