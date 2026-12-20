using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using OpenRussiaRouter.WebApp.Services.Auth;
using OpenRussiaRouter.WebApp.Services.Billing;
using OpenRussiaRouter.WebApp.Services.State;

namespace OpenRussiaRouter.WebApp.Pages.Workspace;

/// <summary>
/// Личная статистика пользователя (/workspace/stats) и просмотр статистики другим
/// пользователем администратором (/workspace/stats/{userId}). Данные приходят из
/// BillingService.GetUserUsageStats по userId — расход по удалённым и отключённым
/// API-ключам тоже попадает в статистику.
/// </summary>
[Authorize]
public class StatsModel : PageModelBase
{
    public const int HeatmapDayCount = 30;
    public const string DefaultPeriod = "30d";

    private const int TooltipModelLimit = 8;

    private readonly BillingProvider _billingClient;
    private readonly AuthProvider _authClient;
    private readonly TimeProvider _timeProvider;

    public StatsModel(BillingProvider billingProvider, AuthProvider authProvider, TimeProvider timeProvider)
    {
        _billingClient = billingProvider;
        _authClient = authProvider;
        _timeProvider = timeProvider;
    }

    [BindProperty(SupportsGet = true, Name = "period")]
    public string Period { get; set; } = DefaultPeriod;

    public bool IsNotFound { get; private set; }
    public bool IsForbidden { get; private set; }
    public bool IsAdminView { get; private set; }
    public string TargetUserId { get; private set; } = string.Empty;
    public UserInfo? TargetUser { get; private set; }

    public UserUsageStatsInfo? Stats { get; private set; }
    public IReadOnlyList<ActivityModelSummaryInfo> Models { get; private set; } = [];
    public IReadOnlyList<HeatmapDayView> HeatmapDays { get; private set; } = [];
    public IReadOnlyList<HeatmapWeekView> HeatmapWeeks { get; private set; } = [];

    public DateOnly HeatmapStartDate { get; private set; }
    public DateOnly HeatmapEndDate { get; private set; }
    public DateTimeOffset HeatmapFromUtc { get; private set; }
    public DateTimeOffset HeatmapToUtc { get; private set; }
    public DateTimeOffset SummaryFromUtc { get; private set; }
    public DateTimeOffset SummaryToUtc { get; private set; }

    public int ActiveDaysCount { get; private set; }
    public HeatmapDayView? PeakDay { get; private set; }
    public long PeakDayTokens { get; private set; }
    public long AvgActiveTokens { get; private set; }
    public int StreakDays { get; private set; }

    /// <summary>Текст ошибки загрузки для понятного сообщения на странице (без 500).</summary>
    public string? LoadErrorDetail { get; private set; }

    public bool HasLoadError => LoadErrorDetail is not null;

    /// <summary>Всего токенов = вход + выход; кэш уже входит во входные и не прибавляется повторно.</summary>
    public long TotalTokens => Stats is null ? 0 : Stats.TotalInputTokens + Stats.TotalOutputTokens;

    public string PeriodFormAction => IsAdminView
        ? $"/workspace/stats/{Uri.EscapeDataString(TargetUserId)}"
        : "/workspace/stats";

    public async Task<IActionResult> OnGetAsync(string? userId)
    {
        Period = NormalizePeriod(Period);

        var currentUserId = User.GetUserId();
        var requestedUserId = string.IsNullOrWhiteSpace(userId) ? currentUserId : userId.Trim();
        TargetUserId = requestedUserId;

        if (!string.Equals(requestedUserId, currentUserId, StringComparison.Ordinal))
        {
            if (CurrentUser?.IsAdmin != true)
            {
                IsForbidden = true;
                Response.StatusCode = StatusCodes.Status403Forbidden;
                return Page();
            }

            try
            {
                TargetUser = await _authClient.GetUserAsync(requestedUserId, HttpContext.RequestAborted);
            }
            catch (Exception ex)
            {
                LoadErrorDetail = ex.Message;
                return Page();
            }

            if (TargetUser == null)
            {
                IsNotFound = true;
                Response.StatusCode = StatusCodes.Status404NotFound;
                return Page();
            }

            IsAdminView = true;
        }

        try
        {
            var nowUtc = _timeProvider.GetUtcNow();
            var (summaryFrom, summaryTo) = ResolveSummaryRange(Period, nowUtc);
            var (startDate, endDate, heatmapFrom, heatmapTo) = ResolveHeatmapRange(nowUtc);

            SummaryFromUtc = summaryFrom;
            SummaryToUtc = summaryTo;
            HeatmapFromUtc = heatmapFrom;
            HeatmapToUtc = heatmapTo;
            HeatmapStartDate = startDate;
            HeatmapEndDate = endDate;

            Stats = await _billingClient.GetUserUsageStatsAsync(
                requestedUserId,
                summaryFrom,
                summaryTo,
                heatmapFrom,
                heatmapTo,
                HttpContext.RequestAborted);
            Models = Stats.Models;
            BuildHeatmap(Stats, startDate, endDate);
        }
        catch (Exception ex)
        {
            LoadErrorDetail = ex.Message;
        }

        return Page();
    }

    public static string NormalizePeriod(string? period) => period switch
    {
        "1d" => "1d",
        "7d" => "7d",
        "30d" => "30d",
        _ => DefaultPeriod
    };

    /// <summary>
    /// Окно сводки и таблицы «По моделям»: 1d = последние 24 ч, 7d = 7 суток, 30d = 30 суток
    /// (границы включительно, UTC, now-… .. now).
    /// </summary>
    public static (DateTimeOffset FromUtc, DateTimeOffset ToUtc) ResolveSummaryRange(string? period, DateTimeOffset nowUtc)
    {
        var normalized = NormalizePeriod(period);
        var from = normalized switch
        {
            "1d" => nowUtc.AddDays(-1),
            "7d" => nowUtc.AddDays(-7),
            _ => nowUtc.AddDays(-30)
        };
        return (from, nowUtc);
    }

    /// <summary>
    /// Heatmap всегда показывает последние 30 календарных дней UTC (включая сегодня) и не
    /// зависит от выбранного периода. Начало — 00:00 UTC самого раннего дня окна.
    /// </summary>
    public static (DateOnly StartDate, DateOnly EndDate, DateTimeOffset FromUtc, DateTimeOffset ToUtc) ResolveHeatmapRange(DateTimeOffset nowUtc)
    {
        var endDate = DateOnly.FromDateTime(nowUtc.UtcDateTime);
        var startDate = endDate.AddDays(-(HeatmapDayCount - 1));
        var fromUtc = new DateTimeOffset(startDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        return (startDate, endDate, fromUtc, nowUtc);
    }

    public static string FormatInt(long value) => value.ToString("N0", CultureInfo.CurrentCulture);

    public static string FormatCost(decimal value) => value.ToString("N4", CultureInfo.CurrentCulture) + " $";

    public string FormatDateLong(DateOnly date)
    {
        var culture = CultureInfo.CurrentUICulture;
        return culture.TwoLetterISOLanguageName == "ru"
            ? $"{date.Day} {MonthName(date.Month, culture)} {date.Year}"
            : $"{MonthName(date.Month, culture)} {date.Day}, {date.Year}";
    }

    public string FormatDateWithWeekday(DateOnly date)
    {
        var culture = CultureInfo.CurrentUICulture;
        var isRu = culture.TwoLetterISOLanguageName == "ru";
        var weekday = culture.DateTimeFormat.GetAbbreviatedDayName(date.DayOfWeek).TrimEnd('.');
        // В русской дате день недели идёт после числа и пишется со строчной; в английской
        // он открывает строку, поэтому сохраняет заглавную букву («Sat, November 21, 2026»).
        if (isRu) weekday = weekday.ToLower(culture);
        return isRu
            ? $"{FormatDateLong(date)}, {weekday}"
            : $"{weekday}, {FormatDateLong(date)}";
    }

    public string FormatDayMonth(DateOnly date)
    {
        var culture = CultureInfo.CurrentUICulture;
        var isRu = culture.TwoLetterISOLanguageName == "ru";
        var abbr = (isRu
            ? culture.DateTimeFormat.AbbreviatedMonthGenitiveNames[date.Month - 1]
            : culture.DateTimeFormat.AbbreviatedMonthNames[date.Month - 1]).TrimEnd('.');
        return isRu ? $"{date.Day} {abbr}" : $"{abbr} {date.Day}";
    }

    public string FormatHeatmapRange()
    {
        var isRu = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru";
        var start = FormatDayMonth(HeatmapStartDate);
        var end = FormatDayMonth(HeatmapEndDate);
        return isRu
            ? $"{start} — {end} {HeatmapEndDate.Year}"
            : $"{start} — {end}, {HeatmapEndDate.Year}";
    }

    public static IReadOnlyList<string> GetWeekdayHeaders()
    {
        var culture = CultureInfo.CurrentUICulture;
        var headers = new string[7];
        for (var i = 0; i < 7; i++)
        {
            // Понедельник = 1 … воскресенье = 0.
            var dayOfWeek = (DayOfWeek)((i + 1) % 7);
            var name = culture.DateTimeFormat.GetAbbreviatedDayName(dayOfWeek).TrimEnd('.');
            if (name.Length > 0)
            {
                name = char.ToUpper(name[0], culture) + name[1..];
            }
            headers[i] = name;
        }
        return headers;
    }

    private static string MonthName(int month, CultureInfo culture) =>
        culture.TwoLetterISOLanguageName == "ru"
            ? culture.DateTimeFormat.MonthGenitiveNames[month - 1]
            : culture.DateTimeFormat.MonthNames[month - 1];

    private static int LevelFor(long tokens, long maxTokens)
    {
        if (tokens <= 0 || maxTokens <= 0) return 0;
        var ratio = (double)tokens / maxTokens;
        if (ratio < 0.25) return 1;
        if (ratio < 0.50) return 2;
        if (ratio < 0.75) return 3;
        return 4;
    }

    private void BuildHeatmap(UserUsageStatsInfo stats, DateOnly startDate, DateOnly endDate)
    {
        var bucketsByDate = stats.DailyBuckets
            .GroupBy(b => b.Date)
            .ToDictionary(g => g.Key, g => g.First());

        var days = new List<HeatmapDayView>(HeatmapDayCount);
        for (var i = 0; i < HeatmapDayCount; i++)
        {
            var date = startDate.AddDays(i);
            bucketsByDate.TryGetValue(date, out var bucket);

            var orderedModels = (bucket?.Models ?? [])
                .OrderByDescending(m => m.CostUsd)
                .ThenByDescending(m => m.Requests)
                .ThenBy(m => m.ModelId, StringComparer.Ordinal)
                .ToList();
            var tooltipModels = orderedModels.Take(TooltipModelLimit).ToList();
            var hidden = orderedModels.Skip(TooltipModelLimit).ToList();

            var requests = bucket?.Requests ?? 0;
            var inputTokens = bucket?.InputTokens ?? 0;
            var outputTokens = bucket?.OutputTokens ?? 0;
            var cacheTokens = bucket?.CacheTokens ?? 0;
            var costUsd = bucket?.CostUsd ?? 0m;

            days.Add(new HeatmapDayView(
                i,
                date,
                requests,
                inputTokens,
                outputTokens,
                cacheTokens,
                costUsd,
                Level: 0,
                IsToday: date == endDate,
                HasUsage: requests > 0 || inputTokens + outputTokens > 0,
                tooltipModels,
                hidden.Count,
                hidden.Sum(m => m.Requests),
                hidden.Sum(m => m.CostUsd)));
        }

        var maxTokens = days.Count == 0 ? 0 : days.Max(d => d.TotalTokens);
        HeatmapDays = days
            .Select(d => d with { Level = LevelFor(d.TotalTokens, maxTokens) })
            .ToArray();

        ActiveDaysCount = HeatmapDays.Count(d => d.TotalTokens > 0);
        var totalTokens = HeatmapDays.Sum(d => d.TotalTokens);
        PeakDay = maxTokens > 0 ? HeatmapDays.First(d => d.TotalTokens == maxTokens) : null;
        PeakDayTokens = maxTokens;
        AvgActiveTokens = ActiveDaysCount > 0
            ? (long)Math.Round((double)totalTokens / ActiveDaysCount, MidpointRounding.AwayFromZero)
            : 0;

        var streak = 0;
        for (var i = HeatmapDays.Count - 1; i >= 0 && HeatmapDays[i].TotalTokens > 0; i--)
        {
            streak++;
        }
        StreakDays = streak;

        HeatmapWeeks = BuildWeeks(HeatmapDays, startDate);
    }

    private static IReadOnlyList<HeatmapWeekView> BuildWeeks(IReadOnlyList<HeatmapDayView> days, DateOnly startDate)
    {
        var slots = new List<HeatmapDayView?>();
        var leading = ((int)startDate.DayOfWeek + 6) % 7; // Пн = 0 … Вс = 6
        for (var i = 0; i < leading; i++) slots.Add(null);
        slots.AddRange(days);
        while (slots.Count % 7 != 0) slots.Add(null);

        var weeks = new List<HeatmapWeekView>(slots.Count / 7);
        var seenMonth = -1;
        for (var row = 0; row < slots.Count; row += 7)
        {
            var weekSlots = slots.GetRange(row, 7);
            var firstValidIndex = -1;
            var monthStartIndex = -1;
            foreach (var slot in weekSlots)
            {
                if (slot is null) continue;
                if (firstValidIndex < 0) firstValidIndex = slot.Index;
                if (slot.Date.Day == 1) monthStartIndex = slot.Index;
            }
            if (firstValidIndex < 0) continue;

            var labelIndex = monthStartIndex >= 0 ? monthStartIndex : firstValidIndex;
            var labelDate = days[labelIndex].Date;
            var isNewMonth = labelDate.Month != seenMonth || monthStartIndex >= 0;
            seenMonth = labelDate.Month;

            weeks.Add(new HeatmapWeekView(labelDate, isNewMonth, weekSlots));
        }

        return weeks;
    }
}

/// <summary>Один квадратик heatmap (день UTC) и его содержимое для тултипа.</summary>
public sealed record HeatmapDayView(
    int Index,
    DateOnly Date,
    long Requests,
    long InputTokens,
    long OutputTokens,
    long CacheTokens,
    decimal CostUsd,
    int Level,
    bool IsToday,
    bool HasUsage,
    IReadOnlyList<DailyModelUsageInfo> TooltipModels,
    int HiddenModelCount,
    long HiddenRequests,
    decimal HiddenCostUsd)
{
    /// <summary>Всего токенов = вход + выход (кэш уже входит во входные).</summary>
    public long TotalTokens => InputTokens + OutputTokens;
}

/// <summary>Строка недели календарной сетки heatmap (Пн–Вс) с меткой месяца.</summary>
public sealed record HeatmapWeekView(
    DateOnly LabelDate,
    bool IsMonthLabel,
    IReadOnlyList<HeatmapDayView?> Slots);
