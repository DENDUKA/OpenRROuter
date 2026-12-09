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
/// <param name="WindowLength">
/// Длина одного окна квоты («weekly (7d)» → 7 дней). Нужна, чтобы пересчитать ёмкость
/// одного окна на оплаченный период: подписка месячная, а окно недельное, поэтому
/// за месяц таких окон <c>periodDays / windowLength</c>. Без неё прогноз на месяц
/// не строится — сравнивать одно окно с месячной ценой нельзя.
/// </param>
public sealed record CapacityEstimate(
    string? WindowKey,
    decimal? RemainingPercent,
    DateTimeOffset? WindowResetAtUtc,
    DateTimeOffset? QuotaCollectedAtUtc,
    decimal? EstimatedCapacityTokens,
    bool CapacityIsReliable,
    string? Note,
    DateTimeOffset? WindowStartUtc = null,
    TimeSpan? WindowLength = null);

public static class CapacityEstimates
{
    public static CapacityEstimate Unavailable(string note) =>
        new(null, null, null, null, null, false, note);
}
