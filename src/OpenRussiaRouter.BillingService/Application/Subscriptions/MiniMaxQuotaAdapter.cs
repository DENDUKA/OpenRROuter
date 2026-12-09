using System.Globalization;
using OpenRussiaRouter.BillingService.Application.Services;

namespace OpenRussiaRouter.BillingService.Application.Subscriptions;

/// <summary>
/// Квота MiniMax Coding Plan.
///
/// Нода отдаёт <c>remainingPercentage</c> по окнам <c>session (5h)</c> и
/// <c>weekly (7d)</c>, причём <c>used</c>/<c>total</c> — это проценты, а не
/// токены (used 22, total 100). Абсолютный лимит подписки провайдер не отдаёт,
/// поэтому ёмкость выводится из наблюдаемой дельты.
/// </summary>
public sealed partial class MiniMaxQuotaAdapter : ISubscriptionQuotaAdapter
{
    public string Key => "minimax";

    /// <summary>
    /// Ниже этой доли израсходованного окна оценка не публикуется:
    /// remainingPercentage округлён до целых, и при 1% ошибка кратна самой оценке.
    /// </summary>
    private const decimal MinUsedFraction = 0.05m;

    public bool CanHandle(string provider) =>
        string.Equals(provider, "minimax", StringComparison.OrdinalIgnoreCase);

    public CapacityEstimate Estimate(
        string connectionId,
        IReadOnlyList<QuotaSnapshotInput> snapshots,
        Func<DateTimeOffset, DateTimeOffset, long> consumedTokens)
    {
        ArgumentNullException.ThrowIfNull(consumedTokens);

        var mine = snapshots
            .Where(s => string.Equals(s.ConnectionId, connectionId, StringComparison.Ordinal))
            .OrderBy(s => s.CollectedAtUtc)
            .ToList();

        if (mine.Count == 0)
            return CapacityEstimates.Unavailable("Квота от ноды ещё не получена.");

        // Самое узкое окно ограничивает подписку: weekly при 78% против session при 100%.
        var tightest = mine
            .GroupBy(s => s.WindowKey, StringComparer.Ordinal)
            .Select(g => g.OrderBy(s => s.CollectedAtUtc).ToList())
            .OrderBy(g => g[^1].RemainingPercent)
            .First();

        var first = tightest[0];
        var last = tightest[^1];

        // Начало текущего окна = момент сброса минус длина окна. Длину даёт сам ключ окна
        // («session (5h)», «weekly (7d)»), потому что отдельного поля длины провайдер не отдаёт.
        var windowStart = WindowStart(last.WindowKey, last.ResetAtUtc);

        if (tightest.Count < 2)
            return new CapacityEstimate(
                last.WindowKey, last.RemainingPercent, last.ResetAtUtc, last.CollectedAtUtc,
                null, false, "Нужен минимум два замера окна.", windowStart);

        // Окно обнулилось между замерами: остаток вырос, дельта не определена.
        if (last.RemainingPercent > first.RemainingPercent)
            return new CapacityEstimate(
                last.WindowKey, last.RemainingPercent, last.ResetAtUtc, last.CollectedAtUtc,
                null, false, "Окно сбросилось между замерами — ёмкость не выводится.", windowStart);

        var usedFraction = (first.RemainingPercent - last.RemainingPercent) / 100m;
        if (usedFraction < MinUsedFraction)
            return new CapacityEstimate(
                last.WindowKey, last.RemainingPercent, last.ResetAtUtc, last.CollectedAtUtc,
                null, false,
                $"Окно израсходовано на {usedFraction * 100m:0.#}% — процент округлён до целых, оценка ненадёжна.",
                windowStart);

        // Числитель обязан покрывать ровно интервал между первым и последним снапшотом:
        // иначе ёмкость зависит от длины lookback-окна коллектора, а не от подписки.
        var consumed = consumedTokens(first.CollectedAtUtc, last.CollectedAtUtc);
        if (consumed <= 0)
            return new CapacityEstimate(
                last.WindowKey, last.RemainingPercent, last.ResetAtUtc, last.CollectedAtUtc,
                null, false,
                $"Квота упала на {usedFraction * 100m:0.#}% окна {last.WindowKey}, "
                + "но наших токенов за интервал замеров нет — ёмкость не выводится.",
                windowStart);

        return new CapacityEstimate(
            last.WindowKey, last.RemainingPercent, last.ResetAtUtc, last.CollectedAtUtc,
            consumed / usedFraction, true,
            $"Оценка по {usedFraction * 100m:0.#}% израсходованного окна {last.WindowKey} "
            + $"за интервал {first.CollectedAtUtc:yyyy-MM-dd HH:mm} — {last.CollectedAtUtc:yyyy-MM-dd HH:mm} UTC.",
            windowStart);
    }

    /// <summary>
    /// Начало текущего окна: <paramref name="resetAtUtc"/> минус длина окна из его ключа.
    /// <c>null</c>, если ключ не содержит длительности — тогда прогноз на 100% не строится
    /// (лучше ничего, чем смешать расход одного периода с процентом другого).
    /// </summary>
    private static DateTimeOffset? WindowStart(string windowKey, DateTimeOffset? resetAtUtc)
    {
        if (resetAtUtc is not { } reset)
            return null;

        var length = ParseWindowLength(windowKey);
        return length is { } value ? reset - value : null;
    }

    /// <summary>Достаёт длительность из ключа вида «session (5h)» / «weekly (7d)».</summary>
    internal static TimeSpan? ParseWindowLength(string windowKey)
    {
        var match = WindowLengthRegex().Match(windowKey);
        if (!match.Success)
            return null;

        var amount = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        if (amount <= 0)
            return null;

        return match.Groups[2].Value switch
        {
            "m" => TimeSpan.FromMinutes(amount),
            "h" => TimeSpan.FromHours(amount),
            "d" => TimeSpan.FromDays(amount),
            _ => null
        };
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\((\d+)\s*([mhd])\)\s*$")]
    private static partial System.Text.RegularExpressions.Regex WindowLengthRegex();
}
