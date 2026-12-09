using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenRussiaRouter.BuildingBlocks.Grpc;
using OpenRussiaRouter.BuildingBlocks.Logging;
using OpenRussiaRouter.CollectorService.Application.Billing;
using OpenRussiaRouter.CollectorService.Application.Collection;
using OpenRussiaRouter.CollectorService.Application.NodeAdmin;
using OpenRussiaRouter.CollectorService.Application.OpenRouter;
using OpenRussiaRouter.CollectorService.Application.Quota;
using OpenRussiaRouter.CollectorService.Application.Usage;
using OpenRussiaRouter.CollectorService.Infrastructure.Grpc;
using OpenRussiaRouter.Contracts.Grpc.ControlPlane.V1;
using BillingGrpc = OpenRussiaRouter.Contracts.Grpc.Billing.V1.BillingService;



namespace OpenRussiaRouter.CollectorService.Infrastructure.Startup;

public static class Startup
{
    public static IServiceCollection ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddGrpc();
        services.AddHealthChecks();

        services.AddOptions<CollectorOptions>()
            .Bind(configuration.GetSection("Collector"))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<UsageCollectorOptions>()
            .Bind(configuration.GetSection("UsageCollector"))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<CollectorSnapshotStore>();
        services.AddSingleton<NodeCatalogCollector>();
        services.AddSingleton<INodeListProvider, NodeListProvider>();
        services.AddHttpClient<INodeAdminClient, NodeAdminClient>(c => c.Timeout = TimeSpan.FromSeconds(30));

        var grpcCallDeadline = TimeSpan.FromSeconds(
            configuration.GetValue("GrpcServices:CallDeadlineSeconds", 30));
        var controlPlaneUrl = configuration["GrpcServices:ControlPlane"] ?? "http://localhost:5003";
        services.AddGrpcClient<RouterControlPlane.RouterControlPlaneClient>(o => o.Address = new Uri(controlPlaneUrl))
            .ConfigureChannel(o =>
            {
                o.HttpHandler = new SocketsHttpHandler
                {
                    PooledConnectionIdleTimeout = Timeout.InfiniteTimeSpan,
                    KeepAlivePingDelay = TimeSpan.FromSeconds(60),
                    KeepAlivePingTimeout = TimeSpan.FromSeconds(30),
                };
            })
            .AddInterceptor(() => new GrpcDeadlineInterceptor(grpcCallDeadline));

        var billingUrl = configuration["GrpcServices:Billing"] ?? "http://localhost:5002";
        var billingS2sCaller = configuration["ServiceAuth:BillingCaller"] ?? "collector";
        var billingS2sToken = configuration["ServiceAuth:Tokens:collector"];
        if (string.IsNullOrWhiteSpace(billingS2sToken))
        {
            throw new InvalidOperationException(
                "ServiceAuth:Tokens:collector is required for CollectorService.");
        }
        services.AddGrpcClient<BillingGrpc.BillingServiceClient>(o => o.Address = new Uri(billingUrl))
            .ConfigureChannel(o =>
            {
                o.HttpHandler = new SocketsHttpHandler
                {
                    PooledConnectionIdleTimeout = Timeout.InfiniteTimeSpan,
                    KeepAlivePingDelay = TimeSpan.FromSeconds(60),
                    KeepAlivePingTimeout = TimeSpan.FromSeconds(30),
                };
            })
            .AddInterceptor(() => new GrpcDeadlineInterceptor(grpcCallDeadline))
            .AddInterceptor(() => new ServiceAuthClientInterceptor(billingS2sCaller, billingS2sToken));
        services.AddSingleton<IBillingModelCatalogProvider, GrpcBillingModelCatalogProvider>();
        services.AddSingleton<IBillingUsageSink, GrpcBillingUsageSink>();
        services.AddSingleton<SubscriptionUsageCollector>();

        services.AddHostedService<NodePollingWorker>();

        services.AddSingleton<QuotaSnapshotStore>();
        services.AddSingleton<NodeQuotaCollector>();
        services.AddSingleton<ProviderQuotaMeter>();
        services.AddHostedService<SubscriptionUsagePollingWorker>();

        services.AddSingleton<OpenRouterCatalogStore>();

        services.AddOptions<OpenRouterCatalogOptions>()
            .Bind(configuration.GetSection("OpenRouter"))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddHttpClient<OpenRouterCatalogClient>(c =>
            c.BaseAddress = new Uri(configuration["OpenRouter:BaseUrl"] ?? "https://openrouter.ai/"));
        services.AddHostedService<OpenRouterCatalogPoller>();

        return services;
    }

    public static WebApplication ConfigurePipeline(WebApplication app)
    {
        app.UseLoggedExceptionHandler("/error");
        app.MapGrpcService<GrpcCollectorService>();
        app.MapHealthChecks("/health");
        return app;
    }
}
