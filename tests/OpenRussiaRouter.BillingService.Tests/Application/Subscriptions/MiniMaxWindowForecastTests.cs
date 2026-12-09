using FluentAssertions;
using OpenRussiaRouter.BillingService.Application.Services;
using OpenRussiaRouter.BillingService.Application.Subscriptions;

namespace OpenRussiaRouter.BillingService.Tests.Application.Subscriptions;

/// <summary>
/// Прогноз на 100% окна. Главное, что здесь проверяется: расход берётся за ОКНО,
/// а не за всё время — иначе после сброса окна прогноз раздувается с каждой неделей.
/// </summary>
public class MiniMaxWindowForecastTests
{
    [Fact]
    public void Estimate_ReportsWindowStartAsResetMinusKeyLength()
    {
        var adapter = new MiniMaxQuotaAdapter();
        var reset = DateTimeOffset.Parse("2026-12-15T08:54:44Z", System.Globalization.CultureInfo.InvariantCulture);

        var estimate = adapter.Estimate(
            "conn-1",
            [
                new QuotaSnapshotInput("conn-1", "weekly (7d)", 11m, reset, reset.AddDays(-7)),
                new QuotaSnapshotInput("conn-1", "weekly (7d)", 7m, reset, reset.AddDays(-6))
            ],
            (_, _) => 91_000_000);

        estimate.WindowStartUtc.Should().Be(reset.AddDays(-7),
            "начало окна — это reset минус длина окна из его ключа");
        estimate.WindowResetAtUtc.Should().Be(reset);
    }

    [Theory]
    [InlineData("weekly (7d)", 7 * 24 * 60)]
    [InlineData("session (5h)", 5 * 60)]
    [InlineData("window (30m)", 30)]
    public void ParseWindowLength_ReadsDurationFromKey(string key, int expectedMinutes)
    {
        MiniMaxQuotaAdapter.ParseWindowLength(key)
            .Should().Be(TimeSpan.FromMinutes(expectedMinutes));
    }

    [Theory]
    [InlineData("Credits")]
    [InlineData("Session")]
    [InlineData("weekly")]
    [InlineData("weekly (0d)")]
    [InlineData("")]
    public void ParseWindowLength_ReturnsNullWhenKeyHasNoDuration(string key)
    {
        // Без длины окна прогноз не строится: смешать расход одного периода
        // с процентом другого хуже, чем не показать прогноз вовсе.
        MiniMaxQuotaAdapter.ParseWindowLength(key).Should().BeNull();
    }

    [Fact]
    public void Estimate_WithoutWindowLength_StillReturnsEstimateButNoWindowStart()
    {
        var adapter = new MiniMaxQuotaAdapter();
        var reset = DateTimeOffset.Parse("2026-12-15T08:54:44Z", System.Globalization.CultureInfo.InvariantCulture);

        var estimate = adapter.Estimate(
            "conn-1",
            [
                new QuotaSnapshotInput("conn-1", "Credits", 11m, reset, reset.AddDays(-7)),
                new QuotaSnapshotInput("conn-1", "Credits", 7m, reset, reset.AddDays(-6))
            ],
            (_, _) => 1000);

        estimate.WindowStartUtc.Should().BeNull();
    }

    [Fact]
    public void Estimate_ReportsWindowLengthParsedFromKey()
    {
        var adapter = new MiniMaxQuotaAdapter();
        var reset = DateTimeOffset.Parse("2026-12-15T08:54:44Z", System.Globalization.CultureInfo.InvariantCulture);

        var estimate = adapter.Estimate(
            "conn-1",
            [
                new QuotaSnapshotInput("conn-1", "weekly (7d)", 11m, reset, reset.AddDays(-7)),
                new QuotaSnapshotInput("conn-1", "weekly (7d)", 7m, reset, reset.AddDays(-6))
            ],
            (_, _) => 91_000_000);

        estimate.WindowLength.Should().Be(TimeSpan.FromDays(7),
            "длину окна даёт сам ключ — без неё нельзя пересчитать ёмкость на месяц");
    }

    [Fact]
    public void Estimate_WithoutWindowLength_ReportsNoWindowLength()
    {
        var adapter = new MiniMaxQuotaAdapter();
        var reset = DateTimeOffset.Parse("2026-12-15T08:54:44Z", System.Globalization.CultureInfo.InvariantCulture);

        var estimate = adapter.Estimate(
            "conn-1",
            [
                new QuotaSnapshotInput("conn-1", "Credits", 11m, reset, reset.AddDays(-7)),
                new QuotaSnapshotInput("conn-1", "Credits", 7m, reset, reset.AddDays(-6))
            ],
            (_, _) => 1000);

        estimate.WindowLength.Should().BeNull("в ключе «Credits» длительности нет");
    }

    [Fact]
    public void Estimate_PassesSnapshotIntervalToConsumedDelegate_NotWholeHistory()
    {
        var adapter = new MiniMaxQuotaAdapter();
        var reset = DateTimeOffset.Parse("2026-12-15T08:54:44Z", System.Globalization.CultureInfo.InvariantCulture);
        var firstAt = reset.AddDays(-7);
        var lastAt = reset.AddDays(-6);

        DateTimeOffset? from = null;
        DateTimeOffset? to = null;

        // Дельта 30% → 7% (=23%) обязана быть выше порога 5%, иначе адаптер выходит
        // раньше и делегат не вызывается — проверяем именно путь с расчётом ёмкости.
        adapter.Estimate(
            "conn-1",
            [
                new QuotaSnapshotInput("conn-1", "weekly (7d)", 30m, reset, firstAt),
                new QuotaSnapshotInput("conn-1", "weekly (7d)", 7m, reset, lastAt)
            ],
            (f, t) =>
            {
                from = f;
                to = t;
                return 4_000_000;
            });

        from.Should().Be(firstAt, "числитель обязан покрывать интервал снапшотов");
        to.Should().Be(lastAt);
    }
}
