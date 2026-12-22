using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using Grpc.Net.ClientFactory;
using OpenRussiaRouter.Contracts.Grpc.Auth.V1;
using AuthGrpc = OpenRussiaRouter.Contracts.Grpc.Auth.V1.AuthService;
using OpenRussiaRouter.BuildingBlocks.Analytics;
using OpenRussiaRouter.BuildingBlocks.Grpc;
using OpenRussiaRouter.BuildingBlocks.Logging;
using OpenRussiaRouter.BuildingBlocks.Metrics;
using OpenRussiaRouter.Contracts.Grpc.Billing.V1;
using BillingGrpc = OpenRussiaRouter.Contracts.Grpc.Billing.V1.BillingService;
using OpenRussiaRouter.Contracts.Grpc.ControlPlane.V1;
using ControlGrpc = OpenRussiaRouter.Contracts.Grpc.ControlPlane.V1.RouterControlPlane;
using ContentGrpc = OpenRussiaRouter.Contracts.Grpc.Content.V1.ContentService;
using OpenRussiaRouter.WebApp.Services.Content;
using OpenRussiaRouter.WebApp;
using OpenRussiaRouter.WebApp.Services.Auth;
using OpenRussiaRouter.WebApp.Services.Billing;
using OpenRussiaRouter.WebApp.Services.Collector;
using OpenRussiaRouter.WebApp.Services.ControlPlane;
using OpenRussiaRouter.WebApp.Services.Enrichment;
using OpenRussiaRouter.WebApp.Api;
using OpenRussiaRouter.WebApp.Services.Payments;
using OpenRussiaRouter.WebApp.Services.Payments.Robokassa;
using OpenRussiaRouter.WebApp.Services.Payments.Rollypay;
using OpenRussiaRouter.WebApp.Services.Payments.YandexPay;
using OpenRussiaRouter.WebApp.Services.Currency;
using OpenRussiaRouter.WebApp.Services.Seo;
using OpenRussiaRouter.WebApp.Email;
using OpenRussiaRouter.WebApp.Support;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.DataProtection;
using AspNet.Security.OAuth.Yandex;
using Microsoft.AspNetCore.Localization;
using Microsoft.Extensions.Options;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using OpenRussiaRouter.WebApp.Services.Localization;
using OpenRussiaRouter.WebApp.Services.Analytics;

var builder = WebApplication.CreateBuilder(args);

builder.AddSeqLogging("webapp");
builder.AddOpenTelemetryMetrics("OpenRussiaRouter.WebApp");

builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
});

// Analytics sink (orr_analytics): gives the app the shared UserPseudonymizer and the
// Npgsql data source for product analytics events. Site traffic itself is measured by
// Yandex Metrika (see the Analytics section), not by the app.
builder.Services.AddProductAnalytics(builder.Configuration);

builder.Services.AddLocalization(o => o.ResourcesPath = "Resources");
builder.Services.AddRazorPages()
    .AddViewLocalization()
    .AddDataAnnotationsLocalization(o =>
        o.DataAnnotationLocalizerProvider = (_, factory) => factory.Create(typeof(SharedResource)));
builder.Services.Configure<CookieTempDataProviderOptions>(options =>
{
    // TempData uses a cookie to round-trip values across POST-redirect-GET.
    // Setting Cookie.Path = "/" ensures TempData is accessible across both the bare
    // routes and prefixed routes (/en/...), preventing lost TempData (e.g. newly created API keys).
    options.Cookie.Path = "/";
});
builder.Services.AddControllers();
// Без SizeLimit намеренно: с ним каждая запись обязана указывать Size, а забытый Size
// роняет вызов InvalidOperationException'ом (так падал каталог на /models). Кеш ограничен
// только временем жизни записей.
builder.Services.AddMemoryCache();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.Configure<RequestLocalizationOptions>(o =>
{
    var cultures = SupportedCultures.All;
    o.DefaultRequestCulture = new RequestCulture(SupportedCultures.DefaultCulture);
    o.SupportedCultures = cultures;
    o.SupportedUICultures = cultures;
    // SEO-024: the URL is the authority. RouteCultureProvider reports the culture that
    // LocalePrefixMiddleware lifted out of the /en prefix and beats the cookie, so a visitor
    // arriving from a search result gets the language the URL promises.
    //
    // AcceptLanguageHeaderRequestCultureProvider is deliberately absent: with it, one URL served
    // two languages depending on a request header, which contradicts that URL's own canonical and
    // hreflang. Language is now chosen by the path, and by the cookie only where there is no
    // indexable path to speak of (workspace, admin, auth).
    o.RequestCultureProviders =
    [
        new RouteCultureProvider(),
        new CookieRequestCultureProvider()
    ];
});

// Web-analytics tags (Yandex Metrika / Google Analytics 4). Emitted by the shared layout
// only when a tag/counter id is configured; CSP hosts below are added the same way.
builder.Services.Configure<AnalyticsOptions>(builder.Configuration.GetSection(AnalyticsOptions.SectionName));
// Telegram Login Widget (admin-only sign-in): fully off unless both BotToken and BotUsername
// are configured. The verifier uses SHA256(bot_token) as the HMAC key.
builder.Services.Configure<TelegramAuthOptions>(builder.Configuration.GetSection(TelegramAuthOptions.SectionName));
builder.Services.AddSingleton<TelegramLoginVerifier>();
// Pseudonymous id for setUserID. Wrapped rather than resolving UserPseudonymizer directly: that
// one throws on an empty ProductAnalytics:IdentitySalt, which would take down every page in dev.
builder.Services.AddSingleton<AnalyticsUserIdProvider>();

var authenticationBuilder = builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/Login";
        options.AccessDeniedPath = "/Login";
        options.Cookie.HttpOnly = true;
        // Authentication is shared by the bare Russian routes and the English /en contour.
        // Without an explicit root path, CookieAuthentication uses the current PathBase when
        // deleting the cookie: logout from /en/logout then expires a different /en-scoped cookie
        // and leaves the real root-scoped authentication cookie intact.
        options.Cookie.Path = "/";
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.ExpireTimeSpan = TimeSpan.FromDays(30);
        options.SlidingExpiration = true;
    })
    .AddCookie("External", o =>
    {
        o.Cookie.Name = ".orr.ext";
        o.Cookie.Path = "/";
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    });

// Register Google external login only when credentials are configured.
// Without this guard the OAuth handler fails validation ("ClientId option must be provided")
// the moment the authentication middleware initializes the scheme, returning 500 on /Login.
//
// OAuth redirect_uri and Correlation Cookie invariants:
// 1. RemoteAuthenticationHandler.BuildRedirectUri includes Request.PathBase. When a user initiates
//    OAuth from /en/login or /en/signup, PathBase is "/en", making redirect_uri
//    "https://rawrter.com/en/signin-google". Providers reject this with redirect_uri_mismatch.
//    OnRedirectToAuthorizationEndpoint ensures the authorization request redirect_uri is always
//    canonical (unprefixed), matching the callback path when the provider redirects back.
// 2. CorrelationCookie MUST have Path = "/", SameSite = SameSiteMode.None, SecurePolicy = Always.
//    Otherwise, when starting challenge from /en/login (where PathBase is /en), the correlation cookie
//    defaults to Path = /en, and the browser will NOT send it to /signin-google (path mismatch).
//    Additionally, SameSite=None and SecurePolicy=Always ensure the correlation cookie is sent
//    on cross-site redirects back from Google/Yandex.
// 3. OnRemoteFailure gracefully redirects back to /login with an error message instead of 500.
var googleClientId = builder.Configuration["Google:ClientId"];
var googleClientSecret = builder.Configuration["Google:ClientSecret"];
if (!string.IsNullOrWhiteSpace(googleClientId) && !string.IsNullOrWhiteSpace(googleClientSecret))
{
    authenticationBuilder.AddGoogle(options =>
    {
        options.SignInScheme = "External";
        options.ClientId = googleClientId;
        options.ClientSecret = googleClientSecret;
        options.CallbackPath = "/signin-google";
        options.Scope.Add("email");
        options.CorrelationCookie.Path = "/";
        options.CorrelationCookie.SameSite = SameSiteMode.None;
        options.CorrelationCookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Events.OnRedirectToAuthorizationEndpoint = context =>
        {
            var bareRedirectUri = $"{context.Request.Scheme}://{context.Request.Host}{options.CallbackPath}";
            var uri = new Uri(context.RedirectUri);
            var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query);
            var items = query.ToDictionary(k => k.Key, v => (string?)v.Value.ToString());
            items["redirect_uri"] = bareRedirectUri;
            var cleanAuthorizationEndpoint = Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(
                uri.GetLeftPart(UriPartial.Path),
                items);
            context.Response.Redirect(cleanAuthorizationEndpoint);
            return Task.CompletedTask;
        };
        options.Events.OnRemoteFailure = context =>
        {
            var logger = context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger("OpenRussiaRouter.WebApp.GoogleOAuth");
            logger.LogWarning(context.Failure, "Google OAuth remote failure: {Message}", context.Failure?.Message);
            context.Response.Redirect("/login?error=oauth_failed");
            context.HandleResponse();
            return Task.CompletedTask;
        };
    });
}

// Register Yandex external login only when credentials are configured.
var yandexClientId = builder.Configuration["Yandex:ClientId"];
var yandexClientSecret = builder.Configuration["Yandex:ClientSecret"];
if (!string.IsNullOrWhiteSpace(yandexClientId) && !string.IsNullOrWhiteSpace(yandexClientSecret))
{
    authenticationBuilder.AddYandex(options =>
    {
        options.SignInScheme = "External";
        options.ClientId = yandexClientId;
        options.ClientSecret = yandexClientSecret;
        options.CallbackPath = "/OAuth-yandex";
        options.Scope.Add("login:info");
        options.Scope.Add("login:email");
        options.CorrelationCookie.Path = "/";
        options.CorrelationCookie.SameSite = SameSiteMode.None;
        options.CorrelationCookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Events.OnRedirectToAuthorizationEndpoint = context =>
        {
            var bareRedirectUri = $"{context.Request.Scheme}://{context.Request.Host}{options.CallbackPath}";
            var uri = new Uri(context.RedirectUri);
            var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query);
            var items = query.ToDictionary(k => k.Key, v => (string?)v.Value.ToString());
            items["redirect_uri"] = bareRedirectUri;
            var cleanAuthorizationEndpoint = Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(
                uri.GetLeftPart(UriPartial.Path),
                items);
            context.Response.Redirect(cleanAuthorizationEndpoint);
            return Task.CompletedTask;
        };
        options.Events.OnRemoteFailure = context =>
        {
            var logger = context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger("OpenRussiaRouter.WebApp.YandexOAuth");
            logger.LogWarning(context.Failure, "Yandex OAuth remote failure: {Message}", context.Failure?.Message);
            context.Response.Redirect("/login?error=oauth_failed");
            context.HandleResponse();
            return Task.CompletedTask;
        };
    });
}

builder.Services.AddAuthorization();

// Data Protection: persist the key ring to a stable location so antiforgery tokens and
// the cookie-auth session ticket survive container/pod restarts. Without this the keys
// live in the ephemeral container FS and every restart silently generates a new ring —
// logged-in users get kicked out (the auth ticket is protected with these keys) and
// leftover antiforgery cookies throw AntiforgeryValidationException ("The key {...} was
// not found in the key ring"). When DataProtection:KeyRingPath is unset, the framework
// default (ephemeral store) is used — handy for local dotnet run and unit tests.
var dataProtectionBuilder = builder.Services
    .AddDataProtection()
    .SetApplicationName("Rawrter.WebApp");
var keyRingPath = builder.Configuration["DataProtection:KeyRingPath"];
if (!string.IsNullOrWhiteSpace(keyRingPath))
{
    dataProtectionBuilder.PersistKeysToFileSystem(new DirectoryInfo(keyRingPath));
}

// Default per-call deadline for all gRPC clients (overridable via GrpcServices:CallDeadlineSeconds).
var grpcCallDeadline = TimeSpan.FromSeconds(
    builder.Configuration.GetValue("GrpcServices:CallDeadlineSeconds", 30));

// TS-003: s2s credentials for outbound BillingService calls from WebApp.
var billingS2sCaller = builder.Configuration["ServiceAuth:BillingCaller"] ?? "webappadmin";
var billingS2sToken = builder.Configuration["ServiceAuth:BillingToken"];
if (string.IsNullOrWhiteSpace(billingS2sToken))
{
    throw new InvalidOperationException(
        "ServiceAuth:BillingToken is required for WebApp. Configure the shared s2s token in appsettings or a secret store.");
}

var authGrpcUrl = builder.Configuration["GrpcServices:Auth"] ?? "http://localhost:5001";
builder.Services.AddGrpcClient<AuthGrpc.AuthServiceClient>(options =>
{
    options.Address = new Uri(authGrpcUrl);
})
.ConfigureChannel(options =>
{
    options.HttpHandler = new SocketsHttpHandler
    {
        PooledConnectionIdleTimeout = Timeout.InfiniteTimeSpan,
        KeepAlivePingDelay = TimeSpan.FromSeconds(60),
        KeepAlivePingTimeout = TimeSpan.FromSeconds(30),
    };
})
.AddInterceptor(() => new GrpcDeadlineInterceptor(grpcCallDeadline));
builder.Services.AddScoped<AuthProvider>();

var billingGrpcUrl = builder.Configuration["GrpcServices:Billing"] ?? "http://localhost:5002";
builder.Services.AddGrpcClient<BillingGrpc.BillingServiceClient>(options =>
{
    options.Address = new Uri(billingGrpcUrl);
})
.ConfigureChannel(options =>
{
    options.HttpHandler = new SocketsHttpHandler
    {
        PooledConnectionIdleTimeout = Timeout.InfiniteTimeSpan,
        KeepAlivePingDelay = TimeSpan.FromSeconds(60),
        KeepAlivePingTimeout = TimeSpan.FromSeconds(30),
    };
})
.AddInterceptor(() => new GrpcDeadlineInterceptor(grpcCallDeadline))
.AddInterceptor(() => new ServiceAuthClientInterceptor(billingS2sCaller, billingS2sToken));
builder.Services.AddScoped<BillingProvider>();
builder.Services.AddScoped<OpenRussiaRouter.WebApp.Services.ApiBaseUrlResolver>();
builder.Services.AddScoped<OpenRussiaRouter.WebApp.Services.SiteBaseUrlResolver>();

// ContentService owns the /tools catalog. Its admin surface is s2s-protected with the same
// webappadmin credentials as Billing, so no new secret material is introduced.
var contentGrpcUrl = builder.Configuration["GrpcServices:Content"] ?? "http://localhost:5007";
var contentS2sCaller = builder.Configuration["ServiceAuth:ContentCaller"] ?? billingS2sCaller;
var contentS2sToken = builder.Configuration["ServiceAuth:ContentToken"] ?? billingS2sToken;
builder.Services.AddGrpcClient<ContentGrpc.ContentServiceClient>(options =>
{
    options.Address = new Uri(contentGrpcUrl);
})
.ConfigureChannel(options =>
{
    options.HttpHandler = new SocketsHttpHandler
    {
        PooledConnectionIdleTimeout = Timeout.InfiniteTimeSpan,
        KeepAlivePingDelay = TimeSpan.FromSeconds(60),
        KeepAlivePingTimeout = TimeSpan.FromSeconds(30),
    };
    // Tool images are capped at 1 MiB; leave headroom over the 4 MiB default for framing.
    options.MaxSendMessageSize = 8 * 1024 * 1024;
    options.MaxReceiveMessageSize = 8 * 1024 * 1024;
})
.AddInterceptor(() => new GrpcDeadlineInterceptor(grpcCallDeadline))
.AddInterceptor(() => new ServiceAuthClientInterceptor(contentS2sCaller, contentS2sToken));
builder.Services.AddScoped<ContentProvider>();

var controlPlaneGrpcUrl = builder.Configuration["GrpcServices:ControlPlane"] ?? "http://localhost:5003";
builder.Services.AddGrpcClient<ControlGrpc.RouterControlPlaneClient>(options =>
{
    options.Address = new Uri(controlPlaneGrpcUrl);
})
.ConfigureChannel(options =>
{
    options.HttpHandler = new SocketsHttpHandler
    {
        PooledConnectionIdleTimeout = Timeout.InfiniteTimeSpan,
        KeepAlivePingDelay = TimeSpan.FromSeconds(60),
        KeepAlivePingTimeout = TimeSpan.FromSeconds(30),
    };
})
.AddInterceptor(() => new GrpcDeadlineInterceptor(grpcCallDeadline));
builder.Services.AddScoped<ControlPlaneProvider>();
builder.Services.AddScoped<RouterNodeApiProvider>();

var collectorGrpcUrl = builder.Configuration["GrpcServices:Collector"] ?? "http://localhost:5005";
builder.Services.AddGrpcClient<OpenRussiaRouter.Contracts.Grpc.Collector.V1.Collector.CollectorClient>(options =>
{
    options.Address = new Uri(collectorGrpcUrl);
})
.ConfigureChannel(options =>
{
    options.HttpHandler = new SocketsHttpHandler
    {
        PooledConnectionIdleTimeout = Timeout.InfiniteTimeSpan,
        KeepAlivePingDelay = TimeSpan.FromSeconds(60),
        KeepAlivePingTimeout = TimeSpan.FromSeconds(30),
    };
})
.AddInterceptor(() => new GrpcDeadlineInterceptor(grpcCallDeadline));
builder.Services.AddScoped<CollectorProvider>();

var apiGatewayUrl = builder.Configuration["ApiGatewayUrl"] ?? "http://localhost:5000";
builder.Services.AddHttpClient("ApiGateway", client =>
{
    client.BaseAddress = new Uri(apiGatewayUrl);
    client.Timeout = TimeSpan.FromSeconds(120);
}).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
{
    ConnectTimeout = TimeSpan.FromSeconds(10),
    PooledConnectionIdleTimeout = TimeSpan.FromSeconds(60),
});

builder.Services.AddHttpClient("RouterNode", client =>
{
    client.Timeout = TimeSpan.FromSeconds(20);
    client.DefaultRequestVersion = HttpVersion.Version11;
    client.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact;
}).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
{
    ConnectTimeout = TimeSpan.FromSeconds(10),
    PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
});

builder.Services.AddHttpClient("DirectNodeChat", client =>
{
    client.Timeout = TimeSpan.FromSeconds(120);
    client.DefaultRequestVersion = HttpVersion.Version11;
    client.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact;
}).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
{
    ConnectTimeout = TimeSpan.FromSeconds(10),
    PooledConnectionIdleTimeout = TimeSpan.FromSeconds(60),
});

builder.Services.AddHttpClient("OpenRouterDirect", client =>
{
    client.BaseAddress = new Uri("https://openrouter.ai/");
    client.Timeout = TimeSpan.FromSeconds(20);
});
builder.Services.AddScoped<IOpenRouterCatalogClient, OpenRouterCatalogClient>();

builder.Services.AddEmailInfrastructure(builder.Configuration);

// Customer support: contact form relays to a staff inbox via the email queue; optional
// Telegram link is surfaced as an alternative channel.
builder.Services.Configure<OpenRussiaRouter.WebApp.Support.SupportSettings>(
    builder.Configuration.GetSection(OpenRussiaRouter.WebApp.Support.SupportSettings.SectionName));

// BOT-001: background relay of accepted /support submissions to the Telegram bot over its
// closed HTTP API. Disabled by default (Support:Bot:Enabled=false); the secret lives in env only.
builder.Services.AddSupportBotInfrastructure(builder.Configuration);

builder.Services.AddSingleton<OpenRussiaRouter.WebApp.Services.Legal.LegalDocumentService>();

// TS-005: display-only currency layer (CBR rates, RUB/USD/EUR)
builder.Services.Configure<ExchangeRateSettings>(
    builder.Configuration.GetSection(ExchangeRateSettings.SectionName));
builder.Services.AddSingleton<CbrRateSnapshot>();
builder.Services.AddHttpClient("Cbr");
builder.Services.AddSingleton<CbrClient>();
builder.Services.AddSingleton<IExchangeRateProvider, CbrExchangeRateProvider>();
builder.Services.AddSingleton<CurrencyFormatter>();
builder.Services.AddHostedService<CbrRateRefresher>();

// TS-004: payments — provider-agnostic abstraction, mock provider (dev only), webhook pipeline,
// checkout orchestration, reconciliation worker. The active provider is selected via Payments:ActiveProvider.
builder.Services.Configure<PaymentSettings>(builder.Configuration.GetSection(PaymentSettings.SectionName));

// Mock provider is registered only in Development — PaymentStartupGuard fails fast if it ends up
// as the active provider in Production.
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddSingleton<IPaymentProvider, MockPaymentProvider>();
}

// Rollypay (СБП) — registered unconditionally; only active when Payments:ActiveProvider="rollypay".
// It fails safe when unconfigured (no SigningSecret → webhooks 401; no ApiKey → outbound calls throw).
builder.Services.AddHttpClient(RollypayPaymentProvider.HttpClientName, (sp, client) =>
{
    var settings = sp.GetRequiredService<IOptions<PaymentSettings>>().Value.Rollypay;
    var baseUrl = string.IsNullOrWhiteSpace(settings.BaseUrl) ? "https://rollypay.io" : settings.BaseUrl;
    client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(10);
});
builder.Services.AddSingleton<IPaymentProvider, RollypayPaymentProvider>();

// Robokassa (cards incl. foreign-issued) — registered unconditionally; only active when
// Payments:ActiveProvider="robokassa". Builds signed pay links, no outbound HTTP; fails safe when
// unconfigured (no Password1/MerchantLogin/NotifyUrl → create throws).
builder.Services.AddSingleton<IPaymentProvider, RobokassaPaymentProvider>();

// Yandex Pay (sandbox) — card-only alternative for admin testing. Registered unconditionally;
// only active when Payments:YandexPay:Enabled=true. Fails safe when unconfigured.
builder.Services.AddHttpClient(YandexPayPaymentProvider.HttpClientName, client =>
{
    client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddSingleton<YandexPayJwkProvider>();
builder.Services.AddSingleton<YandexPayClient>();
builder.Services.AddSingleton<IYandexPayWebhookVerifier, YandexPayWebhookVerifier>();
builder.Services.AddSingleton<IPaymentProvider, YandexPayPaymentProvider>();

builder.Services.AddSingleton<PaymentProviderRegistry>();
builder.Services.AddScoped<PaymentCheckoutService>();
builder.Services.AddScoped<PaymentWebhookProcessor>();
builder.Services.AddHostedService<PaymentReconciliationWorker>();

// Hourly reasoning-capability enrichment: pulls supports_reasoning + thinking_options
// from the 9Router node catalog snapshot (cached by CollectorService) and backfills
// the billing model_prices catalog. No-op when nodes are unreachable or already in sync.
builder.Services.AddHostedService<ReasoningEnrichmentWorker>();

// Rate limiter for the webhook endpoint. Per-IP fixed window — providers typically retry on
// non-2xx, so we want a generous ceiling that still absorbs a misbehaving script.
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy(PaymentWebhookEndpoint.RateLimitPolicy, httpContext =>
    {
        // Per-IP fixed window: 60 requests / minute. The mock self-webhook fires once per user
        // action, so this is well above any legitimate dev traffic.
        var ip = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return RateLimitPartition.GetFixedWindowLimiter(ip, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 60,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true,
        });
    });

    options.AddPolicy(AlertWebhookEndpoint.RateLimitPolicy, httpContext =>
    {
        // Per-IP fixed window: 30 requests / minute. Alert webhooks are infrequent
        // (one per Grafana rule firing), so this is generous while still absorbing abuse.
        var ip = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return RateLimitPartition.GetFixedWindowLimiter(ip, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 30,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true,
        });
    });
});

var app = builder.Build();

// Must be the very first middleware so downstream pipeline (auth, OAuth redirect_uri
// generation, absolute URLs) sees the original scheme/host from Caddy.
app.UseResponseCompression();
app.UseForwardedHeaders(new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost,
    ForwardLimit = 1,
    KnownNetworks = { },
    KnownProxies = { }
});

// Security headers: HSTS (enforces HTTPS, excluded on localhost by ASP.NET Core default),
// Content-Security-Policy (mitigation for T-013 markup XSS),
// X-Frame-Options + frame-ancestors for clickjacking protection,
// X-Content-Type-Options: nosniff for MIME-type confusion,
// Referrer-Policy: strict-origin-when-cross-origin.
app.UseHsts();
// Web-analytics hosts are appended only when the corresponding tag is configured; without
// analytics the policy stays exactly as strict as before (no drift on unrelated deploys).
var analyticsOptions = app.Services.GetRequiredService<IOptions<AnalyticsOptions>>().Value;
var scriptSrcExtra = "";
var imgSrcExtra = "";
var connectSrcExtra = "";
if (!string.IsNullOrWhiteSpace(analyticsOptions.GoogleTagId))
{
    scriptSrcExtra = " https://www.googletagmanager.com";
    imgSrcExtra = " https://www.google-analytics.com";
    // *.google-analytics.com covers both www and the regional GA4 collect endpoints
    // (region1..N.google-analytics.com, chosen per property data-residency/consent settings).
    // analytics.google.com stays a separate exact source — a CSP wildcard matches subdomains
    // only, never the bare parent domain.
    connectSrcExtra =
        " https://www.googletagmanager.com" +
        " https://*.google-analytics.com" +
        " https://analytics.google.com";
}
if (!string.IsNullOrWhiteSpace(analyticsOptions.YandexCounterId))
{
    // mc.yandex.ru is the counter; the tag also talks to mc.yandex.com (cookie-sync pixel and
    // the wss://mc.yandex.com/solid.ws transport) and to mc.webvisor.org/.com for webvisor
    // uploads; yastatic.net serves webvisor/clickmap assets. wss: is listed explicitly because
    // browsers do not treat an https: source as covering the websocket scheme, and the live
    // webvisor session stream is only valid in connect-src.
    const string yandexMetrikaHosts = " https://mc.yandex.ru https://mc.yandex.com https://mc.webvisor.org https://mc.webvisor.com https://yastatic.net";
    const string yandexMetrikaWssHosts = " wss://mc.yandex.ru wss://mc.yandex.com wss://mc.webvisor.org wss://mc.webvisor.com";
    scriptSrcExtra += yandexMetrikaHosts;
    imgSrcExtra += yandexMetrikaHosts;
    connectSrcExtra += yandexMetrikaHosts + yandexMetrikaWssHosts;
}
// Telegram Login Widget: the widget script comes from telegram.org, embeds an iframe on
// oauth.telegram.org, and parses the data-onauth callback with eval; without 'unsafe-eval'
// the widget fails before rendering the iframe. All three sources are added only when the
// feature is configured; with empty Telegram:* keys the CSP stays exactly as strict as before.
var telegramAuthOptions = app.Services.GetRequiredService<IOptions<TelegramAuthOptions>>().Value;
var frameSrcExtra = "";
if (telegramAuthOptions.IsConfigured)
{
    scriptSrcExtra += " https://telegram.org 'unsafe-eval'";
    frameSrcExtra = " https://oauth.telegram.org";
}
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    context.Response.Headers["Content-Security-Policy"] =
        "default-src 'self'; " +
        "style-src 'self' 'unsafe-inline'; " +
        "img-src 'self' data:" + imgSrcExtra + "; " +
        "script-src 'self' 'unsafe-inline' https://pay.yandex.ru" + scriptSrcExtra + "; " +
        "frame-src https://pay.yandex.ru" + frameSrcExtra + "; " +
        "connect-src 'self' https://pay.yandex.ru" + connectSrcExtra + "; " +
        "frame-ancestors 'none'";
    await next();
});

// TS-004: fail-fast in Production if the active payment provider is mock or unconfigured.
// In Development the mock is the expected active provider, so the guard is a no-op there.
PaymentStartupGuard.Validate(app.Services, app.Environment);

if (!app.Environment.IsDevelopment())
{
    app.UseLoggedExceptionHandler("/Error");
}

// SEO-024: move the /en prefix into PathBase before anything else looks at the path. Ahead of
// UseStaticFiles because tilde-resolved asset URLs (~/app.css) arrive prefixed as /en/app.css,
// and ahead of the canonical normalizer and UseRequestLocalization, both of which expect the
// bare path and the resolved culture respectively.
app.UseLocalePrefix();

app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        // Cache static assets (CSS, JS, images, icons, fonts)
        // Static files with asp-append-version (like app.min.css?v=...) can be cached indefinitely
        // while others benefit from a 7-day public cache.
        if (ctx.Context.Request.Query.ContainsKey("v"))
        {
            ctx.Context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
        }
        else
        {
            ctx.Context.Response.Headers.CacheControl = "public, max-age=604800";
        }
    }
});

// SEO: fold trailing-slash and letter-case duplicates of public URLs onto one canonical URL.
// After UseStaticFiles so real assets are served untouched, and GET/HEAD only — a 301 on POST
// would drop the request body.
app.Use(async (context, next) =>
{
    if (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
    {
        var canonical = CanonicalUrlNormalizer.TryNormalize(context.Request.Path.Value);
        if (canonical is not null)
        {
            // PathBase carries the locale prefix; dropping it here would silently redirect every
            // sloppy English URL onto its Russian twin.
            context.Response.Redirect(
                context.Request.PathBase + canonical + context.Request.QueryString,
                permanent: true);
            return;
        }
    }

    await next();
});

// Explicit, and it must stay explicit: without this call WebApplication injects its own
// UseRouting at the very start of the pipeline — ahead of UseLocalePrefix — so routing would
// try to match the still-prefixed /en/models against the bare page routes and 404 the whole
// English tree.
app.UseRouting();

// TS-010: must run after UseStaticFiles and before UseAuthentication so that the culture
// (URL prefix, then cookie) is honored for the auth pipeline and Razor views.
app.UseRequestLocalization();

app.UseAuthentication();
app.UseMiddleware<YandexMetrikaIdentityMiddleware>();
app.UseAuthorization();

// Rate limiter MUST be wired up before the webhook endpoint is mapped, so the policy is
// enforced on the request path. Other endpoints without a policy are unaffected.
app.UseRateLimiter();

app.UseStatusCodePagesWithReExecute("/NotFound");

app.MapGet("/health", () => Results.Ok(new { status = "healthy" }));

app.MapRazorPages();
app.MapControllers();
app.MapOpenTelemetryEndpoints();

// TS-004: webhook endpoint — anonymous (providers can't authenticate as users), rate-limited,
// body-capped, raw-body verify-then-parse. See PaymentWebhookEndpoint for details.
PaymentWebhookEndpoint.Map(app);

// Yandex Pay: admin checkout + anonymous webhook (JWT ES256).
YandexPayCheckoutEndpoint.Map(app);
YandexPayWebhookEndpoint.Map(app);

// Grafana Alerting webhook → email via the Brevo HTTP path (SMTP is blocked on the prod box).
// Token-gated; disabled (503) unless Alerting:WebhookToken + Alerting:EmailTo are set.
AlertWebhookEndpoint.Map(app);

// Support Telegram bot: morning business digest (registrations, payments, active users).
BotDailySummaryEndpoint.Map(app);

// Support Telegram bot alerts: router node list and per-node provider quota summary.
BotNodesEndpoint.Map(app);

// Dynamic XML sitemap for search engines: static indexable pages + enabled models,
// active providers, published tools. Absolute base URL comes from SiteBaseUrlResolver
// (canonical site origin, never the admin-configured API base).
SitemapEndpoint.Map(app);

app.Run();

public partial class Program;
