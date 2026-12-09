using System.ComponentModel.DataAnnotations;

namespace OpenRussiaRouter.CollectorService.Application.Usage;

public sealed class UsageCollectorOptions
{
    [Range(typeof(TimeSpan), "00:00:30", "01:00:00")]
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMinutes(2);

    [Range(1, 10000)]
    public int BatchSize { get; set; } = 1000;

    /// <summary>На сколько назад начинать, если watermark ещё не задан.</summary>
    [Range(typeof(TimeSpan), "00:01:00", "30.00:00:00")]
    public TimeSpan InitialLookback { get; set; } = TimeSpan.FromDays(30);
}
