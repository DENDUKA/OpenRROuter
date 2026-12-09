namespace OpenRussiaRouter.BillingService.Infrastructure.Persistence;

/// <summary>
/// Read-only Dapper row-классы для подписок. Маппинг только по SQL-алиасам:
/// в проекте нет DefaultTypeMap.MatchNamesWithUnderscores.
/// Временные колонки читаются как <see cref="DateTime"/> (Npgsql 8 отдаёт timestamptz
/// именно так), а в DateTimeOffset приводятся явно в репозитории.
/// </summary>
internal sealed class SubscriptionRow
{
    public string Id { get; set; } = string.Empty;

    public string Vendor { get; set; } = string.Empty;

    public string Plan { get; set; } = string.Empty;

    public decimal MonthlyPriceUsd { get; set; }

    public string LimitKind { get; set; } = string.Empty;

    public string LimitUnit { get; set; } = string.Empty;

    public decimal? LimitValue { get; set; }

    public string? ResetWindow { get; set; }

    public DateTime? StartsAtUtc { get; set; }

    public DateTime? EndsAtUtc { get; set; }

    public string Status { get; set; } = string.Empty;
}

internal sealed class SubscriptionConnectionRow
{
    public string ConnectionId { get; set; } = string.Empty;

    public string SubscriptionId { get; set; } = string.Empty;
}

internal sealed class UsageWatermarkRow
{
    public string NodeId { get; set; } = string.Empty;

    public DateTime WatermarkUtc { get; set; }
}

internal sealed class SubscriptionUsageAggregateRow
{
    public long ConsumedInput { get; set; }

    public long ConsumedOutput { get; set; }

    public long ConsumedCacheRead { get; set; }

    public long ConsumedCacheCreation { get; set; }

    public long ConsumedReasoning { get; set; }

    public long ConsumedRequests { get; set; }

    public long BilledInput { get; set; }

    public long BilledOutput { get; set; }

    public long BilledCacheRead { get; set; }

    public long BilledCacheCreation { get; set; }

    public long BilledReasoning { get; set; }

    public long BilledRequests { get; set; }

    public DateTime? LastUsedAtUtc { get; set; }

    public string? Provider { get; set; }
}

internal sealed class QuotaSnapshotRow
{
    public string ConnectionId { get; set; } = string.Empty;

    public string WindowKey { get; set; } = string.Empty;

    public decimal RemainingPercent { get; set; }

    public DateTime? ResetAtUtc { get; set; }

    public DateTime CollectedAtUtc { get; set; }
}

/// <summary>
/// Одна модель внутри подписки вместе с ценами каталога. Цены nullable: у части
/// моделей справочных цен OpenRouter в каталоге нет, и это нормально.
/// </summary>
internal sealed class SubscriptionModelUsageRow
{
    public string Provider { get; set; } = string.Empty;

    public string Model { get; set; } = string.Empty;

    public long ConsumedInput { get; set; }

    public long ConsumedOutput { get; set; }

    public long ConsumedCacheRead { get; set; }

    public long ConsumedCacheCreation { get; set; }

    public long ConsumedReasoning { get; set; }

    public long ConsumedRequests { get; set; }

    public long BilledRequests { get; set; }

    public decimal? InputPrice { get; set; }

    public decimal? OutputPrice { get; set; }

    public decimal? CachePrice { get; set; }

    public decimal? OrInputPrice { get; set; }

    public decimal? OrOutputPrice { get; set; }

    public decimal? OrCachePrice { get; set; }
}
