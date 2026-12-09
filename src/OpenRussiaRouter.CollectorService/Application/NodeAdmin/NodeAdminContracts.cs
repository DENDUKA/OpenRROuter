using System.Net;
using System.Text.Json.Serialization;

namespace OpenRussiaRouter.CollectorService.Application.NodeAdmin;

public sealed record NodeProvidersWithModelsResponse
{
    public IReadOnlyList<NodeProviderWithModels> Connections { get; init; } = [];
}

public sealed record NodeProviderWithModels
{
    public string Id { get; init; } = string.Empty;
    public string Provider { get; init; } = string.Empty;
    public string AuthType { get; init; } = string.Empty;
    public string? Name { get; init; }
    public bool IsActive { get; init; }
    public string? TestStatus { get; init; }
    public IReadOnlyList<NodeProviderModelInfo> Models { get; init; } = [];
}

public sealed record NodeProviderModelInfo
{
    public string Id { get; init; } = string.Empty;
    public string PublicId { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Type { get; init; } = string.Empty;
    public bool Enabled { get; init; }
    public IReadOnlyList<string> Sources { get; init; } = [];
    public NodeCapsInfo? Caps { get; init; }
}

public sealed record NodeCapsInfo
{
    public bool Reasoning { get; init; }
    public string? ThinkingFormat { get; init; }
    public bool ThinkingCanDisable { get; init; }
    public IReadOnlyList<string> ThinkingOptions { get; init; } = [];
    public IReadOnlyList<string> ReasoningEfforts { get; init; } = [];
    public IReadOnlyList<NodeComboReasoningMemberInfo> ComboReasoningMembers { get; init; } = [];
}

public sealed record NodeComboReasoningMemberInfo
{
    public string ModelId { get; init; } = string.Empty;
    public IReadOnlyList<string> ReasoningEfforts { get; init; } = [];
}

public sealed record NodeModelsResponse
{
    public IReadOnlyList<NodeModelInfo> Data { get; init; } = [];
}

public sealed record NodeCombosResponse
{
    public IReadOnlyList<NodeComboInfo> Combos { get; init; } = [];
}

public sealed record NodeComboInfo
{
    public string Name { get; init; } = string.Empty;
    public IReadOnlyList<string> Models { get; init; } = [];
}

public sealed record NodeModelInfo
{
    public string Id { get; init; } = string.Empty;
}

public sealed record NodeProviderQuotaResponse
{
    public IReadOnlyList<NodeProviderQuotaEntry> Providers { get; init; } = [];
}

public sealed record NodeProviderQuotaEntry
{
    public string ConnectionId { get; init; } = string.Empty;
    public string Provider { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public bool IsActive { get; init; }
    public bool QuotaSupported { get; init; }
    public System.Text.Json.JsonElement? Usage { get; init; }
    public string? Error { get; init; }
}

/// <summary>Ответ ноды на <c>GET /api/integrations/usage</c>.</summary>
public sealed record NodeSubscriptionUsageResponse(
    IReadOnlyList<NodeSubscriptionUsageRow> Rows,
    string? NextSince,
    bool FullPage);

/// <summary>
/// Одна строка <c>usage_history</c> ноды. JSON ноды называет суррогатный ключ <c>id</c>,
/// а время — <c>timestamp</c>; имена свойств ниже отражают ORR-контракт, а не wire-формат.
/// </summary>
public sealed record NodeSubscriptionUsageRow(
    [property: JsonPropertyName("id")] long UsageHistoryId,
    string ConnectionId,
    string Provider,
    string Model,
    string? AccountLabel,
    string? ApiKeyId,
    string? ApiKeyName,
    long TokensInput,
    long TokensOutput,
    long TokensCacheRead,
    long TokensCacheCreation,
    long TokensReasoning,
    bool Success,
    string? Status,
    // Нода отдаёт null, когда колонки usage_provenance нет в её SQLite (старая база) —
    // эндпоинт подставляет NULL AS usage_provenance именно для этого случая.
    string? UsageProvenance,
    [property: JsonPropertyName("timestamp")] DateTimeOffset TimestampUtc);

public sealed class NodeAdminException : Exception
{
    public NodeAdminException(
        HttpStatusCode statusCode,
        string message,
        string? requestMethod = null,
        string? requestUri = null,
        string? responseBody = null)
        : base(message)
    {
        StatusCode = statusCode;
        RequestMethod = requestMethod;
        RequestUri = requestUri;
        ResponseBody = responseBody;
    }

    public HttpStatusCode StatusCode { get; }
    public string? RequestMethod { get; }
    public string? RequestUri { get; }
    public string? ResponseBody { get; }
}
