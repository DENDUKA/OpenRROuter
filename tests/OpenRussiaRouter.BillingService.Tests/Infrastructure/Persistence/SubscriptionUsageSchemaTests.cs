using Dapper;
using FluentAssertions;
using Npgsql;

namespace OpenRussiaRouter.BillingService.Tests.Infrastructure.Persistence;

public sealed class SubscriptionUsageSchemaTests
{
    private const string InsertUsageSql =
        """
        insert into billing.subscription_usage (
            usage_history_id, node_id, connection_id, provider, model,
            tokens_input, tokens_output, tokens_cache_read,
            success, usage_provenance, timestamp_utc
        ) values (
            @UsageHistoryId, @NodeId, @ConnectionId, @Provider, @Model,
            @TokensInput, @TokensOutput, @TokensCacheRead,
            @Success, @UsageProvenance, @TimestampUtc
        )
        on conflict (usage_history_id) do nothing;
        """;

    [Fact]
    [Trait("Category", "PostgreSQL")]
    public async Task SubscriptionUsage_DeduplicatesByNodeRowId()
    {
        await using var database = await PostgresTestDatabase.StartAsync();
        if (database is null) return;
        // Накатываем только 035: она самодостаточна (создаёт схему billing и свои таблицы),
        // а 032/034 падают на чистой тестовой БД (FK model_prices -> model_providers).
        database.ApplyMigrationFile("035_subscription_usage.sql");

        await using var connection = new NpgsqlConnection(database.ConnectionString);
        const long usageHistoryId = 9000000001;
        await connection.ExecuteAsync(InsertUsageSql, UsageRow(usageHistoryId));
        await connection.ExecuteAsync(InsertUsageSql, UsageRow(usageHistoryId));

        var count = await connection.ExecuteScalarAsync<long>(
            "select count(*) from billing.subscription_usage where usage_history_id = @Id;",
            new { Id = usageHistoryId });

        count.Should().Be(1);
    }

    [Fact]
    [Trait("Category", "PostgreSQL")]
    public async Task SubscriptionUsage_RejectsUnknownProvenance()
    {
        await using var database = await PostgresTestDatabase.StartAsync();
        if (database is null) return;
        // Накатываем только 035: она самодостаточна (создаёт схему billing и свои таблицы),
        // а 032/034 падают на чистой тестовой БД (FK model_prices -> model_providers).
        database.ApplyMigrationFile("035_subscription_usage.sql");

        await using var connection = new NpgsqlConnection(database.ConnectionString);

        var act = async () => await connection.ExecuteAsync(
            InsertUsageSql, UsageRow(9000000002, usageProvenance: "nonsense"));

        await act.Should().ThrowAsync<PostgresException>();
    }

    [Fact]
    [Trait("Category", "PostgreSQL")]
    public async Task SubscriptionUsage_RejectsNegativeTokens()
    {
        await using var database = await PostgresTestDatabase.StartAsync();
        if (database is null) return;
        // Накатываем только 035: она самодостаточна (создаёт схему billing и свои таблицы),
        // а 032/034 падают на чистой тестовой БД (FK model_prices -> model_providers).
        database.ApplyMigrationFile("035_subscription_usage.sql");

        await using var connection = new NpgsqlConnection(database.ConnectionString);

        var act = async () => await connection.ExecuteAsync(
            InsertUsageSql, UsageRow(9000000003, tokensInput: -1));

        await act.Should().ThrowAsync<PostgresException>();
    }

    [Fact]
    [Trait("Category", "PostgreSQL")]
    public async Task QuotaSnapshots_RejectPercentOutsideRange()
    {
        await using var database = await PostgresTestDatabase.StartAsync();
        if (database is null) return;
        // Накатываем только 035: она самодостаточна (создаёт схему billing и свои таблицы),
        // а 032/034 падают на чистой тестовой БД (FK model_prices -> model_providers).
        database.ApplyMigrationFile("035_subscription_usage.sql");

        await using var connection = new NpgsqlConnection(database.ConnectionString);

        var act = async () => await connection.ExecuteAsync(
            """
            insert into billing.subscription_quota_snapshots (connection_id, window_key, remaining_percent)
            values ('conn-1', 'window-5h', 150);
            """);

        await act.Should().ThrowAsync<PostgresException>();
    }

    [Fact]
    [Trait("Category", "PostgreSQL")]
    public async Task QuotaSnapshots_AcceptFractionalPercent()
    {
        await using var database = await PostgresTestDatabase.StartAsync();
        if (database is null) return;
        // Накатываем только 035: она самодостаточна (создаёт схему billing и свои таблицы),
        // а 032/034 падают на чистой тестовой БД (FK model_prices -> model_providers).
        database.ApplyMigrationFile("035_subscription_usage.sql");

        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.ExecuteAsync(
            """
            insert into billing.subscription_quota_snapshots (connection_id, window_key, remaining_percent)
            values ('conn-1', 'window-5h', 22.5);
            """);

        var stored = await connection.ExecuteScalarAsync<decimal>(
            "select remaining_percent from billing.subscription_quota_snapshots where connection_id = 'conn-1' and window_key = 'window-5h';");

        stored.Should().Be(22.5m);
    }

    [Fact]
    [Trait("Category", "PostgreSQL")]
    public async Task UsageCollectionCursor_UpsertAdvancesWatermark()
    {
        await using var database = await PostgresTestDatabase.StartAsync();
        if (database is null) return;
        // Накатываем только 035: она самодостаточна (создаёт схему billing и свои таблицы),
        // а 032/034 падают на чистой тестовой БД (FK model_prices -> model_providers).
        database.ApplyMigrationFile("035_subscription_usage.sql");

        await using var connection = new NpgsqlConnection(database.ConnectionString);
        const string upsert =
            """
            insert into billing.usage_collection_cursor (node_id, watermark_utc)
            values (@NodeId, @WatermarkUtc)
            on conflict (node_id) do update
                set watermark_utc = greatest(billing.usage_collection_cursor.watermark_utc, excluded.watermark_utc),
                    updated_at_utc = now();
            """;

        var newer = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        var older = newer.AddHours(-5);
        await connection.ExecuteAsync(upsert, new { NodeId = "node-1", WatermarkUtc = newer });
        await connection.ExecuteAsync(upsert, new { NodeId = "node-1", WatermarkUtc = older });

        var watermark = await connection.ExecuteScalarAsync<DateTime>(
            "select watermark_utc from billing.usage_collection_cursor where node_id = 'node-1';");

        new DateTimeOffset(watermark, TimeSpan.Zero).Should().Be(newer);
    }

    private static object UsageRow(
        long usageHistoryId,
        long tokensInput = 10,
        string usageProvenance = "reported")
        => new
        {
            UsageHistoryId = usageHistoryId,
            NodeId = "node-1",
            ConnectionId = "conn-1",
            Provider = "minimax",
            Model = "abab6.5s-chat",
            TokensInput = tokensInput,
            TokensOutput = 20L,
            TokensCacheRead = 0L,
            Success = true,
            UsageProvenance = usageProvenance,
            TimestampUtc = new DateTimeOffset(2026, 12, 9, 11, 0, 0, TimeSpan.Zero)
        };
}
