using System.Data;
using System.Globalization;
using Dapper;
using OpenRussiaRouter.BillingService.Application.Services;
using OpenRussiaRouter.BillingService.Application.Subscriptions;
using OpenRussiaRouter.BillingService.Domain.Entities;
using OpenRussiaRouter.BillingService.Infrastructure.Persistence;
using OpenRussiaRouter.BillingService.Domain;
using OpenRussiaRouter.BuildingBlocks.Money;

namespace OpenRussiaRouter.BillingService.Infrastructure.Repository;

public sealed partial class BillingRepository
{
    public async Task<UsageRecord?> GetUsageAsync(string requestId, CancellationToken ct = default)
    {
        using var connection = connectionFactory.CreateConnection();
        return await connection.QuerySingleOrDefaultAsync<UsageRecordEntity>(new CommandDefinition(
            UsageByRequestSql,
            new { RequestId = requestId },
            cancellationToken: ct)).ConfigureAwait(false) is { } entity
                ? BillingPersistenceMapper.ToDomain(entity)
                : null;
    }

    public async Task<(IReadOnlyCollection<UsageRecord> Items, bool HasMore)> ListUsageAsync(int limit, DateTimeOffset? afterCreatedAtUtc = null, string? afterRequestId = null, string? userId = null, CancellationToken ct = default)
    {
        using var connection = connectionFactory.CreateConnection();
        var conditions = new List<string>();
        var parameters = new DynamicParameters();
        parameters.Add("Limit", limit + 1);
        if (afterCreatedAtUtc.HasValue && !string.IsNullOrEmpty(afterRequestId))
        {
            conditions.Add("(created_at_utc, request_id) < (@AfterCreatedAtUtc, @AfterRequestId)");
            parameters.Add("AfterCreatedAtUtc", afterCreatedAtUtc.Value);
            parameters.Add("AfterRequestId", afterRequestId);
        }
        else if (afterCreatedAtUtc.HasValue)
        {
            conditions.Add("created_at_utc < @AfterCreatedAtUtc");
            parameters.Add("AfterCreatedAtUtc", afterCreatedAtUtc.Value);
        }
        if (userId != null)
        {
            conditions.Add("user_id = @UserId");
            parameters.Add("UserId", userId);
        }

        var whereClause = conditions.Count > 0
            ? "where " + string.Join(" and ", conditions) + "\n"
            : "";
        var items = (await connection.QueryAsync<UsageRecordEntity>(new CommandDefinition(
                UsageSelectSql + whereClause + "order by created_at_utc desc, request_id desc\nlimit @Limit;",
                parameters,
                cancellationToken: ct)).ConfigureAwait(false))
            .Select(BillingPersistenceMapper.ToDomain)
            .ToArray();

        var hasMore = items.Length > limit;
        if (hasMore) items = items.Take(limit).ToArray();
        return (items, hasMore);
    }

    public async Task<ActivityByTokenRecord> AddActivityByTokenAsync(ActivityByTokenRecord record, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        using var connection = connectionFactory.CreateConnection();
        return BillingPersistenceMapper.ToDomain(await connection.QueryFirstAsync<ActivityByTokenEntity>(new CommandDefinition(
            """
            with ins as (
                insert into billing.activity_by_token
                    (request_id, api_key_id, api_key_prefix, model_id, router_node_id,
                     input_tokens, output_tokens, cache_tokens, status, created_at_utc, completed_at_utc,
                     provider_name, provider_account)
                values
                    (@RequestId, @ApiKeyId, @ApiKeyPrefix, @ModelId, @RouterNodeId,
                     @InputTokens, @OutputTokens, @CacheTokens, @Status, @CreatedAtUtc, @CompletedAtUtc,
                     @ProviderName, @ProviderAccount)
                on conflict (request_id) do nothing
                returning *
            )
            select request_id as RequestId, api_key_id as ApiKeyId, api_key_prefix as ApiKeyPrefix,
                   model_id as ModelId, router_node_id as RouterNodeId,
                   input_tokens as InputTokens, output_tokens as OutputTokens, cache_tokens as CacheTokens,
                   null::numeric as CostAmount,
                   status as Status, created_at_utc as CreatedAtUtc, completed_at_utc as CompletedAtUtc,
                   provider_name as ProviderName, provider_account as ProviderAccount
            from ins
            union all
            select request_id as RequestId, api_key_id as ApiKeyId, api_key_prefix as ApiKeyPrefix,
                   model_id as ModelId, router_node_id as RouterNodeId,
                   input_tokens as InputTokens, output_tokens as OutputTokens, cache_tokens as CacheTokens,
                   null::numeric as CostAmount,
                   status as Status, created_at_utc as CreatedAtUtc, completed_at_utc as CompletedAtUtc,
                   provider_name as ProviderName, provider_account as ProviderAccount
            from billing.activity_by_token
            where request_id = @RequestId
              and not exists (select 1 from ins)
            limit 1;
            """,
            new
            {
                record.RequestId,
                record.ApiKeyId,
                record.ApiKeyPrefix,
                record.ModelId,
                record.RouterNodeId,
                record.Usage.InputTokens,
                record.Usage.OutputTokens,
                record.Usage.CacheTokens,
                record.Status,
                record.CreatedAtUtc,
                record.CompletedAtUtc,
                ProviderName = record.ProviderName ?? (object)DBNull.Value,
                ProviderAccount = record.ProviderAccount ?? (object)DBNull.Value
            },
            cancellationToken: ct)).ConfigureAwait(false));
    }

    public async Task<bool> RecordUsageWithTransactionAsync(ActivityByTokenRecord activity, UsageRecord? usage, LedgerEntry? ledgerEntry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(activity);

        var firstUsageDetected = false;
        using var connection = connectionFactory.CreateConnection();
        var npgsqlConn = (Npgsql.NpgsqlConnection)connection;
        await npgsqlConn.OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = await npgsqlConn.BeginTransactionAsync(ct).ConfigureAwait(false);

        await connection.ExecuteAsync(new CommandDefinition(
            """
            insert into billing.activity_by_token
                (request_id, api_key_id, api_key_prefix, model_id, router_node_id,
                 input_tokens, output_tokens, cache_tokens, status, created_at_utc, completed_at_utc,
                 provider_name, provider_account)
            values
                (@RequestId, @ApiKeyId, @ApiKeyPrefix, @ModelId, @RouterNodeId,
                 @InputTokens, @OutputTokens, @CacheTokens, @Status, @CreatedAtUtc, @CompletedAtUtc,
                 @ProviderName, @ProviderAccount)
            on conflict (request_id) do nothing;
            """,
            new
            {
                activity.RequestId,
                activity.ApiKeyId,
                activity.ApiKeyPrefix,
                activity.ModelId,
                activity.RouterNodeId,
                activity.Usage.InputTokens,
                activity.Usage.OutputTokens,
                activity.Usage.CacheTokens,
                activity.Status,
                activity.CreatedAtUtc,
                activity.CompletedAtUtc,
                ProviderName = activity.ProviderName ?? (object)DBNull.Value,
                ProviderAccount = activity.ProviderAccount ?? (object)DBNull.Value
            },
            transaction,
            cancellationToken: ct)).ConfigureAwait(false);

        if (usage is not null)
        {
            var insertedUsageId = await connection.ExecuteScalarAsync<string?>(new CommandDefinition(
                """
                insert into billing.usage_records
                    (request_id, user_id, api_key_id, model_id, price_version, router_node_id,
                     input_tokens, output_tokens, cache_tokens, cost_amount, cost_currency, status, created_at_utc,
                     provider_name, provider_account)
                values
                    (@RequestId, @UserId, @ApiKeyId, @ModelId, @PriceVersion, @RouterNodeId,
                     @InputTokens, @OutputTokens, @CacheTokens, @CostAmount, @CostCurrency, @Status, @CreatedAtUtc,
                     @ProviderName, @ProviderAccount)
                on conflict (request_id) do nothing
                returning request_id;
                """,
                new
                {
                    usage.RequestId,
                    usage.UserId,
                    usage.ApiKeyId,
                    usage.ModelId,
                    usage.PriceVersion,
                    usage.RouterNodeId,
                    usage.Usage.InputTokens,
                    usage.Usage.OutputTokens,
                    usage.Usage.CacheTokens,
                    CostAmount = usage.Cost.Amount,
                    CostCurrency = usage.Cost.Currency.ToString(),
                    usage.Status,
                    usage.CreatedAtUtc,
                    ProviderName = usage.ProviderName ?? (object)DBNull.Value,
                    ProviderAccount = usage.ProviderAccount ?? (object)DBNull.Value
                },
                transaction,
                cancellationToken: ct)).ConfigureAwait(false);

            if (insertedUsageId is not null)
            {
                var isFirstUsage = await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
                    """
                    select not exists (
                        select 1
                        from billing.usage_records
                        where user_id = @UserId and request_id <> @RequestId
                    );
                    """,
                    new { usage.UserId, usage.RequestId },
                    transaction,
                    cancellationToken: ct)).ConfigureAwait(false);

                if (isFirstUsage)
                {
                    firstUsageDetected = true;
                    await EnqueueYandexMetrikaOfflineConversionAsync(
                        connection,
                        transaction,
                        $"first_api_request:{usage.UserId}",
                        usage.UserId,
                        YandexMetrikaOfflineConversionTargets.FirstApiRequest,
                        usage.CreatedAtUtc,
                        price: null,
                        currency: null,
                        ct).ConfigureAwait(false);
                }
            }
        }

        if (ledgerEntry is not null)
        {
            // T-069: Four-step CTE ensures atomicity, idempotency and a balance that never
            // gets stuck positive-but-unspendable:
            // 1) target: read the current balance FOR UPDATE — concurrent charges of the same user
            //    serialize here and each one sees the balance left by the previous commit;
            //    without the lock two parallel requests both collect the same residual and the
            //    balance goes negative
            // 2) charge: cap the debit at the remaining balance (greatest(@Amount, -balance)) so
            //    the balance can never go negative and the residual is collected in full. The old
            //    "all-or-nothing" gate let a balance land on a tiny positive remainder that no
            //    charge could ever cover, so the pre-check (balance > 0) kept authorizing requests
            //    forever while no ledger entry was written (fail-open free usage).
            // 3) ledger: insert the (capped) entry; ON CONFLICT DO NOTHING makes it a no-op on
            //    an idempotent repeat
            // 4) balance: debit ONLY if ledger actually inserted a row (EXISTS check)
            //
            // This guarantees: (a) double-calling with the same requestId debits only once,
            // (b) the balance ends at exactly 0 when the charge exceeded the remainder, so the
            //     next ApiGateway pre-check returns InsufficientBalance instead of looping.
            var newBalance = await connection.ExecuteScalarAsync<decimal?>(new CommandDefinition(
                """
                with target as (
                    select balance_amount from billing.user_balances where user_id = @UserId
                    for update
                ),
                charge as (
                    select greatest(@Amount, -balance_amount) as amount from target
                ),
                ledger as (
                    insert into billing.ledger_entries
                        (id, user_id, type, amount, currency, idempotency_key, reason, created_at_utc, is_user_payment)
                    select @Id, @UserId, @Type, c.amount, @Currency, @IdempotencyKey, @Reason, @CreatedAtUtc, @IsUserPayment
                    from charge c
                    on conflict (idempotency_key) do nothing
                    returning id
                ),
                balance as (
                    update billing.user_balances
                    set balance_amount = balance_amount + (select amount from charge), updated_at_utc = now()
                    where user_id = @UserId and exists (select 1 from ledger)
                    returning balance_amount
                )
                select balance_amount from balance;
                """,
                new
                {
                    ledgerEntry.Id,
                    ledgerEntry.UserId,
                    Type = ledgerEntry.Type.ToString(),
                    ledgerEntry.Amount.Amount,
                    Currency = ledgerEntry.Amount.Currency.ToString(),
                    ledgerEntry.IdempotencyKey,
                    ledgerEntry.Reason,
                    ledgerEntry.CreatedAtUtc,
                    ledgerEntry.IsUserPayment
                },
                transaction,
                cancellationToken: ct)).ConfigureAwait(false);

            // T-069: newBalance is null when (a) balance was insufficient, or
            // (b) ledger insert conflicted (idempotent repeat). In both cases,
            // the caller should treat this as "no ledger entry created".
            if (!newBalance.HasValue)
            {
                ledgerEntry = null;
            }
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return firstUsageDetected;
    }

    public async Task<(IReadOnlyCollection<ActivityByTokenRecord> Items, bool HasMore, int TotalCount)> ListActivityByTokenAsync(
        IReadOnlyCollection<string> apiKeyIds,
        int limit,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        string? modelIdFilter = null,
        string? apiKeyIdFilter = null,
        DateTimeOffset? afterCreatedAtUtc = null,
        string? afterRequestId = null,
        CancellationToken ct = default)
    {
        if (apiKeyIds.Count == 0)
            return (Array.Empty<ActivityByTokenRecord>(), false, 0);

        using var connection = connectionFactory.CreateConnection();
        var parameters = new DynamicParameters();
        parameters.Add("ApiKeyIds", apiKeyIds.ToArray());
        parameters.Add("Limit", limit + 1);

        var conditions = new List<string> { "a.api_key_id = any(@ApiKeyIds)" };

        if (fromUtc.HasValue) { conditions.Add("a.created_at_utc >= @FromUtc"); parameters.Add("FromUtc", fromUtc.Value); }
        if (toUtc.HasValue) { conditions.Add("a.created_at_utc <= @ToUtc"); parameters.Add("ToUtc", toUtc.Value); }
        if (!string.IsNullOrEmpty(modelIdFilter)) { conditions.Add("a.model_id = @ModelIdFilter"); parameters.Add("ModelIdFilter", modelIdFilter); }
        if (!string.IsNullOrEmpty(apiKeyIdFilter)) { conditions.Add("a.api_key_id = @ApiKeyIdFilter"); parameters.Add("ApiKeyIdFilter", apiKeyIdFilter); }
        if (afterCreatedAtUtc.HasValue && !string.IsNullOrEmpty(afterRequestId))
        {
            conditions.Add("(a.created_at_utc, a.request_id) < (@AfterCreatedAtUtc, @AfterRequestId)");
            parameters.Add("AfterCreatedAtUtc", afterCreatedAtUtc.Value);
            parameters.Add("AfterRequestId", afterRequestId);
        }
        else if (afterCreatedAtUtc.HasValue)
        {
            conditions.Add("a.created_at_utc < @AfterCreatedAtUtc");
            parameters.Add("AfterCreatedAtUtc", afterCreatedAtUtc.Value);
        }

        var whereClause = "where " + string.Join(" and ", conditions);

        // T-067: Only run count(*) on first page (no cursor). On write-heavy
        // activity_by_token the full count scan is expensive on every pagination request.
        var isFirstPage = !afterCreatedAtUtc.HasValue;
        var multiSql = ActivityByTokenSelectSql +
            whereClause + "\n" +
            "order by a.created_at_utc desc, a.request_id desc\n" +
            "limit @Limit;\n";
        if (isFirstPage)
        {
            multiSql += $"select count(*) from billing.activity_by_token a {whereClause};";
        }

        using var multi = await connection.QueryMultipleAsync(new CommandDefinition(multiSql, parameters, cancellationToken: ct)).ConfigureAwait(false);

        var items = (await multi.ReadAsync<ActivityByTokenEntity>().ConfigureAwait(false))
            .Select(BillingPersistenceMapper.ToDomain)
            .ToArray();

        var totalCount = isFirstPage
            ? await multi.ReadSingleAsync<int>().ConfigureAwait(false)
            : -1;

        var hasMore = items.Length > limit;
        if (hasMore) items = items.Take(limit).ToArray();
        return (items, hasMore, totalCount);
    }

    public async Task<ActivitySummary> GetActivitySummaryAsync(
        IReadOnlyCollection<string> apiKeyIds,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        CancellationToken ct = default)
    {
        if (apiKeyIds.Count == 0)
            return new ActivitySummary(0, 0, 0, 0, MoneyAmount.Usd(0), [], []);

        using var connection = connectionFactory.CreateConnection();
        var parameters = new DynamicParameters();
        parameters.Add("ApiKeyIds", apiKeyIds.ToArray());

        var dateConditions = new List<string> { "a.api_key_id = any(@ApiKeyIds)" };
        if (fromUtc.HasValue) { dateConditions.Add("a.created_at_utc >= @FromUtc"); parameters.Add("FromUtc", fromUtc.Value); }
        if (toUtc.HasValue) { dateConditions.Add("a.created_at_utc <= @ToUtc"); parameters.Add("ToUtc", toUtc.Value); }
        var whereClause = "where " + string.Join(" and ", dateConditions);

        using var multi = await connection.QueryMultipleAsync(new CommandDefinition(
            $"""
            select
                count(*) as Requests,
                coalesce(sum(a.input_tokens), 0) as InputTokens,
                coalesce(sum(a.output_tokens), 0) as OutputTokens,
                coalesce(sum(a.cache_tokens), 0) as CacheTokens,
                coalesce(sum(u.cost_amount), 0) as CostUsd
            from billing.activity_by_token a
            left join billing.usage_records u on u.request_id = a.request_id
            {whereClause};

            select
                a.model_id as ModelId,
                count(*) as Requests,
                coalesce(sum(a.input_tokens), 0) as InputTokens,
                coalesce(sum(a.output_tokens), 0) as OutputTokens,
                coalesce(sum(a.cache_tokens), 0) as CacheTokens,
                coalesce(sum(u.cost_amount), 0) as CostUsd
            from billing.activity_by_token a
            left join billing.usage_records u on u.request_id = a.request_id
            {whereClause}
            group by a.model_id
            order by count(*) desc;

            select
                a.api_key_id as ApiKeyId,
                a.api_key_prefix as ApiKeyPrefix,
                count(*) as Requests,
                coalesce(sum(a.input_tokens), 0) as InputTokens,
                coalesce(sum(a.output_tokens), 0) as OutputTokens,
                coalesce(sum(a.cache_tokens), 0) as CacheTokens,
                coalesce(sum(u.cost_amount), 0) as CostUsd
            from billing.activity_by_token a
            left join billing.usage_records u on u.request_id = a.request_id
            {whereClause}
            group by a.api_key_id, a.api_key_prefix
            order by count(*) desc;
            """,
            parameters,
            cancellationToken: ct)).ConfigureAwait(false);

        var totals = await multi.ReadSingleAsync<(long Requests, long InputTokens, long OutputTokens, long CacheTokens, decimal CostUsd)>().ConfigureAwait(false);
        var models = (await multi.ReadAsync<ActivityModelSummaryEntity>().ConfigureAwait(false))
            .Select(e => new ActivityModelSummary(
                e.ModelId, e.Requests, e.InputTokens, e.OutputTokens, e.CacheTokens, MoneyAmount.Usd(e.CostUsd)))
            .ToList();
        var keys = (await multi.ReadAsync<ActivityKeySummaryEntity>().ConfigureAwait(false))
            .Select(e => new ActivityKeySummary(
                e.ApiKeyId, e.ApiKeyPrefix, e.Requests, e.InputTokens, e.OutputTokens, e.CacheTokens, MoneyAmount.Usd(e.CostUsd)))
            .ToList();

        return new ActivitySummary(
            totals.Requests,
            totals.InputTokens,
            totals.OutputTokens,
            totals.CacheTokens,
            MoneyAmount.Usd(totals.CostUsd),
            models,
            keys);
    }

    public async Task<UserUsageStats> GetUserUsageStatsAsync(
        string userId,
        DateTimeOffset summaryFromUtc,
        DateTimeOffset summaryToUtc,
        DateTimeOffset heatmapFromUtc,
        DateTimeOffset heatmapToUtc,
        CancellationToken ct = default)
    {
        using var connection = connectionFactory.CreateConnection();
        var parameters = new DynamicParameters();
        parameters.Add("UserId", userId);
        parameters.Add("SummaryFromUtc", summaryFromUtc);
        parameters.Add("SummaryToUtc", summaryToUtc);
        parameters.Add("HeatmapFromUtc", heatmapFromUtc);
        parameters.Add("HeatmapToUtc", heatmapToUtc);

        // Один round-trip: сводка, разбивка по моделям за период и дневная детализация.
        // Все три запроса фильтруют по (user_id, created_at_utc) и попадают в
        // ix_billing_usage_records_user_created_request — новых миграций не нужно.
        // Дневная группировка по календарной дате UTC: (created_at_utc AT TIME ZONE 'UTC')::date.
        using var multi = await connection.QueryMultipleAsync(new CommandDefinition(
            """
            select
                count(*) as Requests,
                coalesce(sum(input_tokens), 0) as InputTokens,
                coalesce(sum(output_tokens), 0) as OutputTokens,
                coalesce(sum(cache_tokens), 0) as CacheTokens,
                coalesce(sum(cost_amount), 0) as CostUsd
            from billing.usage_records
            where user_id = @UserId
              and created_at_utc >= @SummaryFromUtc
              and created_at_utc <= @SummaryToUtc;

            select
                model_id as ModelId,
                count(*) as Requests,
                coalesce(sum(input_tokens), 0) as InputTokens,
                coalesce(sum(output_tokens), 0) as OutputTokens,
                coalesce(sum(cache_tokens), 0) as CacheTokens,
                coalesce(sum(cost_amount), 0) as CostUsd
            from billing.usage_records
            where user_id = @UserId
              and created_at_utc >= @SummaryFromUtc
              and created_at_utc <= @SummaryToUtc
            group by model_id
            order by CostUsd desc, Requests desc, ModelId asc;

            select
                to_char((created_at_utc at time zone 'UTC')::date, 'YYYY-MM-DD') as Date,
                model_id as ModelId,
                count(*) as Requests,
                coalesce(sum(input_tokens), 0) as InputTokens,
                coalesce(sum(output_tokens), 0) as OutputTokens,
                coalesce(sum(cache_tokens), 0) as CacheTokens,
                coalesce(sum(cost_amount), 0) as CostUsd
            from billing.usage_records
            where user_id = @UserId
              and created_at_utc >= @HeatmapFromUtc
              and created_at_utc <= @HeatmapToUtc
            group by (created_at_utc at time zone 'UTC')::date, model_id
            order by Date asc, CostUsd desc, Requests desc, ModelId asc;
            """,
            parameters,
            cancellationToken: ct)).ConfigureAwait(false);

        var totals = await multi.ReadSingleAsync<(long Requests, long InputTokens, long OutputTokens, long CacheTokens, decimal CostUsd)>().ConfigureAwait(false);
        var modelRows = (await multi.ReadAsync<UserUsageModelRow>().ConfigureAwait(false)).ToArray();
        var dailyRows = (await multi.ReadAsync<UserUsageDailyModelRow>().ConfigureAwait(false)).ToArray();

        var models = modelRows
            .Select(row => new ActivityModelSummary(
                row.ModelId,
                row.Requests,
                row.InputTokens,
                row.OutputTokens,
                row.CacheTokens,
                MoneyAmount.Usd(row.CostUsd)))
            .ToArray();

        var dailyBuckets = dailyRows
            .GroupBy(row => DateOnly.ParseExact(row.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture))
            .OrderBy(g => g.Key)
            .Select(group =>
            {
                var groupRows = group.ToArray();
                var dailyModels = groupRows
                    .Select(row => new DailyModelUsage(
                        row.ModelId,
                        row.Requests,
                        row.InputTokens,
                        row.OutputTokens,
                        row.CacheTokens,
                        MoneyAmount.Usd(row.CostUsd)))
                    .OrderByDescending(m => m.Cost.Amount)
                    .ThenByDescending(m => m.Requests)
                    .ThenBy(m => m.ModelId, StringComparer.Ordinal)
                    .ToArray();

                return new DailyTokenUsageBucket(
                    group.Key,
                    groupRows.Sum(row => row.Requests),
                    groupRows.Sum(row => row.InputTokens),
                    groupRows.Sum(row => row.OutputTokens),
                    groupRows.Sum(row => row.CacheTokens),
                    MoneyAmount.Usd(groupRows.Sum(row => row.CostUsd)),
                    dailyModels);
            })
            .ToArray();

        return new UserUsageStats(
            totals.Requests,
            totals.InputTokens,
            totals.OutputTokens,
            totals.CacheTokens,
            MoneyAmount.Usd(totals.CostUsd),
            models,
            dailyBuckets);
    }

    private sealed class UserUsageModelRow
    {
        public string ModelId { get; set; } = string.Empty;
        public long Requests { get; set; }
        public long InputTokens { get; set; }
        public long OutputTokens { get; set; }
        public long CacheTokens { get; set; }
        public decimal CostUsd { get; set; }
    }

    private sealed class UserUsageDailyModelRow
    {
        public string Date { get; set; } = string.Empty;
        public string ModelId { get; set; } = string.Empty;
        public long Requests { get; set; }
        public long InputTokens { get; set; }
        public long OutputTokens { get; set; }
        public long CacheTokens { get; set; }
        public decimal CostUsd { get; set; }
    }

    public async Task AddAnomalyAsync(BillingAnomaly anomaly, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(anomaly);
        using var connection = connectionFactory.CreateConnection();
        await connection.ExecuteAsync(new CommandDefinition(
            """
            insert into billing.billing_anomalies
                (id, request_id, type, message, created_at_utc)
            values
                (@Id, @RequestId, @Type, @Message, @CreatedAtUtc);
            """,
            anomaly,
            cancellationToken: ct)).ConfigureAwait(false);
    }

    public async Task<(IReadOnlyCollection<BillingAnomaly> Items, bool HasMore)> ListAnomaliesAsync(int limit, DateTimeOffset? afterCreatedAtUtc = null, string? afterId = null, CancellationToken ct = default)
    {
        using var connection = connectionFactory.CreateConnection();
        var parameters = new DynamicParameters();
        parameters.Add("Limit", limit + 1);
        var afterCondition = "";
        if (afterCreatedAtUtc.HasValue && !string.IsNullOrEmpty(afterId))
        {
            afterCondition = "where (created_at_utc, id) < (@AfterCreatedAtUtc, @AfterId)\n";
            parameters.Add("AfterCreatedAtUtc", afterCreatedAtUtc.Value);
            parameters.Add("AfterId", afterId);
        }
        else if (afterCreatedAtUtc.HasValue)
        {
            afterCondition = "where created_at_utc < @AfterCreatedAtUtc\n";
            parameters.Add("AfterCreatedAtUtc", afterCreatedAtUtc.Value);
        }

        var items = (await connection.QueryAsync<BillingAnomalyEntity>(new CommandDefinition(
                """
                select
                    id as Id,
                    request_id as RequestId,
                    type as Type,
                    message as Message,
                    created_at_utc as CreatedAtUtc
                from billing.billing_anomalies

                """ + afterCondition + "order by created_at_utc desc, id desc\nlimit @Limit;",
                parameters,
                cancellationToken: ct)).ConfigureAwait(false))
            .Select(BillingPersistenceMapper.ToDomain)
            .ToArray();

        var hasMore = items.Length > limit;
        if (hasMore) items = items.Take(limit).ToArray();
        return (items, hasMore);
    }

    public async Task<(IReadOnlyCollection<AdminRequestRecord> Items, bool HasMore)> GetAdminUsageRecordsAsync(
        int limit,
        string? afterCursor = null,
        IReadOnlyList<string>? modelFilters = null,
        IReadOnlyList<string>? providerFilters = null,
        IReadOnlyList<string>? apiKeyFilters = null,
        IReadOnlyList<string>? nodeFilters = null,
        IReadOnlyList<string>? accountFilters = null,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        CancellationToken ct = default)
    {
        using var connection = connectionFactory.CreateConnection();
        var parameters = new DynamicParameters();
        parameters.Add("Limit", limit + 1);

        var conditions = BuildAdminRequestConditions(parameters, afterCursor, modelFilters, providerFilters, apiKeyFilters, nodeFilters, accountFilters, fromUtc, toUtc);
        var whereClause = conditions.Count > 0 ? "where " + string.Join(" and ", conditions) + "\n" : "";

        var items = (await connection.QueryAsync<AdminRequestEntity>(new CommandDefinition(
            $"""
            select
                a.request_id as RequestId,
                coalesce(u.user_id, '') as UserId,
                a.api_key_prefix as ApiKeyPrefix,
                a.model_id as ModelId,
                a.router_node_id as RouterNodeId,
                a.provider_name as ProviderName,
                a.provider_account as ProviderAccount,
                a.input_tokens as InputTokens,
                a.output_tokens as OutputTokens,
                a.cache_tokens as CacheTokens,
                coalesce(u.cost_amount, 0) as CostAmount,
                a.status as Status,
                a.created_at_utc as CreatedAtUtc,
                a.completed_at_utc as CompletedAtUtc
            from billing.activity_by_token a
            left join billing.usage_records u on u.request_id = a.request_id
            {whereClause}order by a.created_at_utc desc, a.request_id desc
            limit @Limit;
            """,
            parameters,
            cancellationToken: ct)).ConfigureAwait(false))
            .Select(BillingPersistenceMapper.ToDomain)
            .ToArray();

        var hasMore = items.Length > limit;
        if (hasMore) items = items.Take(limit).ToArray();
        return (items, hasMore);
    }

    public async Task<(long TotalRequests, long InputTokens, long OutputTokens, long CacheTokens, decimal CostUsd)> GetAdminUsageSummaryAsync(
        IReadOnlyList<string>? modelFilters = null,
        IReadOnlyList<string>? providerFilters = null,
        IReadOnlyList<string>? apiKeyFilters = null,
        IReadOnlyList<string>? nodeFilters = null,
        IReadOnlyList<string>? accountFilters = null,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        CancellationToken ct = default)
    {
        using var connection = connectionFactory.CreateConnection();
        var parameters = new DynamicParameters();

        var conditions = BuildAdminRequestConditions(parameters, afterCursor: null, modelFilters, providerFilters, apiKeyFilters, nodeFilters, accountFilters, fromUtc, toUtc);
        var whereClause = conditions.Count > 0 ? "where " + string.Join(" and ", conditions) + "\n" : "";

        var result = await connection.QuerySingleAsync<(long TotalRequests, long InputTokens, long OutputTokens, long CacheTokens, decimal CostUsd)>(new CommandDefinition(
            $"""
            select
                count(*) as TotalRequests,
                coalesce(sum(a.input_tokens), 0) as InputTokens,
                coalesce(sum(a.output_tokens), 0) as OutputTokens,
                coalesce(sum(a.cache_tokens), 0) as CacheTokens,
                coalesce(sum(u.cost_amount), 0) as CostUsd
            from billing.activity_by_token a
            left join billing.usage_records u on u.request_id = a.request_id
            {whereClause};
            """,
            parameters,
            cancellationToken: ct)).ConfigureAwait(false);

        return result;
    }

    private static List<string> BuildAdminRequestConditions(
        DynamicParameters parameters,
        string? afterCursor,
        IReadOnlyList<string>? modelFilters,
        IReadOnlyList<string>? providerFilters,
        IReadOnlyList<string>? apiKeyFilters,
        IReadOnlyList<string>? nodeFilters,
        IReadOnlyList<string>? accountFilters,
        DateTimeOffset? fromUtc,
        DateTimeOffset? toUtc)
    {
        var conditions = new List<string>();
        if (!string.IsNullOrEmpty(afterCursor))
        {
            var parts = afterCursor.Split('|', 2);
            if (parts.Length == 2)
            {
                conditions.Add("(a.created_at_utc, a.request_id) < (@AfterCursorDate, @AfterCursorId)");
                parameters.Add("AfterCursorDate", DateTimeOffset.Parse(parts[0], null, System.Globalization.DateTimeStyles.RoundtripKind));
                parameters.Add("AfterCursorId", parts[1]);
            }
            else
            {
                conditions.Add("a.created_at_utc < @AfterCursorDate");
                parameters.Add("AfterCursorDate", DateTimeOffset.Parse(afterCursor, null, System.Globalization.DateTimeStyles.RoundtripKind));
            }
        }
        if (modelFilters is { Count: > 0 }) { conditions.Add("a.model_id = ANY(@ModelFilters)"); parameters.Add("ModelFilters", modelFilters.ToArray()); }
        if (providerFilters is { Count: > 0 }) { conditions.Add("a.provider_name = ANY(@ProviderFilters)"); parameters.Add("ProviderFilters", providerFilters.ToArray()); }
        if (apiKeyFilters is { Count: > 0 }) { conditions.Add("a.api_key_prefix = ANY(@ApiKeyFilters)"); parameters.Add("ApiKeyFilters", apiKeyFilters.ToArray()); }
        if (nodeFilters is { Count: > 0 }) { conditions.Add("a.router_node_id = ANY(@NodeFilters)"); parameters.Add("NodeFilters", nodeFilters.ToArray()); }
        if (accountFilters is { Count: > 0 }) { conditions.Add("a.provider_account = ANY(@AccountFilters)"); parameters.Add("AccountFilters", accountFilters.ToArray()); }
        if (fromUtc.HasValue) { conditions.Add("a.created_at_utc >= @FromUtc"); parameters.Add("FromUtc", fromUtc.Value); }
        if (toUtc.HasValue) { conditions.Add("a.created_at_utc <= @ToUtc"); parameters.Add("ToUtc", toUtc.Value); }
        return conditions;
    }

    public async Task<(int Inserted, int Duplicates)> InsertSubscriptionUsageAsync(
        string nodeId, IReadOnlyList<SubscriptionUsageInput> rows, CancellationToken ct = default)
    {
        if (rows.Count == 0) return (0, 0);

        using var connection = connectionFactory.CreateConnection();
        var npgsqlConn = (Npgsql.NpgsqlConnection)connection;
        await npgsqlConn.OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = await npgsqlConn.BeginTransactionAsync(ct).ConfigureAwait(false);

        var inserted = 0;
        var duplicates = 0;

        foreach (var row in rows)
        {
            // ON CONFLICT DO NOTHING по PK usage_history_id: перекрытие окон при сборе
            // не создаёт дубль, поэтому двойного учёта нет по построению.
            var id = await connection.ExecuteScalarAsync<long?>(new CommandDefinition(
                """
                insert into billing.subscription_usage
                    (usage_history_id, node_id, connection_id, provider, model, account_label,
                     api_key_id, api_key_name, tokens_input, tokens_output, tokens_cache_read,
                     tokens_cache_creation, tokens_reasoning, success, status, usage_provenance,
                     timestamp_utc)
                values
                    (@UsageHistoryId, @NodeId, @ConnectionId, @Provider, @Model, @AccountLabel,
                     @ApiKeyId, @ApiKeyName, @TokensInput, @TokensOutput, @TokensCacheRead,
                     @TokensCacheCreation, @TokensReasoning, @Success, @Status, @UsageProvenance,
                     @TimestampUtc)
                on conflict (usage_history_id) do nothing
                returning usage_history_id;
                """,
                new
                {
                    row.UsageHistoryId,
                    NodeId = nodeId,
                    row.ConnectionId,
                    row.Provider,
                    row.Model,
                    row.AccountLabel,
                    row.ApiKeyId,
                    row.ApiKeyName,
                    row.TokensInput,
                    row.TokensOutput,
                    row.TokensCacheRead,
                    row.TokensCacheCreation,
                    row.TokensReasoning,
                    row.Success,
                    row.Status,
                    row.UsageProvenance,
                    row.TimestampUtc
                },
                transaction,
                cancellationToken: ct)).ConfigureAwait(false);

            if (id is not null) inserted++;
            else duplicates++;
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return (inserted, duplicates);
    }

    public async Task<int> InsertQuotaSnapshotsAsync(
        IReadOnlyList<QuotaSnapshotInput> snapshots, CancellationToken ct = default)
    {
        if (snapshots.Count == 0) return 0;

        using var connection = connectionFactory.CreateConnection();
        var inserted = 0;

        foreach (var snapshot in snapshots)
        {
            // Снапшот пишется только если такого же значения не было последнюю минуту:
            // повторный цикл сбора иначе накапливал бы дубли и путал оценку ёмкости.
            inserted += await connection.ExecuteAsync(new CommandDefinition(
                """
                insert into billing.subscription_quota_snapshots
                    (connection_id, window_key, remaining_percent, reset_at_utc, collected_at_utc)
                select @ConnectionId, @WindowKey, @RemainingPercent, @ResetAtUtc, @CollectedAtUtc
                where not exists (
                    select 1 from billing.subscription_quota_snapshots s
                    where s.connection_id = @ConnectionId
                      and s.window_key = @WindowKey
                      and s.remaining_percent = @RemainingPercent
                      and s.collected_at_utc > @CollectedAtUtc - interval '1 minute'
                );
                """,
                new
                {
                    snapshot.ConnectionId,
                    snapshot.WindowKey,
                    snapshot.RemainingPercent,
                    snapshot.ResetAtUtc,
                    snapshot.CollectedAtUtc
                },
                cancellationToken: ct)).ConfigureAwait(false);
        }

        return inserted;
    }

    public async Task<DateTimeOffset?> GetUsageWatermarkAsync(string nodeId, CancellationToken ct = default)
    {
        using var connection = connectionFactory.CreateConnection();
        // Npgsql 8 отдаёт timestamptz как DateTime (UTC), поэтому читаем DateTime и приводим явно.
        var value = await connection.ExecuteScalarAsync<DateTime?>(new CommandDefinition(
            "select watermark_utc from billing.usage_collection_cursor where node_id = @nodeId;",
            new { nodeId },
            cancellationToken: ct)).ConfigureAwait(false);

        return value is null ? null : ToUtcOffset(value.Value);
    }

    public async Task SaveUsageWatermarkAsync(
        string nodeId, DateTimeOffset watermarkUtc, CancellationToken ct = default)
    {
        using var connection = connectionFactory.CreateConnection();
        await connection.ExecuteAsync(new CommandDefinition(
            """
            insert into billing.usage_collection_cursor (node_id, watermark_utc, updated_at_utc)
            values (@nodeId, @watermarkUtc, now())
            on conflict (node_id) do update set
                watermark_utc  = greatest(billing.usage_collection_cursor.watermark_utc, excluded.watermark_utc),
                updated_at_utc = now();
            """,
            new { nodeId, watermarkUtc },
            cancellationToken: ct)).ConfigureAwait(false);
    }

    public async Task UpsertSubscriptionAsync(UpsertSubscriptionInput input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        using var connection = connectionFactory.CreateConnection();
        var npgsqlConn = (Npgsql.NpgsqlConnection)connection;
        await npgsqlConn.OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = await npgsqlConn.BeginTransactionAsync(ct).ConfigureAwait(false);

        await connection.ExecuteAsync(new CommandDefinition(
            """
            insert into billing.subscriptions
                (id, vendor, plan, monthly_price_usd, limit_kind, limit_unit, limit_value,
                 reset_window, starts_at_utc, ends_at_utc, status, created_at_utc, updated_at_utc)
            values
                (@Id, @Vendor, @Plan, @MonthlyPriceUsd, @LimitKind, @LimitUnit, @LimitValue,
                 @ResetWindow, @StartsAtUtc, @EndsAtUtc, @Status, now(), now())
            on conflict (id) do update set
                vendor = excluded.vendor,
                plan = excluded.plan,
                monthly_price_usd = excluded.monthly_price_usd,
                limit_kind = excluded.limit_kind,
                limit_unit = excluded.limit_unit,
                limit_value = excluded.limit_value,
                reset_window = excluded.reset_window,
                starts_at_utc = excluded.starts_at_utc,
                ends_at_utc = excluded.ends_at_utc,
                status = excluded.status,
                updated_at_utc = now();
            """,
            new
            {
                input.Id,
                input.Vendor,
                input.Plan,
                input.MonthlyPriceUsd,
                input.LimitKind,
                input.LimitUnit,
                input.LimitValue,
                input.ResetWindow,
                input.StartsAtUtc,
                input.EndsAtUtc,
                input.Status
            },
            transaction,
            cancellationToken: ct)).ConfigureAwait(false);

        await connection.ExecuteAsync(new CommandDefinition(
            "delete from billing.subscription_connections where subscription_id = @Id and connection_id <> all(@ConnectionIds);",
            new { input.Id, ConnectionIds = input.ConnectionIds.ToArray() },
            transaction,
            cancellationToken: ct)).ConfigureAwait(false);

        foreach (var connectionId in input.ConnectionIds)
        {
            await connection.ExecuteAsync(new CommandDefinition(
                """
                insert into billing.subscription_connections (connection_id, subscription_id, created_at_utc, updated_at_utc)
                values (@ConnectionId, @SubscriptionId, now(), now())
                on conflict (connection_id) do update set
                    subscription_id = excluded.subscription_id,
                    updated_at_utc = now();
                """,
                new { ConnectionId = connectionId, SubscriptionId = input.Id },
                transaction,
                cancellationToken: ct)).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<SubscriptionRawData>> ListSubscriptionsRawAsync(CancellationToken ct = default)
    {
        using var connection = connectionFactory.CreateConnection();

        var subs = (await connection.QueryAsync<SubscriptionRow>(new CommandDefinition(
            """
            select id as Id, vendor as Vendor, plan as Plan, monthly_price_usd as MonthlyPriceUsd,
                   limit_kind as LimitKind, limit_unit as LimitUnit, limit_value as LimitValue,
                   reset_window as ResetWindow, starts_at_utc as StartsAtUtc, ends_at_utc as EndsAtUtc,
                   status as Status
            from billing.subscriptions order by vendor, plan, id;
            """, cancellationToken: ct)).ConfigureAwait(false)).ToList();

        var connections = (await connection.QueryAsync<SubscriptionConnectionRow>(new CommandDefinition(
            """
            select connection_id as ConnectionId, subscription_id as SubscriptionId
            from billing.subscription_connections;
            """, cancellationToken: ct)).ConfigureAwait(false))
            .GroupBy(c => c.SubscriptionId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(c => c.ConnectionId).ToList(), StringComparer.Ordinal);

        var watermarks = (await connection.QueryAsync<UsageWatermarkRow>(new CommandDefinition(
            "select node_id as NodeId, watermark_utc as WatermarkUtc from billing.usage_collection_cursor;",
            cancellationToken: ct)).ConfigureAwait(false)).ToList();

        DateTimeOffset? watermark = watermarks.Count > 0
            ? watermarks.Min(w => ToUtcOffset(w.WatermarkUtc))
            : null;

        var result = new List<SubscriptionRawData>();

        foreach (var sub in subs)
        {
            var ids = connections.TryGetValue(sub.Id, out var list) ? list : [];
            if (ids.Count == 0)
            {
                result.Add(new SubscriptionRawData(
                    sub.Id, sub.Vendor, sub.Plan, sub.MonthlyPriceUsd, sub.LimitKind, sub.LimitUnit,
                    sub.LimitValue, sub.ResetWindow,
                    sub.StartsAtUtc is null ? null : ToUtcOffset(sub.StartsAtUtc.Value),
                    sub.EndsAtUtc is null ? null : ToUtcOffset(sub.EndsAtUtc.Value),
                    sub.Status, ids, "unknown",
                    0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, [], watermark, null, []));
                continue;
            }

            var usage = await connection.QuerySingleAsync<SubscriptionUsageAggregateRow>(new CommandDefinition(
                """
                select coalesce(sum(tokens_input), 0)          as ConsumedInput,
                       coalesce(sum(tokens_output), 0)         as ConsumedOutput,
                       coalesce(sum(tokens_cache_read), 0)     as ConsumedCacheRead,
                       coalesce(sum(tokens_cache_creation), 0) as ConsumedCacheCreation,
                       coalesce(sum(tokens_reasoning), 0)      as ConsumedReasoning,
                       count(*)                                 as ConsumedRequests,
                       coalesce(sum(tokens_input) filter (where success), 0)          as BilledInput,
                       coalesce(sum(tokens_output) filter (where success), 0)         as BilledOutput,
                       coalesce(sum(tokens_cache_read) filter (where success), 0)     as BilledCacheRead,
                       coalesce(sum(tokens_cache_creation) filter (where success), 0) as BilledCacheCreation,
                       coalesce(sum(tokens_reasoning) filter (where success), 0)      as BilledReasoning,
                       count(*) filter (where success)                               as BilledRequests,
                       max(timestamp_utc)                                            as LastUsedAtUtc,
                       (array_agg(distinct provider))[1]                             as Provider
                from billing.subscription_usage
                where connection_id = any(@ids);
                """, new { ids = ids.ToArray() }, cancellationToken: ct)).ConfigureAwait(false);

            var snapshots = (await connection.QueryAsync<QuotaSnapshotRow>(new CommandDefinition(
                """
                select connection_id as ConnectionId, window_key as WindowKey,
                       remaining_percent as RemainingPercent, reset_at_utc as ResetAtUtc,
                       collected_at_utc as CollectedAtUtc
                from billing.subscription_quota_snapshots
                where connection_id = any(@ids)
                order by collected_at_utc;
                """, new { ids = ids.ToArray() }, cancellationToken: ct)).ConfigureAwait(false))
                .Select(s => new QuotaSnapshotInput(
                    s.ConnectionId,
                    s.WindowKey,
                    s.RemainingPercent,
                    s.ResetAtUtc is null ? null : ToUtcOffset(s.ResetAtUtc.Value),
                    ToUtcOffset(s.CollectedAtUtc)))
                .ToList();

            var perModel = await GetModelUsageAsync(connection, ids, null, null, ct).ConfigureAwait(false);

            result.Add(new SubscriptionRawData(
                sub.Id, sub.Vendor, sub.Plan, sub.MonthlyPriceUsd, sub.LimitKind, sub.LimitUnit,
                sub.LimitValue, sub.ResetWindow,
                sub.StartsAtUtc is null ? null : ToUtcOffset(sub.StartsAtUtc.Value),
                sub.EndsAtUtc is null ? null : ToUtcOffset(sub.EndsAtUtc.Value),
                sub.Status, ids, usage.Provider ?? "unknown",
                usage.ConsumedInput, usage.ConsumedOutput, usage.ConsumedCacheRead,
                usage.ConsumedCacheCreation, usage.ConsumedReasoning, usage.ConsumedRequests,
                usage.BilledInput, usage.BilledOutput, usage.BilledCacheRead,
                usage.BilledCacheCreation, usage.BilledReasoning, usage.BilledRequests,
                snapshots, watermark,
                usage.LastUsedAtUtc is null ? null : ToUtcOffset(usage.LastUsedAtUtc.Value),
                perModel));
        }

        return result;
    }

    public async Task<long> GetConsumedTokensAsync(
        IReadOnlyList<string> connectionIds,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken ct = default)
    {
        if (connectionIds.Count == 0) return 0;

        using var connection = connectionFactory.CreateConnection();
        return await connection.ExecuteScalarAsync<long>(new CommandDefinition(
            """
            select coalesce(sum(tokens_input + tokens_output + tokens_cache_read
                                + tokens_cache_creation + tokens_reasoning), 0)
            from billing.subscription_usage
            where connection_id = any(@ids)
              and timestamp_utc >= @fromUtc
              and timestamp_utc <= @toUtc;
            """,
            new { ids = connectionIds.ToArray(), fromUtc, toUtc },
            cancellationToken: ct)).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<SubscriptionModelLine>> GetModelUsageAsync(
        IReadOnlyList<string> connectionIds,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken ct = default)
    {
        if (connectionIds.Count == 0) return [];

        using var connection = connectionFactory.CreateConnection();
        return await GetModelUsageAsync(connection, connectionIds, fromUtc, toUtc, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Расход и стоимость в разрезе моделей. Цены подтягиваются из <c>billing.model_prices</c>
    /// по <c>router_model_id = provider/model</c> — именно так имена ноды матчатся с каталогом.
    /// </summary>
    private static async Task<List<SubscriptionModelLine>> GetModelUsageAsync(
        IDbConnection connection,
        IReadOnlyList<string> ids,
        DateTimeOffset? fromUtc,
        DateTimeOffset? toUtc,
        CancellationToken ct)
    {
        var rows = await connection.QueryAsync<SubscriptionModelUsageRow>(new CommandDefinition(
            """
            select u.provider                                              as Provider,
                   u.model                                                 as Model,
                   coalesce(sum(u.tokens_input), 0)                          as ConsumedInput,
                   coalesce(sum(u.tokens_output), 0)                         as ConsumedOutput,
                   coalesce(sum(u.tokens_cache_read), 0)                     as ConsumedCacheRead,
                   coalesce(sum(u.tokens_cache_creation), 0)                 as ConsumedCacheCreation,
                   coalesce(sum(u.tokens_reasoning), 0)                      as ConsumedReasoning,
                   count(*)                                                   as ConsumedRequests,
                   count(*) filter (where u.success)                          as BilledRequests,
                   p.input_per_million_amount                               as InputPrice,
                   p.output_per_million_amount                              as OutputPrice,
                   p.cache_per_million_amount                               as CachePrice,
                   p.openrouter_input_per_million_amount                    as OrInputPrice,
                   p.openrouter_output_per_million_amount                   as OrOutputPrice,
                   p.openrouter_cache_per_million_amount                    as OrCachePrice
            from billing.subscription_usage u
            left join billing.model_prices p
                   on p.router_model_id = u.provider || '/' || u.model
            where u.connection_id = any(@ids)
              and (@fromUtc is null or u.timestamp_utc >= @fromUtc)
              and (@toUtc is null or u.timestamp_utc <= @toUtc)
            group by u.provider, u.model,
                     p.input_per_million_amount, p.output_per_million_amount,
                     p.cache_per_million_amount,
                     p.openrouter_input_per_million_amount, p.openrouter_output_per_million_amount,
                     p.openrouter_cache_per_million_amount
            order by coalesce(sum(u.tokens_input + u.tokens_output + u.tokens_cache_read
                                 + u.tokens_cache_creation + u.tokens_reasoning), 0) desc;
            """, new { ids = ids.ToArray(), fromUtc, toUtc }, cancellationToken: ct)).ConfigureAwait(false);

        return rows.Select(m => new SubscriptionModelLine(
                m.Provider, m.Model,
                m.ConsumedInput, m.ConsumedOutput, m.ConsumedCacheRead,
                m.ConsumedCacheCreation, m.ConsumedReasoning,
                m.ConsumedRequests, m.BilledRequests,
                SubscriptionCostCalculator.Calculate(
                    m.ConsumedInput, m.ConsumedOutput, m.ConsumedCacheRead, m.ConsumedCacheCreation,
                    m.InputPrice, m.OutputPrice, m.CachePrice,
                    m.OrInputPrice, m.OrOutputPrice, m.OrCachePrice)))
            .ToList();
    }

    private static DateTimeOffset ToUtcOffset(DateTime value) =>
        value.Kind == DateTimeKind.Utc
            ? new DateTimeOffset(value, TimeSpan.Zero)
            : new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc), TimeSpan.Zero);
}
