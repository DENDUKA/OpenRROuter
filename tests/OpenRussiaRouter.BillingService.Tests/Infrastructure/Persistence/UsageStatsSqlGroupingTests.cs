using System.Text.RegularExpressions;
using FluentAssertions;

namespace OpenRussiaRouter.BillingService.Tests.Infrastructure.Persistence;

/// <summary>
/// SQL-text guard for <c>BillingRepository.GetUserUsageStatsAsync</c>. The PostgreSQL
/// integration test (<c>GetUserUsageStatsAsync_GroupsByUtcDateAndModel</c>) needs Docker and
/// silently skips without it; exactly in that situation an invalid daily SELECT slipped into
/// production and PostgreSQL rejected <c>/workspace/stats</c> with 42803 ("column
/// created_at_utc must appear in the GROUP BY clause"). These tests need no database and fail
/// as soon as the date expression in the third SELECT stops matching its GROUP BY expression.
/// </summary>
public sealed class UsageStatsSqlGroupingTests
{
    [Fact]
    public void DailySelect_DateExpression_MatchesGroupByExpression()
    {
        var (_, sql) = LoadRepository();
        var statements = SplitStatements(sql);
        var dailySql = statements[2];

        var toCharMatch = Regex.Match(dailySql, @"\bto_char\s*\(", RegexOptions.IgnoreCase);
        toCharMatch.Success.Should().BeTrue("the daily SELECT must format the UTC calendar date with to_char");
        var (selectDateExpression, toCharCloseIndex) = ExtractToCharFirstArgument(dailySql, toCharMatch.Index);

        var afterToChar = dailySql[(toCharCloseIndex + 1)..];
        Regex.IsMatch(afterToChar, @"^\s+as\s+Date\b", RegexOptions.IgnoreCase)
            .Should().BeTrue("the formatted date must stay mapped to the Dapper column alias 'Date'");
        dailySql[toCharMatch.Index..(toCharCloseIndex + 1)]
            .Should().Contain("'YYYY-MM-DD'", "Dapper parses Date with DateOnly.ParseExact(row.Date, \"yyyy-MM-dd\")");
        selectDateExpression.Should().Contain("created_at_utc");
        selectDateExpression.Should().Contain("UTC");

        var groupByMatch = Regex.Match(dailySql, @"\bgroup\s+by\b", RegexOptions.IgnoreCase);
        groupByMatch.Success.Should().BeTrue("the daily SELECT is aggregated per UTC date and model");
        var orderByMatch = Regex.Match(dailySql, @"\border\s+by\b", RegexOptions.IgnoreCase);
        orderByMatch.Success.Should().BeTrue();
        orderByMatch.Index.Should().BeGreaterThan(groupByMatch.Index);

        var groupByExpressions = SplitTopLevelCommas(
                dailySql[(groupByMatch.Index + groupByMatch.Length)..orderByMatch.Index])
            .Select(Normalize)
            .ToArray();

        groupByExpressions.Should().HaveCount(2, "the daily SELECT groups by calendar date and model_id");
        groupByExpressions.Should().Contain(
            Normalize(selectDateExpression),
            "PostgreSQL 42803 is raised unless the SELECT date expression is grouped by the identical expression");
        groupByExpressions.Should().Contain("model_id");
    }

    [Fact]
    public void DailySelect_KeepsOrderingAndDapperMapping()
    {
        var (source, sql) = LoadRepository();
        var statements = SplitStatements(sql);
        statements.Should().HaveCount(3, "GetUserUsageStatsAsync runs three SELECTs in one QueryMultipleAsync batch");

        var normalizedSql = Regex.Replace(statements[2], @"\s+", " ").Trim().ToLowerInvariant();
        normalizedSql.Should().Contain("order by date asc, costusd desc, requests desc, modelid asc");

        source.Should().Contain(
            "DateOnly.ParseExact(row.Date, \"yyyy-MM-dd\", CultureInfo.InvariantCulture)",
            "daily buckets are parsed from the YYYY-MM-DD Date column the SQL formats");
    }

    private static string[] SplitStatements(string sql) =>
        sql.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static (string FirstArgument, int CloseIndex) ExtractToCharFirstArgument(string sql, int toCharIndex)
    {
        var openIndex = sql.IndexOf('(', toCharIndex);
        openIndex.Should().BeGreaterThan(toCharIndex);

        var depth = 0;
        var firstCommaIndex = -1;
        for (var i = openIndex; i < sql.Length; i++)
        {
            switch (sql[i])
            {
                case '(':
                    depth++;
                    break;
                case ')':
                    depth--;
                    if (depth == 0)
                    {
                        firstCommaIndex.Should().BeGreaterThan(openIndex, "to_char must receive a format argument");
                        return (sql[(openIndex + 1)..firstCommaIndex], i);
                    }

                    break;
                case ',' when depth == 1 && firstCommaIndex < 0:
                    firstCommaIndex = i;
                    break;
            }
        }

        throw new InvalidOperationException("Unbalanced parentheses in to_char(...) of the daily SELECT.");
    }

    private static IEnumerable<string> SplitTopLevelCommas(string text)
    {
        var depth = 0;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '(':
                    depth++;
                    break;
                case ')':
                    depth--;
                    break;
                case ',' when depth == 0:
                    yield return text[start..i];
                    start = i + 1;
                    break;
            }
        }

        yield return text[start..];
    }

    private static string Normalize(string expression) =>
        Regex.Replace(expression, @"\s+", string.Empty).ToLowerInvariant();

    private static (string Source, string Sql) LoadRepository()
    {
        var path = Path.Combine(
            FindRepositoryRoot(),
            "src",
            "OpenRussiaRouter.BillingService",
            "Infrastructure",
            "Repository",
            "BillingRepository.Usage.cs");
        File.Exists(path).Should().BeTrue($"expected the repository implementation at {path}");

        var source = File.ReadAllText(path);
        var methodStart = source.IndexOf("GetUserUsageStatsAsync(", StringComparison.Ordinal);
        methodStart.Should().BeGreaterThan(-1, "GetUserUsageStatsAsync must exist in BillingRepository.Usage.cs");

        var openIndex = source.IndexOf("\"\"\"", methodStart, StringComparison.Ordinal);
        openIndex.Should().BeGreaterThan(-1, "GetUserUsageStatsAsync must hold its SQL in a raw string literal");
        var closeIndex = source.IndexOf("\"\"\"", openIndex + 3, StringComparison.Ordinal);
        closeIndex.Should().BeGreaterThan(openIndex);

        var sql = source[(openIndex + 3)..closeIndex];
        return (source, sql);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (directory.GetFiles("OpenRussiaRouter.sln").Length > 0)
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate the repository root from the test output directory.");
    }
}
