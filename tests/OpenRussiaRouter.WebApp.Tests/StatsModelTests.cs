using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OpenRussiaRouter.WebApp.Pages.Workspace;
using OpenRussiaRouter.WebApp.Services.Auth;
using OpenRussiaRouter.WebApp.Services.Billing;

namespace OpenRussiaRouter.WebApp.Tests;

public sealed class StatsModelTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 20, 15, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task OnGet_OwnStats_CallsBillingByUserIdAndUsesRollingWindows()
    {
        var stats = CreateStats();
        var billing = new FakeBillingProvider(stats);
        var auth = new FakeAuthProvider();
        var model = CreateModel(billing, auth, "user-1", "User");

        var result = await model.OnGetAsync(userId: null);

        result.Should().BeOfType<PageResult>();
        model.IsForbidden.Should().BeFalse();
        model.IsNotFound.Should().BeFalse();
        model.IsAdminView.Should().BeFalse();
        model.TargetUserId.Should().Be("user-1");
        model.HttpContext.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        billing.LastUserId.Should().Be("user-1");
        billing.LastSummaryFrom.Should().Be(FixedNow.AddDays(-30));
        billing.LastSummaryTo.Should().Be(FixedNow);
        billing.LastHeatmapFrom.Should().Be(new DateTimeOffset(2026, 11, 21, 0, 0, 0, TimeSpan.Zero));
        billing.LastHeatmapTo.Should().Be(FixedNow);
        auth.Calls.Should().Be(0);
        model.Period.Should().Be("30d");
    }

    [Fact]
    public async Task OnGet_OwnIdInRoute_RendersOwnStatsWithoutAdminMode()
    {
        var billing = new FakeBillingProvider(CreateStats());
        var model = CreateModel(billing, new FakeAuthProvider(), "user-1", "Admin");

        await model.OnGetAsync(userId: "user-1");

        model.IsAdminView.Should().BeFalse();
        model.IsForbidden.Should().BeFalse();
        model.HttpContext.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        billing.LastUserId.Should().Be("user-1");
    }

    [Fact]
    public async Task OnGet_OtherUserAsNonAdmin_Returns403WithoutRedirect()
    {
        var billing = new FakeBillingProvider(CreateStats());
        var auth = new FakeAuthProvider();
        var model = CreateModel(billing, auth, "user-1", "User");

        await model.OnGetAsync(userId: "user-2");

        model.IsForbidden.Should().BeTrue();
        model.HttpContext.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        model.IsNotFound.Should().BeFalse();
        model.Stats.Should().BeNull();
        model.HttpContext.Response.Headers.Location.Should().BeEmpty();
        auth.Calls.Should().Be(0);
        billing.Calls.Should().Be(0);
    }

    [Fact]
    public async Task OnGet_OtherUserAsAdmin_LoadsUserAndStats()
    {
        var billing = new FakeBillingProvider(CreateStats());
        var auth = new FakeAuthProvider(new UserInfo(
            "user-2", "other@example.com", "User", "Active",
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), "Other User", 10));
        var model = CreateModel(billing, auth, "admin-1", "Admin");

        await model.OnGetAsync(userId: "user-2");

        model.IsAdminView.Should().BeTrue();
        model.IsForbidden.Should().BeFalse();
        model.IsNotFound.Should().BeFalse();
        model.TargetUser!.Email.Should().Be("other@example.com");
        model.HttpContext.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        model.PeriodFormAction.Should().Be("/workspace/stats/user-2");
        auth.Calls.Should().Be(1);
        billing.LastUserId.Should().Be("user-2");
        billing.Calls.Should().Be(1);
    }

    [Fact]
    public async Task OnGet_MissingUserAsAdmin_Returns404()
    {
        var billing = new FakeBillingProvider(CreateStats());
        var auth = new FakeAuthProvider(user: null);
        var model = CreateModel(billing, auth, "admin-1", "Admin");

        await model.OnGetAsync(userId: "ghost");

        model.IsNotFound.Should().BeTrue();
        model.HttpContext.Response.StatusCode.Should().Be(StatusCodes.Status404NotFound);
        model.Stats.Should().BeNull();
        model.IsAdminView.Should().BeFalse();
        auth.Calls.Should().Be(1);
        billing.Calls.Should().Be(0);
    }

    [Theory]
    [InlineData("1d", -1, "1d")]
    [InlineData("7d", -7, "7d")]
    [InlineData("30d", -30, "30d")]
    [InlineData("90d", -30, "30d")]
    [InlineData("", -30, "30d")]
    public async Task OnGet_Period_ParsesSummaryWindowAndKeepsHeatmapIndependent(
        string period, int expectedDays, string expectedNormalized)
    {
        var billing = new FakeBillingProvider(CreateStats());
        var model = CreateModel(billing, new FakeAuthProvider(), "user-1", "User");
        model.Period = period;

        await model.OnGetAsync(userId: null);

        model.Period.Should().Be(expectedNormalized);
        billing.LastSummaryFrom.Should().Be(FixedNow.AddDays(expectedDays));
        billing.LastSummaryTo.Should().Be(FixedNow);
        // Heatmap всегда — последние 30 календарных дней UTC, независимо от периода.
        billing.LastHeatmapFrom.Should().Be(new DateTimeOffset(2026, 11, 21, 0, 0, 0, TimeSpan.Zero));
        billing.LastHeatmapTo.Should().Be(FixedNow);
        model.HeatmapDays.Should().HaveCount(30);
        model.HeatmapStartDate.Should().Be(new DateOnly(2026, 11, 21));
        model.HeatmapEndDate.Should().Be(new DateOnly(2026, 12, 20));
    }

    [Fact]
    public async Task OnGet_TokenInvariant_CacheIsSubsetOfInputAndNotAddedTwice()
    {
        var billing = new FakeBillingProvider(CreateStats());
        var model = CreateModel(billing, new FakeAuthProvider(), "user-1", "User");

        await model.OnGetAsync(userId: null);

        model.Stats!.TotalInputTokens.Should().Be(1_000);
        model.Stats.TotalOutputTokens.Should().Be(100);
        model.Stats.TotalCacheTokens.Should().Be(200);
        // Total = input + output; кэш уже входит во входные и не прибавляется повторно.
        model.TotalTokens.Should().Be(1_100);
        model.TotalTokens.Should().NotBe(1_300);
    }

    [Fact]
    public async Task OnGet_HeatmapFillsAllThirtyDaysWithZerosAndAlignsMondayFirst()
    {
        var billing = new FakeBillingProvider(CreateStats());
        var model = CreateModel(billing, new FakeAuthProvider(), "user-1", "User");

        await model.OnGetAsync(userId: null);

        model.HeatmapDays.Should().HaveCount(30);
        model.HeatmapDays.Select(d => d.Date).Should().Equal(
            Enumerable.Range(0, 30).Select(i => new DateOnly(2026, 11, 21).AddDays(i)));

        var emptyDay = model.HeatmapDays[0];
        emptyDay.Requests.Should().Be(0);
        emptyDay.TotalTokens.Should().Be(0);
        emptyDay.CostUsd.Should().Be(0m);
        emptyDay.Level.Should().Be(0);
        emptyDay.HasUsage.Should().BeFalse();

        var activeDay = model.HeatmapDays.Single(d => d.Date == new DateOnly(2026, 12, 17));
        activeDay.Requests.Should().Be(5);
        activeDay.TotalTokens.Should().Be(1_100);
        activeDay.Level.Should().Be(4);
        activeDay.IsToday.Should().BeFalse();
        activeDay.HasUsage.Should().BeTrue();

        model.HeatmapDays[^1].IsToday.Should().BeTrue();
        model.ActiveDaysCount.Should().Be(1);
        model.PeakDay!.Date.Should().Be(new DateOnly(2026, 12, 17));
        model.PeakDayTokens.Should().Be(1_100);
        model.AvgActiveTokens.Should().Be(1_100);

        // 21.11.2026 — суббота: 5 пустых слотов (Пн–Пт) до первого дня.
        model.HeatmapWeeks.Should().HaveCount(5);
        model.HeatmapWeeks[0].Slots.Take(5).Should().OnlyContain(s => s == null);
        model.HeatmapWeeks[0].Slots[5]!.Date.Should().Be(new DateOnly(2026, 11, 21));
        model.HeatmapWeeks[0].Slots[6]!.Date.Should().Be(new DateOnly(2026, 11, 22));
        model.HeatmapWeeks.SelectMany(w => w.Slots).Count(s => s != null).Should().Be(30);
    }

    [Fact]
    public async Task OnGet_HeatmapTooltipTop8RollsHiddenModelsIntoTotalsRow()
    {
        var models = Enumerable.Range(1, 10)
            .Select(i => new DailyModelUsageInfo(
                $"model-{i:00}",
                Requests: i,
                InputTokens: i * 100,
                OutputTokens: i * 10,
                CacheTokens: i * 20,
                CostUsd: i * 0.01m))
            .ToList();
        var buckets = new List<DailyTokenUsageBucketInfo>
        {
            new(new DateOnly(2026, 12, 20), models.Sum(m => m.Requests),
                models.Sum(m => m.InputTokens), models.Sum(m => m.OutputTokens),
                models.Sum(m => m.CacheTokens), models.Sum(m => m.CostUsd), models)
        };
        var billing = new FakeBillingProvider(new UserUsageStatsInfo(
            0, 0, 0, 0, 0m, [], buckets));
        var model = CreateModel(billing, new FakeAuthProvider(), "user-1", "User");

        await model.OnGetAsync(userId: null);

        var today = model.HeatmapDays[^1];
        today.TooltipModels.Should().HaveCount(8);
        today.TooltipModels.Select(m => m.ModelId).Should().Equal(
            "model-10", "model-09", "model-08", "model-07", "model-06", "model-05", "model-04", "model-03");
        today.HiddenModelCount.Should().Be(2);
        today.HiddenRequests.Should().Be(3); // model-02 + model-01
        today.HiddenCostUsd.Should().Be(0.03m);

        (today.TooltipModels.Sum(m => m.Requests) + today.HiddenRequests).Should().Be(today.Requests);
        (today.TooltipModels.Sum(m => m.CostUsd) + today.HiddenCostUsd).Should().Be(today.CostUsd);
        today.Level.Should().Be(4);
        model.StreakDays.Should().Be(1);
    }

    [Fact]
    public async Task OnGet_HeatmapStreak_CountsConsecutiveActiveDaysEndingToday()
    {
        var buckets = new List<DailyTokenUsageBucketInfo>();
        foreach (var date in new[]
                 {
                     new DateOnly(2026, 12, 15),
                     new DateOnly(2026, 12, 18),
                     new DateOnly(2026, 12, 19),
                     new DateOnly(2026, 12, 20)
                 })
        {
            buckets.Add(new DailyTokenUsageBucketInfo(date, 1, 100, 10, 0, 0.01m,
                [new DailyModelUsageInfo("m", 1, 100, 10, 0, 0.01m)]));
        }
        var billing = new FakeBillingProvider(new UserUsageStatsInfo(4, 400, 40, 0, 0.04m, [], buckets));
        var model = CreateModel(billing, new FakeAuthProvider(), "user-1", "User");

        await model.OnGetAsync(userId: null);

        // 15 декабря разорван пустыми 16–17, серия на конец периода = 18, 19, 20.
        model.StreakDays.Should().Be(3);
        model.ActiveDaysCount.Should().Be(4);
    }

    [Fact]
    public async Task OnGet_BillingFailure_RendersErrorInsteadOfThrowing()
    {
        var billing = new FakeBillingProvider(CreateStats()) { Failure = new InvalidOperationException("billing down") };
        var model = CreateModel(billing, new FakeAuthProvider(), "user-1", "User");

        var result = await model.OnGetAsync(userId: null);

        result.Should().BeOfType<PageResult>();
        model.HasLoadError.Should().BeTrue();
        model.LoadErrorDetail.Should().Be("billing down");
        model.Stats.Should().BeNull();
        model.HttpContext.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
    }

    [Fact]
    public async Task OnGet_AuthFailureWhileResolvingAdminTarget_RendersErrorInsteadOfThrowing()
    {
        var billing = new FakeBillingProvider(CreateStats());
        var auth = new FakeAuthProvider { Failure = new InvalidOperationException("auth down") };
        var model = CreateModel(billing, auth, "admin-1", "Admin");

        var result = await model.OnGetAsync(userId: "user-2");

        result.Should().BeOfType<PageResult>();
        model.HasLoadError.Should().BeTrue();
        model.LoadErrorDetail.Should().Be("auth down");
        model.Stats.Should().BeNull();
        model.HttpContext.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
    }

    private static UserUsageStatsInfo CreateStats()
    {
        var models = new List<ActivityModelSummaryInfo>
        {
            new("model-a", 3, 600, 60, 100, 0.3m),
            new("model-b", 2, 400, 40, 100, 0.2m)
        };
        var buckets = new List<DailyTokenUsageBucketInfo>
        {
            new(new DateOnly(2026, 12, 17), 5, 1_000, 100, 200, 0.5m,
            [
                new DailyModelUsageInfo("model-a", 3, 600, 60, 100, 0.3m),
                new DailyModelUsageInfo("model-b", 2, 400, 40, 100, 0.2m)
            ])
        };
        return new UserUsageStatsInfo(5, 1_000, 100, 200, 0.5m, models, buckets);
    }

    private static StatsModel CreateModel(
        BillingProvider billing, AuthProvider auth, string userId, string role)
    {
        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, userId),
                new Claim(ClaimTypes.Role, role)
            ], "test");
        var model = new StatsModel(billing, auth, new FixedTimeProvider(FixedNow));
        model.PageContext = new PageContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(identity)
            }
        };
        return model;
    }

    internal sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    internal sealed class FakeAuthProvider : AuthProvider
    {
        private readonly UserInfo? _user;
        public int Calls { get; private set; }
        public Exception? Failure { get; set; }

        public FakeAuthProvider(UserInfo? user = null) : base(client: default!) => _user = user;

        public override Task<UserInfo?> GetUserAsync(string userId, CancellationToken cancellationToken = default)
        {
            Calls++;
            if (Failure is not null) throw Failure;
            return Task.FromResult(_user);
        }
    }

    internal sealed class FakeBillingProvider : BillingProvider
    {
        private readonly UserUsageStatsInfo? _stats;
        public int Calls { get; private set; }
        public Exception? Failure { get; set; }
        public string? LastUserId { get; private set; }
        public DateTimeOffset? LastSummaryFrom { get; private set; }
        public DateTimeOffset? LastSummaryTo { get; private set; }
        public DateTimeOffset? LastHeatmapFrom { get; private set; }
        public DateTimeOffset? LastHeatmapTo { get; private set; }

        public FakeBillingProvider(UserUsageStatsInfo? stats) : base(client: default!) => _stats = stats;

        public override Task<UserUsageStatsInfo> GetUserUsageStatsAsync(
            string userId,
            DateTimeOffset summaryFromUtc,
            DateTimeOffset summaryToUtc,
            DateTimeOffset heatmapFromUtc,
            DateTimeOffset heatmapToUtc,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            LastUserId = userId;
            LastSummaryFrom = summaryFromUtc;
            LastSummaryTo = summaryToUtc;
            LastHeatmapFrom = heatmapFromUtc;
            LastHeatmapTo = heatmapToUtc;
            if (Failure is not null) throw Failure;
            return Task.FromResult(_stats!);
        }
    }
}
