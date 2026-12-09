using OpenRussiaRouter.BillingService.Application.Services;

namespace OpenRussiaRouter.BillingService.Application.Subscriptions;

/// <summary>
/// Интерпретация квоты одной подписки.
///
/// У разных подписок квота устроена по-разному, и общий код не может это знать:
/// у MiniMax <c>used</c>/<c>total</c> в ответе ноды — это проценты (used 22,
/// total 100), у Antigravity квота помечена <c>isPercentageOnly</c> с нулевыми
/// used/total, у Claude Code лимит — окно с rate limit. Поэтому всё, что
/// зависит от провайдера, живёт в адаптере, а сбор и хранение — общие.
/// </summary>
public interface ISubscriptionQuotaAdapter
{
    /// <summary>Ключ адаптера для диагностики и тестов.</summary>
    string Key { get; }

    /// <summary>Может ли адаптер интерпретировать квоту этого провайдера.</summary>
    bool CanHandle(string provider);

    /// <summary>
    /// Выбирает окно, ограничивающее подписку, и оценивает полную ёмкость
    /// в токенах по наблюдаемой дельте между снапшотами.
    /// </summary>
    /// <param name="connectionId">Подключение, к которому относятся снапшоты.</param>
    /// <param name="snapshots">Снапшоты квоты этого подключения.</param>
    /// <param name="consumedTokens">
    /// Расход наших токенов за интервал <c>[fromUtc, toUtc]</c>. Передаётся делегатом,
    /// а не готовым числом: знаменатель оценки — доля окна, израсходованная МЕЖДУ
    /// первым и последним снапшотом, поэтому числитель обязан покрывать ровно этот
    /// же интервал. Готовое число «за всё время» даёт завышенную в разы ёмкость,
    /// зависящую от длины lookback-окна коллектора, а не от подписки.
    /// </param>
    CapacityEstimate Estimate(
        string connectionId,
        IReadOnlyList<QuotaSnapshotInput> snapshots,
        Func<DateTimeOffset, DateTimeOffset, long> consumedTokens);
}
