using System.Net;

namespace OpenRussiaRouter.WebApp.Tests;

public sealed class StatsHeatmapScriptTests(WebAppFactory factory) : IClassFixture<WebAppFactory>
{
    [Fact]
    public async Task StatsHeatmapScript_TouchTapDoesNotGetClosedByCompatibilityMouseLeaveAsync()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/js/stats-heatmap.js");
        var script = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // Наведение идёт через Pointer Events и игнорирует touch: браузерный mouseleave,
        // синтезированный после тапа, раньше сразу скрывал тултип.
        Assert.Contains("if (window.PointerEvent)", script, StringComparison.Ordinal);
        Assert.Contains("cell.addEventListener('pointerenter'", script, StringComparison.Ordinal);
        Assert.Contains("cell.addEventListener('pointerleave'", script, StringComparison.Ordinal);
        Assert.Contains("if (e.pointerType === 'touch') return;", script, StringComparison.Ordinal);
        Assert.Equal(2, script.Split("if (e.pointerType === 'touch') return;", StringSplitOptions.None).Length - 1);
        // Касание и клавиатура открывают тултип независимо от hover.
        Assert.Contains("cell.addEventListener('focus'", script, StringComparison.Ordinal);
        Assert.Contains("cell.addEventListener('click'", script, StringComparison.Ordinal);
        Assert.Contains("e.key === 'Escape'", script, StringComparison.Ordinal);
        Assert.Contains("e.target.closest('.st-hm-cell[data-day-index]')", script, StringComparison.Ordinal);
    }
}
