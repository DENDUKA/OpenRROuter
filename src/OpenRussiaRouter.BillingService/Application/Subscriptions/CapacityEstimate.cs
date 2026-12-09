namespace OpenRussiaRouter.BillingService.Application.Subscriptions;

/// <summary>
/// Результат интерпретации квоты подписки. Адаптер решает, какое окно
/// ограничивает подписку и можно ли из наблюдаемой дельты вывести ёмкость.
/// </summary>
/// <param name="WindowStartUtc">
/// Начало текущего окна (<c>ResetAt − длина окна</c>). Нужно для прогноза на 100%:
/// расход обязан считаться за то же окно, за которое взят остаток, иначе прогноз
/// смешивает разные периоды. Длину окна знает только адаптер.
/// </param>
public sealed record CapacityEstimate(
    string? WindowKey,
    decimal? RemainingPercent,
    DateTimeOffset? WindowResetAtUtc,
    DateTimeOffset? QuotaCollectedAtUtc,
    decimal? EstimatedCapacityTokens,
    bool CapacityIsReliable,
    string? Note,
    DateTimeOffset? WindowStartUtc = null);

public static class CapacityEstimates
{
    public static CapacityEstimate Unavailable(string note) =>
        new(null, null, null, null, null, false, note);
}
