using System.Globalization;
using Microsoft.Extensions.Logging;
using OpenRussiaRouter.CollectorService.Application.NodeAdmin;
using OpenRussiaRouter.CollectorService.Application.Quota;
using OpenRussiaRouter.Contracts.Grpc.Billing.V1;
using BillingGrpc = OpenRussiaRouter.Contracts.Grpc.Billing.V1.BillingService;
using BillingQuotaSnapshot = OpenRussiaRouter.Contracts.Grpc.Billing.V1.QuotaSnapshot;

namespace OpenRussiaRouter.CollectorService.Application.Billing;

public sealed class GrpcBillingUsageSink(
    BillingGrpc.BillingServiceClient client,
    ILogger<GrpcBillingUsageSink> logger) : IBillingUsageSink
{
    public async Task<DateTimeOffset?> GetWatermarkAsync(string nodeId, CancellationToken cancellationToken)
    {
        var response = await client.GetUsageWatermarkAsync(
            new GetUsageWatermarkRequest { NodeId = nodeId },
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return string.IsNullOrWhiteSpace(response.WatermarkUtc)
            ? null
            : DateTimeOffset.Parse(
                response.WatermarkUtc,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind);
    }

    public async Task SaveWatermarkAsync(
        string nodeId,
        DateTimeOffset watermarkUtc,
        CancellationToken cancellationToken)
    {
        var response = await client.SaveUsageWatermarkAsync(
            new SaveUsageWatermarkRequest
            {
                NodeId = nodeId,
                WatermarkUtc = watermarkUtc.ToString("O", CultureInfo.InvariantCulture)
            },
            cancellationToken: cancellationToken).ConfigureAwait(false);

        EnsureSucceeded(response.Succeeded, response.ErrorCode, nameof(SaveWatermarkAsync));
    }

    public async Task IngestUsageAsync(
        string nodeId,
        IReadOnlyList<NodeSubscriptionUsageRow> rows,
        CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
            return;

        var request = new IngestSubscriptionUsageRequest { NodeId = nodeId };
        request.Rows.AddRange(rows.Select(row => new SubscriptionUsageRow
        {
            UsageHistoryId = row.UsageHistoryId,
            ConnectionId = row.ConnectionId,
            Provider = row.Provider,
            Model = row.Model,
            AccountLabel = row.AccountLabel ?? string.Empty,
            ApiKeyId = row.ApiKeyId ?? string.Empty,
            ApiKeyName = row.ApiKeyName ?? string.Empty,
            TokensInput = row.TokensInput,
            TokensOutput = row.TokensOutput,
            TokensCacheRead = row.TokensCacheRead,
            TokensCacheCreation = row.TokensCacheCreation,
            TokensReasoning = row.TokensReasoning,
            Success = row.Success,
            Status = row.Status ?? string.Empty,
            // proto3 `string` rejects null in its setter: every optional text field must be
            // coalesced. `usage_provenance` is genuinely null whenever the node's SQLite has no
            // such column (the endpoint selects `NULL AS usage_provenance` on purpose).
            UsageProvenance = row.UsageProvenance ?? string.Empty,
            TimestampUtc = row.TimestampUtc.ToString("O", CultureInfo.InvariantCulture)
        }));

        var response = await client.IngestSubscriptionUsageAsync(request, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        EnsureSucceeded(response.Succeeded, response.ErrorCode, nameof(IngestUsageAsync));

        logger.LogInformation(
            "Sent {RowCount} subscription usage rows from {NodeId}: inserted={Inserted} duplicates={Duplicates}",
            rows.Count,
            nodeId,
            response.Inserted,
            response.Duplicates);
    }

    public async Task RecordQuotaSnapshotsAsync(
        string nodeId,
        IReadOnlyList<QuotaMeasurement> measurements,
        CancellationToken cancellationToken)
    {
        var snapshots = measurements
            .Where(measurement => measurement.Percent is not null)
            .Select(measurement => new BillingQuotaSnapshot
            {
                ConnectionId = measurement.ConnectionId,
                WindowKey = measurement.QuotaName,
                RemainingPercent = measurement.Percent!.Value.ToString(CultureInfo.InvariantCulture),
                ResetAtUtc = measurement.ResetAt?.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty
            })
            .ToList();

        if (snapshots.Count == 0)
            return;

        var request = new RecordQuotaSnapshotsRequest { NodeId = nodeId };
        request.Snapshots.AddRange(snapshots);
        var response = await client.RecordQuotaSnapshotsAsync(request, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        EnsureSucceeded(response.Succeeded, response.ErrorCode, nameof(RecordQuotaSnapshotsAsync));
    }

    private static void EnsureSucceeded(bool succeeded, string errorCode, string operation)
    {
        if (!succeeded)
        {
            throw new InvalidOperationException(
                $"Billing rejected {operation} with error code '{errorCode}'.");
        }
    }
}
