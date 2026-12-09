using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenRussiaRouter.CollectorService.Application.Billing;
using OpenRussiaRouter.CollectorService.Application.Collection;
using OpenRussiaRouter.CollectorService.Application.Quota;

namespace OpenRussiaRouter.CollectorService.Application.Usage;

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
    /// Перекрытие окна. Запись usage на ноде отложена: USAGE_RETRY_DELAYS_MS даёт до ~31 с,
    /// поэтому строка с timestamp T может появиться в T + 31 с. Дубли отсекает PK usage_history_id.
    /// </summary>
    private static readonly TimeSpan Overlap = TimeSpan.FromMinutes(2);

    /// <summary>Не забирать строки, которые нода прямо сейчас дописывает.</summary>
    private static readonly TimeSpan UpperLag = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Subscription usage polling cycle failed");
            }

            await Task.Delay(options.CurrentValue.PollInterval, stoppingToken).ConfigureAwait(false);
        }
    }

    internal async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        var nodes = await nodeListProvider.GetNodesAsync(cancellationToken).ConfigureAwait(false);
        var now = timeProvider.GetUtcNow();

        foreach (var node in nodes.Where(node => node.Enabled))
        {
            var quota = await quotaCollector.CollectAsync(node, cancellationToken).ConfigureAwait(false);
            await sink.RecordQuotaSnapshotsAsync(node.NodeId, quota.Measurements, cancellationToken)
                .ConfigureAwait(false);

            // Watermark живёт в Billing: рестарт Collector не сбрасывает сбор на начало истории.
            var watermark = await sink.GetWatermarkAsync(node.NodeId, cancellationToken).ConfigureAwait(false)
                            ?? now - options.CurrentValue.InitialLookback;

            var result = await usageCollector.CollectAsync(
                    node,
                    watermark - Overlap,
                    now - UpperLag,
                    options.CurrentValue.BatchSize,
                    cancellationToken)
                .ConfigureAwait(false);
            if (!result.Supported)
                continue;

            if (result.Rows.Count > 0)
            {
                await sink.IngestUsageAsync(node.NodeId, result.Rows, cancellationToken).ConfigureAwait(false);
            }

            // Полная страница — нормальная ситуация «в окне больше батча, догоняем по частям».
            // Watermark при этом всё равно двигается на последний прочитанный timestamp:
            // строки страницы уже отправлены в Billing, а следующий цикл обязан начать за ней,
            // иначе сортировка по timestamp ASC бесконечно возвращала бы первую страницу.
            if (result.FullPage)
            {
                logger.LogInformation(
                    "Node {NodeId} returned a full usage page; continuing from the last ingested timestamp",
                    node.NodeId);
            }

            // Watermark двигается только на максимальный timestamp из прочитанного с запасом
            // на отложенную запись, и никогда на «сейчас».
            if (result.NextSince is { } nextSince && nextSince - Overlap > watermark)
            {
                await sink.SaveWatermarkAsync(node.NodeId, nextSince - Overlap, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
    }
}
