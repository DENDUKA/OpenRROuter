using System.Text.Json;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenRussiaRouter.BuildingBlocks.Errors;
using OpenRussiaRouter.WebApp.Services.ControlPlane;
using OpenRussiaRouter.WebApp.Support;

namespace OpenRussiaRouter.WebApp.Api;

/// <summary>
/// Internal HTTP API for the Telegram bot's alerts: router node list and per-node provider
/// quota summary. Never serializes <see cref="RouterNodeInfo"/> as a whole — it contains
/// <see cref="RouterNodeInfo.ControlToken"/>; only the explicitly projected contract fields
/// leave the process.
/// </summary>
public static class BotNodesEndpoint
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/internal/bot/nodes", HandleNodesAsync)
            .AllowAnonymous();
        endpoints.MapGet("/internal/bot/nodes/{nodeId}/provider-quotas", HandleProviderQuotasAsync)
            .AllowAnonymous();
    }

    private static async Task<IResult> HandleNodesAsync(
        HttpContext http,
        ControlPlaneProvider controlPlane,
        IOptions<SupportBotSettings> botSettings,
        ILoggerFactory loggerFactory,
        CancellationToken ct)
    {
        var authFailure = BotEndpointAuth.Authorize(http, botSettings.Value);
        if (authFailure is not null)
        {
            return authFailure;
        }

        var logger = loggerFactory.CreateLogger("BotNodesEndpoint");
        try
        {
            var nodes = await controlPlane.ListRouterNodesAsync(ct);
            return Results.Ok(new
            {
                nodes = nodes.Select(n => new
                {
                    nodeId = n.NodeId,
                    name = n.Name,
                    status = n.Status
                }).ToList()
            });
        }
        catch (RpcException ex)
        {
            logger.LogWarning(ex, "Failed to list router nodes for bot API.");
            return MapControlPlaneError(ex);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to list router nodes for bot API.");
            return Results.Json(new { error = "control_plane_error" }, statusCode: StatusCodes.Status502BadGateway);
        }
    }

    private static async Task<IResult> HandleProviderQuotasAsync(
        string nodeId,
        HttpContext http,
        ControlPlaneProvider controlPlane,
        IOptions<SupportBotSettings> botSettings,
        ILoggerFactory loggerFactory,
        CancellationToken ct)
    {
        var authFailure = BotEndpointAuth.Authorize(http, botSettings.Value);
        if (authFailure is not null)
        {
            return authFailure;
        }

        var logger = loggerFactory.CreateLogger("BotNodesEndpoint");
        RouterNodeDetails details;
        try
        {
            details = await controlPlane.GetRouterNodeDetailsAsync(nodeId, cancellationToken: ct);
        }
        catch (ControlPlaneProviderException ex) when (ex.ErrorCode == ErrorCodes.ValidationFailed)
        {
            return Results.Json(new { error = "node_not_found" }, statusCode: StatusCodes.Status404NotFound);
        }
        catch (ControlPlaneProviderException ex)
        {
            logger.LogWarning(ex, "Failed to load provider quotas for bot API. NodeId: {NodeId}", nodeId);
            return Results.Json(new { error = "control_plane_error" }, statusCode: StatusCodes.Status502BadGateway);
        }
        catch (RpcException ex)
        {
            logger.LogWarning(ex, "Failed to load provider quotas for bot API. NodeId: {NodeId}", nodeId);
            return MapControlPlaneError(ex);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to load provider quotas for bot API. NodeId: {NodeId}", nodeId);
            return Results.Json(new { error = "control_plane_error" }, statusCode: StatusCodes.Status502BadGateway);
        }

        return Results.Ok(new
        {
            nodeId = details.Node.NodeId,
            nodeName = details.Node.Name,
            apiError = details.ApiError,
            providers = details.Providers.Select(p => new
            {
                connectionId = p.ConnectionId,
                provider = p.Provider,
                name = p.Name,
                isActive = p.IsActive,
                quotaSupported = p.QuotaSupported,
                error = p.Error,
                quotas = ParseQuotas(p.UsageJson, logger, p.ConnectionId)
            }).ToList()
        });
    }

    private static IResult MapControlPlaneError(RpcException ex) =>
        ex.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded
            ? Results.Json(new { error = "control_plane_unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable)
            : Results.Json(new { error = "control_plane_error" }, statusCode: StatusCodes.Status502BadGateway);

    private static List<object> ParseQuotas(string? usageJson, ILogger logger, string connectionId)
    {
        var result = new List<object>();
        if (string.IsNullOrWhiteSpace(usageJson))
        {
            return result;
        }

        try
        {
            using var doc = JsonDocument.Parse(usageJson);
            var root = doc.RootElement;
            if (!root.TryGetProperty("quotas", out var quotasEl) ||
                quotasEl.ValueKind != JsonValueKind.Object)
            {
                return result;
            }

            foreach (var prop in quotasEl.EnumerateObject())
            {
                var entry = prop.Value;

                var remaining = entry.TryGetProperty("remainingPercentage", out var pctEl)
                    ? pctEl.GetDouble()
                    : 0;

                string? resetAt = null;
                if (entry.TryGetProperty("resetAt", out var resetEl) &&
                    resetEl.ValueKind == JsonValueKind.String)
                {
                    resetAt = resetEl.GetString();
                }

                var unlimited = entry.TryGetProperty("unlimited", out var unlEl) &&
                                unlEl.ValueKind == JsonValueKind.True;

                result.Add(new
                {
                    label = prop.Name,
                    remainingPercentage = remaining,
                    resetAt,
                    unlimited
                });
            }

            return result;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to parse quota JSON for bot API. ConnectionId={ConnectionId}", connectionId);
            return result;
        }
    }
}
