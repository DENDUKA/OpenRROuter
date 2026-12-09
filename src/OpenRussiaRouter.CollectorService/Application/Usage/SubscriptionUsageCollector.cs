using System.Globalization;
using System.Net;
using Microsoft.Extensions.Logging;
using OpenRussiaRouter.CollectorService.Application.Collection;
using OpenRussiaRouter.CollectorService.Application.NodeAdmin;

namespace OpenRussiaRouter.CollectorService.Application.Usage;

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
        CollectorNode node,
        DateTimeOffset since,
        DateTimeOffset until,
        int limit,
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await adminClient
                .GetSubscriptionUsageAsync(
                    node.EndpointUrl, node.ControlToken, since, until, limit, cancellationToken)
                .ConfigureAwait(false);

            DateTimeOffset? nextSince = DateTimeOffset.TryParse(
                response.NextSince,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var parsed)
                ? parsed
                : null;

            return new SubscriptionUsageCollectResult(response.Rows, nextSince, response.FullPage, Supported: true);
        }
        catch (NodeAdminException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            logger.LogDebug("Node {NodeId} does not expose /api/integrations/usage", node.NodeId);
            return new SubscriptionUsageCollectResult([], null, FullPage: false, Supported: false);
        }
        catch (Exception ex) when (
            ex is HttpRequestException or NodeAdminException or TaskCanceledException &&
            !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Failed to collect subscription usage from node {NodeId}", node.NodeId);
            return new SubscriptionUsageCollectResult([], null, FullPage: false, Supported: true);
        }
    }
}
