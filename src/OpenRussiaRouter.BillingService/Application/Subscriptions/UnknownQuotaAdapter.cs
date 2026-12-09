using OpenRussiaRouter.BillingService.Application.Services;

namespace OpenRussiaRouter.BillingService.Application.Subscriptions;

/// <summary>
/// Заглушка для подписок, адаптер которых ещё не написан. Возвращает «данных нет»
/// и никогда не выдумывает ёмкость: до появления адаптера страница показывает
/// фактический расход, но не проценты и не оценку.
/// </summary>
public sealed class UnknownQuotaAdapter : ISubscriptionQuotaAdapter
{
    public string Key => "unknown";

    public bool CanHandle(string provider) => true;

    public CapacityEstimate Estimate(
        string connectionId,
        IReadOnlyList<QuotaSnapshotInput> snapshots,
        Func<DateTimeOffset, DateTimeOffset, long> consumedTokens) =>
        CapacityEstimates.Unavailable("Адаптер для этого провайдера не реализован.");
}
