using OpenRussiaRouter.CollectorService.Application.NodeAdmin;
using OpenRussiaRouter.CollectorService.Application.Quota;

namespace OpenRussiaRouter.CollectorService.Application.Billing;

public interface IBillingUsageSink
{
    Task<DateTimeOffset?> GetWatermarkAsync(string nodeId, CancellationToken cancellationToken);

    Task SaveWatermarkAsync(string nodeId, DateTimeOffset watermarkUtc, CancellationToken cancellationToken);

    Task IngestUsageAsync(
        string nodeId,
        IReadOnlyList<NodeSubscriptionUsageRow> rows,
        CancellationToken cancellationToken);

    Task RecordQuotaSnapshotsAsync(
        string nodeId,
        IReadOnlyList<QuotaMeasurement> measurements,
        CancellationToken cancellationToken);
}
