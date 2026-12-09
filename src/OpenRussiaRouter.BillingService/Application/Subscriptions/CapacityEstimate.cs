namespace OpenRussiaRouter.BillingService.Application.Subscriptions;

/// <summary>
/// Результат интерпретации квоты подписки. Адаптер решает, какое окно
/// ограничивает подписку и можно ли из наблюдаемой дельты вывести ёмкость.
/// </summary>
public sealed record CapacityEstimate(
    string? WindowKey,
    decimal? RemainingPercent,
    DateTimeOffset? WindowResetAtUtc,
    DateTimeOffset? QuotaCollectedAtUtc,
    decimal? EstimatedCapacityTokens,
    bool CapacityIsReliable,
    string? Note);

public static class CapacityEstimates
{
    public static CapacityEstimate Unavailable(string note) =>
        new(null, null, null, null, null, false, note);
}
