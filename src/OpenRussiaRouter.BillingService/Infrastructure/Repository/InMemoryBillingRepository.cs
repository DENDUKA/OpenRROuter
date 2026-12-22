using System.Collections.Concurrent;
using OpenRussiaRouter.BillingService.Application.Services;
using OpenRussiaRouter.BillingService.Domain;
using OpenRussiaRouter.BillingService.Domain.Entities;
using OpenRussiaRouter.BillingService.Domain.Enums;
using OpenRussiaRouter.BuildingBlocks.Money;
using OpenRussiaRouter.BuildingBlocks.Errors;
using OpenRussiaRouter.Contracts.Billing;

namespace OpenRussiaRouter.BillingService.Infrastructure.Repository;

public sealed class InMemoryBillingRepository : IBillingRepository, IInMemoryBillingTestHooks
{
    private readonly ConcurrentDictionary<string, LedgerEntry> _ledgerByIdempotencyKey = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, decimal> _userBalances = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ApiKeySpendLimit> _apiKeySpendLimits = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ModelPrice> _models = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, UsageRecord> _usageByRequestId = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ActivityByTokenRecord> _activityByRequestId = new(StringComparer.Ordinal);
    private readonly ConcurrentBag<BillingAnomaly> _anomalies = [];
    private readonly ConcurrentDictionary<string, string> _platformSettings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Payment> _payments = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PaymentEvent> _paymentEvents = new(StringComparer.Ordinal);
    private readonly Dictionary<string, YandexMetrikaOfflineConversion> _yandexMetrikaConversions = new(StringComparer.Ordinal);
    private readonly object _paymentSync = new();

    private readonly ConcurrentDictionary<long, SubscriptionUsageInput> _subscriptionUsage = new();
    private readonly ConcurrentDictionary<string, UpsertSubscriptionInput> _subscriptions = new(StringComparer.Ordinal);
    private readonly ConcurrentBag<QuotaSnapshotInput> _quotaSnapshots = [];
    private readonly ConcurrentDictionary<string, DateTimeOffset> _usageWatermarks = new(StringComparer.Ordinal);

    public Task<LedgerEntry> AddLedgerEntryAsync(LedgerEntry entry, CancellationToken ct = default)
    {
        var result = _ledgerByIdempotencyKey.GetOrAdd(entry.IdempotencyKey, entry);
        // T-028: Keep denormalized balance in sync — only when the entry was actually inserted
        // (not on idempotent conflict), to avoid double-crediting.
        if (ReferenceEquals(result, entry))
        {
            _userBalances.AddOrUpdate(entry.UserId, entry.Amount.Amount, (_, old) => old + entry.Amount.Amount);
        }
        return Task.FromResult(result);
    }

    public Task<(IReadOnlyCollection<LedgerEntry> Items, bool HasMore)> ListTopUpsAsync(string userId, int limit, CancellationToken ct = default)
    {
        var items = _ledgerByIdempotencyKey.Values
            .Where(e => e.UserId == userId && e.Type is LedgerEntryType.VirtualTopUp or LedgerEntryType.ExternalTopUp or LedgerEntryType.Promo1 or LedgerEntryType.TelegramChannelBonus)
            .OrderByDescending(e => e.CreatedAtUtc)
            .ThenByDescending(e => e.Id)
            .Take(limit + 1)
            .ToList();
        var hasMore = items.Count > limit;
        if (hasMore) items = items.Take(limit).ToList();
        return Task.FromResult(((IReadOnlyCollection<LedgerEntry>)items, hasMore));
    }

    public Task<(IReadOnlyCollection<LedgerEntry> Items, int TotalCount)> ListAllTopUpsAsync(
        int limit,
        IReadOnlyList<string>? userIds = null,
        decimal? minAmountUsd = null,
        decimal? maxAmountUsd = null,
        DateTimeOffset? afterCreatedAtUtc = null,
        string? afterId = null,
        CancellationToken ct = default)
    {
        var query = _ledgerByIdempotencyKey.Values
            .Where(e => e.Type is LedgerEntryType.VirtualTopUp or LedgerEntryType.ExternalTopUp or LedgerEntryType.Promo1 or LedgerEntryType.TelegramChannelBonus);

        if (userIds is { Count: > 0 })
        {
            var set = new HashSet<string>(userIds, StringComparer.Ordinal);
            query = query.Where(e => set.Contains(e.UserId));
        }
        if (minAmountUsd.HasValue)
            query = query.Where(e => e.Amount.Amount >= minAmountUsd.Value);
        if (maxAmountUsd.HasValue)
            query = query.Where(e => e.Amount.Amount <= maxAmountUsd.Value);

        if (afterCreatedAtUtc.HasValue && afterId is not null)
        {
            query = query.Where(e =>
                e.CreatedAtUtc < afterCreatedAtUtc.Value ||
                (e.CreatedAtUtc == afterCreatedAtUtc.Value &&
                 string.Compare(e.Id, afterId, StringComparison.Ordinal) < 0));
        }

        var all = query
            .OrderByDescending(e => e.CreatedAtUtc)
            .ThenByDescending(e => e.Id)
            .ToList();

        var totalCount = all.Count;
        var items = all.Take(limit).ToList();
        return Task.FromResult(((IReadOnlyCollection<LedgerEntry>)items, totalCount));
    }

    public Task<MoneyAmount> GetBalanceAsync(string userId, CancellationToken ct = default)
    {
        var amount = _userBalances.GetValueOrDefault(userId);
        return Task.FromResult(MoneyAmount.Usd(amount));
    }

    public Task<decimal?> TryDebitBalanceAsync(string userId, decimal amount, CancellationToken ct = default)
    {
        lock (_paymentSync)
        {
            var current = _userBalances.GetValueOrDefault(userId);
            if (current < amount)
                return Task.FromResult<decimal?>(null);
            _userBalances[userId] = current - amount;
            return Task.FromResult<decimal?>(current - amount);
        }
    }

    public Task AddBalanceAsync(string userId, decimal amount, CancellationToken ct = default)
    {
        _userBalances.AddOrUpdate(userId, amount, (_, old) => old + amount);
        return Task.CompletedTask;
    }

    public Task<ApiKeySpendLimit?> GetApiKeySpendLimitAsync(string userId, string apiKeyId, CancellationToken ct = default)
    {
        if (_apiKeySpendLimits.TryGetValue(apiKeyId, out var limit) && limit.UserId == userId)
            return Task.FromResult<ApiKeySpendLimit?>(limit);

        return Task.FromResult<ApiKeySpendLimit?>(null);
    }

    public Task UpsertApiKeySpendLimitAsync(ApiKeySpendLimit limit, CancellationToken ct = default)
    {
        _apiKeySpendLimits[limit.ApiKeyId] = limit;
        return Task.CompletedTask;
    }

    public Task ClearApiKeySpendLimitAsync(string userId, string apiKeyId, CancellationToken ct = default)
    {
        if (_apiKeySpendLimits.TryGetValue(apiKeyId, out var limit) && limit.UserId == userId)
            _apiKeySpendLimits.TryRemove(apiKeyId, out _);

        return Task.CompletedTask;
    }

    public Task<IReadOnlyCollection<ApiKeyLimitSummary>> ListApiKeyLimitSummariesAsync(
        string userId,
        IReadOnlyCollection<string> apiKeyIds,
        DateTimeOffset dayStartUtc,
        DateTimeOffset weekStartUtc,
        CancellationToken ct = default)
    {
        var ids = apiKeyIds.Distinct(StringComparer.Ordinal).ToArray();
        var summaries = ids.Select(apiKeyId =>
        {
            _apiKeySpendLimits.TryGetValue(apiKeyId, out var limit);
            if (limit?.UserId != userId)
                limit = null;

            var dailySpent = _usageByRequestId.Values
                .Where(usage => usage.UserId == userId && usage.ApiKeyId == apiKeyId && usage.CreatedAtUtc >= dayStartUtc)
                .Sum(usage => usage.Cost.Amount);
            var weeklySpent = _usageByRequestId.Values
                .Where(usage => usage.UserId == userId && usage.ApiKeyId == apiKeyId && usage.CreatedAtUtc >= weekStartUtc)
                .Sum(usage => usage.Cost.Amount);

            return CreateLimitSummary(apiKeyId, limit?.DailyLimit, limit?.WeeklyLimit, dailySpent, weeklySpent);
        }).ToArray();

        return Task.FromResult<IReadOnlyCollection<ApiKeyLimitSummary>>(summaries);
    }

    public Task UpsertModelAsync(ModelPrice model, CancellationToken ct = default)
    {
        if (_models.TryGetValue(model.ModelId, out var existing) && model.DescriptionSource is null)
        {
            model = model with
            {
                DescriptionRu = model.DescriptionRu ?? existing.DescriptionRu,
                DescriptionEn = model.DescriptionEn ?? existing.DescriptionEn,
                ContextLength = model.ContextLength ?? existing.ContextLength,
                Modalities = model.Modalities ?? existing.Modalities,
                InputModalities = model.InputModalities ?? existing.InputModalities,
                OutputModalities = model.OutputModalities ?? existing.OutputModalities,
                DescriptionSource = existing.DescriptionSource
            };
        }
        _models[model.ModelId] = model;
        return Task.CompletedTask;
    }

    public Task<ModelPrice?> GetEnabledModelAsync(string routerModelId, CancellationToken ct = default) =>
        Task.FromResult(_models.Values.FirstOrDefault(m => m.RouterModelId == routerModelId && m.Enabled));

    public Task<ModelPrice?> GetModelAsync(string modelId, CancellationToken ct = default) =>
        Task.FromResult(_models.Values.FirstOrDefault(m =>
            string.Equals(m.ModelId, modelId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(m.RouterModelId, modelId, StringComparison.OrdinalIgnoreCase)));

    public Task<(IReadOnlyCollection<ModelPrice> Items, bool HasMore)> ListEnabledModelsAsync(int limit, string? afterModelId = null, CancellationToken ct = default)
    {
        var ordered = _models.Values
            .Where(m => m.Enabled)
            .OrderBy(m => m.ModelId)
            .AsEnumerable();

        if (afterModelId != null)
            ordered = ordered.Where(m => string.Compare(m.ModelId, afterModelId, StringComparison.Ordinal) > 0);

        var items = ordered.Take(limit + 1).ToArray();
        var hasMore = items.Length > limit;
        if (hasMore) items = items.Take(limit).ToArray();
        return Task.FromResult<(IReadOnlyCollection<ModelPrice>, bool)>((items, hasMore));
    }

    public Task<(IReadOnlyCollection<ModelPrice> Items, bool HasMore)> ListAllModelsAsync(int limit, string? afterModelId = null, CancellationToken ct = default)
    {
        var ordered = _models.Values
            .OrderBy(m => m.ModelId)
            .AsEnumerable();

        if (afterModelId != null)
            ordered = ordered.Where(m => string.Compare(m.ModelId, afterModelId, StringComparison.Ordinal) > 0);

        var items = ordered.Take(limit + 1).ToArray();
        var hasMore = items.Length > limit;
        if (hasMore) items = items.Take(limit).ToArray();
        return Task.FromResult<(IReadOnlyCollection<ModelPrice>, bool)>((items, hasMore));
    }

    public Task<UsageRecord?> GetUsageAsync(string requestId, CancellationToken ct = default) =>
        Task.FromResult(_usageByRequestId.GetValueOrDefault(requestId));

    public Task<(IReadOnlyCollection<UsageRecord> Items, bool HasMore)> ListUsageAsync(int limit, DateTimeOffset? afterCreatedAtUtc = null, string? afterRequestId = null, string? userId = null, CancellationToken ct = default)
    {
        var query = _usageByRequestId.Values.AsEnumerable();
        if (userId != null)
        {
            query = query.Where(u => u.UserId == userId);
        }

        query = query.OrderByDescending(u => u.CreatedAtUtc).ThenByDescending(u => u.RequestId);

        if (afterCreatedAtUtc.HasValue && !string.IsNullOrEmpty(afterRequestId))
        {
            query = query.Where(u => u.CreatedAtUtc < afterCreatedAtUtc.Value || (u.CreatedAtUtc == afterCreatedAtUtc.Value && string.Compare(u.RequestId, afterRequestId, StringComparison.Ordinal) < 0));
        }
        else if (afterCreatedAtUtc.HasValue)
        {
            query = query.Where(u => u.CreatedAtUtc < afterCreatedAtUtc.Value);
        }

        var items = query.Take(limit + 1).ToList();
        var hasMore = items.Count > limit;
        if (hasMore) items = items.Take(limit).ToList();
        return Task.FromResult(((IReadOnlyCollection<UsageRecord>)items, hasMore));
    }

    public Task<ActivityByTokenRecord> AddActivityByTokenAsync(ActivityByTokenRecord record, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        return Task.FromResult(_activityByRequestId.GetOrAdd(record.RequestId, record));
    }

    public Task<bool> RecordUsageWithTransactionAsync(ActivityByTokenRecord activity, UsageRecord? usage, LedgerEntry? ledgerEntry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(activity);

        var isFirstUsage = false;
        _activityByRequestId.TryAdd(activity.RequestId, activity);

        if (usage is not null)
        {
            lock (_paymentSync)
            {
                var inserted = _usageByRequestId.TryAdd(usage.RequestId, usage);
                if (inserted && _usageByRequestId.Values.Count(item => item.UserId == usage.UserId) == 1)
                {
                    isFirstUsage = true;
                    EnqueueYandexMetrikaOfflineConversionUnsafe(
                        $"first_api_request:{usage.UserId}",
                        usage.UserId,
                        YandexMetrikaOfflineConversionTargets.FirstApiRequest,
                        usage.CreatedAtUtc,
                        price: null,
                        currency: null);
                }
            }
        }

        if (ledgerEntry is not null)
        {
            // T-069: Check idempotency BEFORE debit to match PG behavior.
            // On idempotent repeat, TryAdd returns false — balance must not change.
            // Cap the debit at the remaining balance (mirrors the PG `greatest(@Amount, -balance)`)
            // so the balance never goes negative and never gets stuck positive-but-unspendable.
            lock (_paymentSync)
            {
                var current = _userBalances.GetValueOrDefault(ledgerEntry.UserId);
                var cappedAmount = Math.Max(ledgerEntry.Amount.Amount, -current);
                var cappedEntry = cappedAmount == ledgerEntry.Amount.Amount
                    ? ledgerEntry
                    : ledgerEntry with { Amount = MoneyAmount.Usd(cappedAmount) };
                if (_ledgerByIdempotencyKey.TryAdd(ledgerEntry.IdempotencyKey, cappedEntry))
                {
                    _userBalances[ledgerEntry.UserId] = current + cappedAmount;
                }
            }
        }

        return Task.FromResult(isFirstUsage);
    }

    public Task<(IReadOnlyCollection<ActivityByTokenRecord> Items, bool HasMore, int TotalCount)> ListActivityByTokenAsync(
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
            return Task.FromResult(((IReadOnlyCollection<ActivityByTokenRecord>)Array.Empty<ActivityByTokenRecord>(), false, 0));

        var keySet = new HashSet<string>(apiKeyIds);

        var query = _activityByRequestId.Values.Where(a => keySet.Contains(a.ApiKeyId));

        if (fromUtc.HasValue) query = query.Where(a => a.CreatedAtUtc >= fromUtc.Value);
        if (toUtc.HasValue) query = query.Where(a => a.CreatedAtUtc <= toUtc.Value);
        if (!string.IsNullOrEmpty(modelIdFilter)) query = query.Where(a => a.ModelId == modelIdFilter);
        if (!string.IsNullOrEmpty(apiKeyIdFilter)) query = query.Where(a => a.ApiKeyId == apiKeyIdFilter);

        if (afterCreatedAtUtc.HasValue && !string.IsNullOrEmpty(afterRequestId))
        {
            query = query.Where(a => a.CreatedAtUtc < afterCreatedAtUtc.Value || (a.CreatedAtUtc == afterCreatedAtUtc.Value && string.Compare(a.RequestId, afterRequestId, StringComparison.Ordinal) < 0));
        }
        else if (afterCreatedAtUtc.HasValue)
        {
            query = query.Where(a => a.CreatedAtUtc < afterCreatedAtUtc.Value);
        }

        // Match the PG impl: TotalCount counts all rows passing the same filters (cursor included),
        // then keyset+limit page the ordered result.
        var ordered = query
            .OrderByDescending(a => a.CreatedAtUtc)
            .ThenByDescending(a => a.RequestId)
            .ToList();

        // T-067: Only compute TotalCount on the first page (no cursor) to match PG impl.
        // On subsequent pages return -1 to indicate count was not computed.
        var isFirstPage = !afterCreatedAtUtc.HasValue;
        var totalCount = isFirstPage ? ordered.Count : -1;

        var items = ordered.Take(limit + 1).ToList();
        var hasMore = items.Count > limit;
        if (hasMore) items = items.Take(limit).ToList();
        return Task.FromResult(((IReadOnlyCollection<ActivityByTokenRecord>)items, hasMore, totalCount));
    }

    public Task<ActivitySummary> GetActivitySummaryAsync(
        IReadOnlyCollection<string> apiKeyIds,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        CancellationToken ct = default)
    {
        var keySet = apiKeyIds.ToHashSet(StringComparer.Ordinal);
        var query = _activityByRequestId.Values
            .Where(item => keySet.Contains(item.ApiKeyId));

        if (fromUtc.HasValue)
            query = query.Where(item => item.CreatedAtUtc >= fromUtc.Value);
        if (toUtc.HasValue)
            query = query.Where(item => item.CreatedAtUtc <= toUtc.Value);

        var all = query.ToArray();

        var costByRequest = _usageByRequestId.Values
            .ToDictionary(u => u.RequestId, u => u.Cost.Amount, StringComparer.Ordinal);

        decimal TotalCostFor(IEnumerable<ActivityByTokenRecord> records) =>
            records.Sum(r => costByRequest.TryGetValue(r.RequestId, out var c) ? c : 0m);

        var models = all
            .GroupBy(r => r.ModelId, StringComparer.Ordinal)
            .Select(g => new ActivityModelSummary(
                g.Key,
                g.LongCount(),
                g.Sum(r => r.Usage.InputTokens),
                g.Sum(r => r.Usage.OutputTokens),
                g.Sum(r => r.Usage.CacheTokens),
                MoneyAmount.Usd(TotalCostFor(g))))
            .OrderByDescending(m => m.Requests)
            .ToList();

        var keys = all
            .GroupBy(r => r.ApiKeyId, StringComparer.Ordinal)
            .Select(g => new ActivityKeySummary(
                g.Key,
                g.First().ApiKeyPrefix,
                g.LongCount(),
                g.Sum(r => r.Usage.InputTokens),
                g.Sum(r => r.Usage.OutputTokens),
                g.Sum(r => r.Usage.CacheTokens),
                MoneyAmount.Usd(TotalCostFor(g))))
            .OrderByDescending(k => k.Requests)
            .ToList();

        var summary = new ActivitySummary(
            all.Length,
            all.Sum(r => r.Usage.InputTokens),
            all.Sum(r => r.Usage.OutputTokens),
            all.Sum(r => r.Usage.CacheTokens),
            MoneyAmount.Usd(TotalCostFor(all)),
            models,
            keys);

        return Task.FromResult(summary);
    }

    public Task AddAnomalyAsync(BillingAnomaly anomaly, CancellationToken ct = default)
    {
        _anomalies.Add(anomaly);
        return Task.CompletedTask;
    }

    public Task<(IReadOnlyCollection<BillingAnomaly> Items, bool HasMore)> ListAnomaliesAsync(int limit, DateTimeOffset? afterCreatedAtUtc = null, string? afterId = null, CancellationToken ct = default)
    {
        var query = _anomalies.OrderByDescending(a => a.CreatedAtUtc).ThenByDescending(a => a.Id).AsEnumerable();

        if (afterCreatedAtUtc.HasValue && !string.IsNullOrEmpty(afterId))
        {
            query = query.Where(a => a.CreatedAtUtc < afterCreatedAtUtc.Value || (a.CreatedAtUtc == afterCreatedAtUtc.Value && string.Compare(a.Id, afterId, StringComparison.Ordinal) < 0));
        }
        else if (afterCreatedAtUtc.HasValue)
        {
            query = query.Where(a => a.CreatedAtUtc < afterCreatedAtUtc.Value);
        }

        var items = query.Take(limit + 1).ToList();
        var hasMore = items.Count > limit;
        if (hasMore) items = items.Take(limit).ToList();
        return Task.FromResult(((IReadOnlyCollection<BillingAnomaly>)items, hasMore));
    }

    public Task<(IReadOnlyCollection<AdminRequestRecord> Items, bool HasMore)> GetAdminUsageRecordsAsync(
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
        var query = _activityByRequestId.Values.AsEnumerable();

        if (modelFilters is { Count: > 0 })
            query = query.Where(a => modelFilters.Contains(a.ModelId));
        if (providerFilters is { Count: > 0 })
            query = query.Where(a => a.ProviderName != null && providerFilters.Contains(a.ProviderName));
        if (apiKeyFilters is { Count: > 0 })
            query = query.Where(a => apiKeyFilters.Contains(a.ApiKeyPrefix));
        if (nodeFilters is { Count: > 0 })
            query = query.Where(a => nodeFilters.Contains(a.RouterNodeId));
        if (accountFilters is { Count: > 0 })
            query = query.Where(a => a.ProviderAccount != null && accountFilters.Contains(a.ProviderAccount));
        if (fromUtc.HasValue)
            query = query.Where(a => a.CreatedAtUtc >= fromUtc.Value);
        if (toUtc.HasValue)
            query = query.Where(a => a.CreatedAtUtc <= toUtc.Value);

        query = query.OrderByDescending(a => a.CreatedAtUtc).ThenByDescending(a => a.RequestId);

        if (!string.IsNullOrEmpty(afterCursor))
        {
            var cursorTime = DateTimeOffset.Parse(afterCursor, null, System.Globalization.DateTimeStyles.RoundtripKind);
            query = query.Where(a => a.CreatedAtUtc < cursorTime);
        }

        var results = query.Take(limit + 1).ToList();
        var hasMore = results.Count > limit;
        if (hasMore) results.RemoveAt(limit);

        var adminRecords = results.Select(a =>
        {
            _usageByRequestId.TryGetValue(a.RequestId, out var usage);
            return new AdminRequestRecord(
                a.RequestId,
                usage?.UserId ?? string.Empty,
                a.ApiKeyPrefix,
                a.ModelId,
                a.RouterNodeId,
                a.ProviderName,
                a.ProviderAccount,
                a.Usage,
                usage?.Cost ?? MoneyAmount.Usd(0),
                a.Status,
                a.CreatedAtUtc,
                a.CompletedAtUtc);
        }).ToArray();

        return Task.FromResult(((IReadOnlyCollection<AdminRequestRecord>)adminRecords, hasMore));
    }

    public Task<(long TotalRequests, long InputTokens, long OutputTokens, long CacheTokens, decimal CostUsd)> GetAdminUsageSummaryAsync(
        IReadOnlyList<string>? modelFilters = null,
        IReadOnlyList<string>? providerFilters = null,
        IReadOnlyList<string>? apiKeyFilters = null,
        IReadOnlyList<string>? nodeFilters = null,
        IReadOnlyList<string>? accountFilters = null,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        CancellationToken ct = default)
    {
        var query = _activityByRequestId.Values.AsEnumerable();

        if (modelFilters is { Count: > 0 })
            query = query.Where(a => modelFilters.Contains(a.ModelId));
        if (providerFilters is { Count: > 0 })
            query = query.Where(a => a.ProviderName != null && providerFilters.Contains(a.ProviderName));
        if (apiKeyFilters is { Count: > 0 })
            query = query.Where(a => apiKeyFilters.Contains(a.ApiKeyPrefix));
        if (nodeFilters is { Count: > 0 })
            query = query.Where(a => nodeFilters.Contains(a.RouterNodeId));
        if (accountFilters is { Count: > 0 })
            query = query.Where(a => a.ProviderAccount != null && accountFilters.Contains(a.ProviderAccount));
        if (fromUtc.HasValue)
            query = query.Where(a => a.CreatedAtUtc >= fromUtc.Value);
        if (toUtc.HasValue)
            query = query.Where(a => a.CreatedAtUtc <= toUtc.Value);

        var items = query.ToArray();
        long totalRequests = items.Length;
        long inputTokens = items.Sum(a => a.Usage.InputTokens);
        long outputTokens = items.Sum(a => a.Usage.OutputTokens);
        long cacheTokens = items.Sum(a => a.Usage.CacheTokens);
        decimal costUsd = 0;
        foreach (var a in items)
        {
            if (_usageByRequestId.TryGetValue(a.RequestId, out var usage))
                costUsd += usage.Cost.Amount;
        }

        return Task.FromResult((totalRequests, inputTokens, outputTokens, cacheTokens, costUsd));
    }

    private readonly Dictionary<string, Tag> _tags = new(StringComparer.Ordinal);

    public Task<IReadOnlyCollection<Tag>> ListTagsAsync(CancellationToken ct = default)
    {
        IReadOnlyCollection<Tag> tags = _tags.Values.OrderBy(t => t.DisplayName, StringComparer.Ordinal).ToList();
        return Task.FromResult(tags);
    }

    public Task UpsertTagAsync(Tag tag, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(tag);
        _tags[tag.Id] = tag;
        return Task.CompletedTask;
    }

    public Task<string?> GetPlatformSettingAsync(string key, CancellationToken ct = default)
        => Task.FromResult(_platformSettings.TryGetValue(key, out var value) ? value : null);

    public Task<IReadOnlyDictionary<string, string>> GetPlatformSettingsAsync(IReadOnlyCollection<string> keys, CancellationToken ct = default)
    {
        var result = new Dictionary<string, string>(keys.Count, StringComparer.Ordinal);
        foreach (var key in keys)
        {
            if (_platformSettings.TryGetValue(key, out var value))
                result[key] = value;
        }
        return Task.FromResult<IReadOnlyDictionary<string, string>>(result);
    }

    public Task SetPlatformSettingAsync(string key, string value, CancellationToken ct = default)
    {
        _platformSettings[key] = value;
        return Task.CompletedTask;
    }

    public Task<string?> HasPromo1EntryAsync(string userId, CancellationToken ct = default)
    {
        lock (_paymentSync)
        {
            var entry = _ledgerByIdempotencyKey.Values
                .FirstOrDefault(e => e.UserId == userId && e.IdempotencyKey == $"promo1:{userId}");
            return Task.FromResult(entry?.Id);
        }
    }

    public Task<LedgerEntry?> GetTelegramChannelBonusAsync(string userId, CancellationToken ct = default)
    {
        _ledgerByIdempotencyKey.TryGetValue($"telegram_channel_bonus:{userId}", out var entry);
        return Task.FromResult(entry is not null && entry.UserId == userId ? entry : null);
    }

    public Task<bool> HasUserHadPaidTopUpAsync(string userId, string? excludePaymentId = null, CancellationToken ct = default)
    {
        lock (_paymentSync)
        {
            var excludeKey = excludePaymentId is null ? null : $"payment:{excludePaymentId}";
            var hasPaid = _ledgerByIdempotencyKey.Values
                .Any(e => e.UserId == userId && e.IsUserPayment
                    && (excludeKey is null || e.IdempotencyKey != excludeKey));
            return Task.FromResult(hasPaid);
        }
    }

    public Task<bool> HasFirstTopUpBonusEntryAsync(string paymentId, CancellationToken ct = default)
    {
        lock (_paymentSync)
        {
            var exists = _ledgerByIdempotencyKey.ContainsKey($"first_top_up_bonus:{paymentId}");
            return Task.FromResult(exists);
        }
    }

    public Task UpdatePaymentBonusAsync(string paymentId, decimal bonusPercent, decimal bonusUsd, CancellationToken ct = default)
    {
        lock (_paymentSync)
        {
            if (_payments.TryGetValue(paymentId, out var payment))
                _payments[paymentId] = payment with { BonusPercent = bonusPercent, BonusUsd = bonusUsd };
        }
        return Task.CompletedTask;
    }

    public Task<(string? LedgerEntryId, decimal Amount)?> GetFirstTopUpBonusForPaymentAsync(string paymentId, CancellationToken ct = default)
    {
        lock (_paymentSync)
        {
            var key = $"first_top_up_bonus:{paymentId}";
            if (_ledgerByIdempotencyKey.TryGetValue(key, out var entry))
                return Task.FromResult<(string?, decimal)?>((entry.Id, entry.Amount.Amount));
            return Task.FromResult<(string?, decimal)?>((null, 0));
        }
    }

    public Task DeleteTagAsync(string id, CancellationToken ct = default)
    {
        _tags.Remove(id);
        foreach (var model in _models.Values)
        {
            if (model.TagIds?.Contains(id, StringComparer.Ordinal) != true)
            {
                continue;
            }

            _models[model.ModelId] = model with
            {
                TagIds = model.TagIds.Where(tagId => !string.Equals(tagId, id, StringComparison.Ordinal)).ToArray()
            };
        }

        return Task.CompletedTask;
    }

    public Task<Payment> CreatePaymentAsync(Payment payment, CancellationToken ct = default)
    {
        lock (_paymentSync)
        {
            var existing = _payments.Values.FirstOrDefault(p =>
                p.UserId == payment.UserId && p.ClientToken == payment.ClientToken);
            if (existing is not null)
                return Task.FromResult(existing);
            _payments.Add(payment.Id, payment);
            return Task.FromResult(payment);
        }
    }

    public Task<bool> AttachProviderRefAsync(string paymentId, string providerPaymentId, string? payUrl, DateTimeOffset? expiresAt, CancellationToken ct = default)
    {
        lock (_paymentSync)
        {
            if (!_payments.TryGetValue(paymentId, out var payment) || payment.Status != PaymentStatus.Created)
                return Task.FromResult(false);
            if (_payments.Values.Any(p => p.Provider == payment.Provider && p.ProviderPaymentId == providerPaymentId && p.Id != paymentId))
                return Task.FromResult(false);
            _payments[paymentId] = payment with
            {
                ProviderPaymentId = providerPaymentId,
                PayUrl = payUrl,
                ExpiresAtUtc = expiresAt,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            };
            return Task.FromResult(true);
        }
    }

    public Task<Payment?> GetPaymentAsync(string id, CancellationToken ct = default)
    {
        lock (_paymentSync)
            return Task.FromResult(_payments.GetValueOrDefault(id));
    }

    public Task<(IReadOnlyCollection<Payment> Items, bool HasMore)> ListPaymentsAsync(string userId, int limit, CancellationToken ct = default)
    {
        lock (_paymentSync)
        {
            var items = _payments.Values.Where(p => p.UserId == userId)
                .OrderByDescending(p => p.CreatedAtUtc).Take(limit + 1).ToArray();
            var hasMore = items.Length > limit;
            return Task.FromResult(((IReadOnlyCollection<Payment>)(hasMore ? items.Take(limit).ToArray() : items), hasMore));
        }
    }

    public Task<ConfirmOutcome> ConfirmPaymentAtomicAsync(PaymentEventInput evt, DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        lock (_paymentSync)
            return Task.FromResult(ConfirmPaymentAtomicUnsafe(evt, nowUtc));
    }

    private ConfirmOutcome ConfirmPaymentAtomicUnsafe(PaymentEventInput evt, DateTimeOffset nowUtc)
    {
        var payment = FindPaymentUnsafe(evt);
        if (payment is null)
            return new ConfirmOutcome(false, null, null, 0, ErrorCodes.PaymentNotFound);
        var paymentEvent = AddEventUnsafe(payment, evt, nowUtc);
        if (payment.Status == PaymentStatus.Paid)
        {
            MarkEventProcessedUnsafe(paymentEvent, nowUtc);
            return new ConfirmOutcome(false, payment, null, BalanceUnsafe(payment.UserId), null);
        }
        if (payment.Status != PaymentStatus.Created)
        {
            MarkEventProcessedUnsafe(paymentEvent, nowUtc);
            return new ConfirmOutcome(false, payment, null, BalanceUnsafe(payment.UserId), ErrorCodes.PaymentInvalidTransition);
        }
        if (payment.ProviderAmount != evt.ConfirmedAmount ||
            !string.Equals(payment.ProviderCurrency, evt.ConfirmedCurrency, StringComparison.OrdinalIgnoreCase))
        {
            _anomalies.Add(new BillingAnomaly(Guid.NewGuid().ToString("N"), payment.Id, "payment_amount_mismatch", "Confirmed amount or currency did not match payment.", nowUtc));
            MarkEventProcessedUnsafe(paymentEvent, nowUtc);
            return new ConfirmOutcome(false, payment, null, BalanceUnsafe(payment.UserId), ErrorCodes.PaymentAmountMismatch);
        }

        payment = payment with { Status = PaymentStatus.Paid, ConfirmedAtUtc = nowUtc, UpdatedAtUtc = nowUtc, LeaseOwner = null, LeaseUntilUtc = null };
        _payments[payment.Id] = payment;
        var ledger = _ledgerByIdempotencyKey.GetOrAdd($"payment:{payment.Id}", _ => new LedgerEntry(
            Guid.NewGuid().ToString("N"), payment.UserId, LedgerEntryType.ExternalTopUp,
            payment.CreditedUsd, $"payment:{payment.Id}", $"External payment {payment.Id}", nowUtc,
            IsUserPayment: true));
        // T-028: Keep denormalized balance in sync.
        _userBalances.AddOrUpdate(payment.UserId, ledger.Amount.Amount, (_, old) => old + ledger.Amount.Amount);
        EnqueueYandexMetrikaOfflineConversionUnsafe(
            $"topup_completed:{payment.Id}",
            payment.UserId,
            YandexMetrikaOfflineConversionTargets.TopUpCompleted,
            nowUtc,
            payment.ProviderAmount,
            payment.ProviderCurrency);
        MarkEventProcessedUnsafe(paymentEvent, nowUtc);
        return new ConfirmOutcome(true, payment, ledger.Id, BalanceUnsafe(payment.UserId), null);
    }

    public Task<ApplyOutcome> ApplyPaymentEventAtomicAsync(PaymentEventInput evt, DateTimeOffset nowUtc, bool autoReverseChargeback = false, CancellationToken ct = default)
    {
        lock (_paymentSync)
            return Task.FromResult(ApplyPaymentEventAtomicUnsafe(evt, nowUtc, autoReverseChargeback));
    }

    private ApplyOutcome ApplyPaymentEventAtomicUnsafe(PaymentEventInput evt, DateTimeOffset nowUtc, bool autoReverseChargeback)
    {
        var payment = FindPaymentUnsafe(evt);
        if (payment is null)
            return new ApplyOutcome(false, null, null, ErrorCodes.PaymentNotFound);
        var paymentEvent = AddEventUnsafe(payment, evt, nowUtc);
        var eventType = evt.EventType.ToLowerInvariant();
        var target = eventType switch
        {
            "canceled" => PaymentStatus.Canceled,
            "expired" => PaymentStatus.Expired,
            "refunded" => PaymentStatus.Refunded,
            "chargeback" => PaymentStatus.ChargedBack,
            _ => (PaymentStatus?)null
        };
        var valid = target.HasValue && (payment.Status == PaymentStatus.Created && target is PaymentStatus.Canceled or PaymentStatus.Expired ||
            payment.Status == PaymentStatus.Paid && target is PaymentStatus.Refunded or PaymentStatus.ChargedBack);
        if (!valid)
        {
            MarkEventProcessedUnsafe(paymentEvent, nowUtc);
            return new ApplyOutcome(false, payment, null, ErrorCodes.PaymentInvalidTransition);
        }

        payment = payment with
        {
            Status = target!.Value,
            CancelReason = evt.Reason,
            CanceledAtUtc = target is PaymentStatus.Canceled or PaymentStatus.Expired ? nowUtc : payment.CanceledAtUtc,
            UpdatedAtUtc = nowUtc,
            LeaseOwner = null,
            LeaseUntilUtc = null
        };
        _payments[payment.Id] = payment;
        LedgerEntry? ledger = null;
        if (target == PaymentStatus.Refunded || (target == PaymentStatus.ChargedBack && autoReverseChargeback))
        {
            var prefix = target == PaymentStatus.Refunded ? "refund" : "chargeback";
            ledger = _ledgerByIdempotencyKey.GetOrAdd($"{prefix}:{payment.Id}", _ => new LedgerEntry(
                Guid.NewGuid().ToString("N"), payment.UserId, LedgerEntryType.Correction,
                MoneyAmount.Usd(-payment.CreditedUsd.Amount), $"{prefix}:{payment.Id}",
                $"{target} payment {payment.Id}", nowUtc));
            // T-028: Keep denormalized balance in sync.
            _userBalances.AddOrUpdate(payment.UserId, ledger.Amount.Amount, (_, old) => old + ledger.Amount.Amount);

            // Reverse first top-up bonus if it exists
            var bonusKey = $"first_top_up_bonus:{payment.Id}";
            if (_ledgerByIdempotencyKey.TryGetValue(bonusKey, out var bonusEntry))
            {
                var bonusReverse = _ledgerByIdempotencyKey.GetOrAdd($"refund_bonus:{payment.Id}", _ => new LedgerEntry(
                    Guid.NewGuid().ToString("N"), payment.UserId, LedgerEntryType.Correction,
                    MoneyAmount.Usd(-bonusEntry.Amount.Amount), $"refund_bonus:{payment.Id}",
                    $"Reversed first top-up bonus for payment {payment.Id}", nowUtc));
                // T-028: Keep denormalized balance in sync.
                _userBalances.AddOrUpdate(payment.UserId, bonusReverse.Amount.Amount, (_, old) => old + bonusReverse.Amount.Amount);
            }
        }
        MarkEventProcessedUnsafe(paymentEvent, nowUtc);
        return new ApplyOutcome(true, payment, ledger?.Id, null);
    }

    public Task<IReadOnlyCollection<PaymentEvent>> ListUnprocessedEventsAsync(int limit, CancellationToken ct = default)
    {
        lock (_paymentSync)
            return Task.FromResult((IReadOnlyCollection<PaymentEvent>)_paymentEvents.Values.Where(e => !e.Processed).Take(limit).ToArray());
    }

    public Task<IReadOnlyCollection<Payment>> AcquireStalePaymentsAsync(string workerId, TimeSpan lease, DateTimeOffset olderThanUtc, int limit, CancellationToken ct = default)
    {
        lock (_paymentSync)
        {
            var now = DateTimeOffset.UtcNow;
            var stale = _payments.Values
                .Where(p => p.Status == PaymentStatus.Created
                    && p.CreatedAtUtc < olderThanUtc
                    && (p.LeaseOwner is null || p.LeaseUntilUtc < now))
                .OrderBy(p => p.CreatedAtUtc)
                .Take(limit)
                .ToList();
            var leaseUntil = now.Add(lease);
            foreach (var p in stale)
                _payments[p.Id] = p with { LeaseOwner = workerId, LeaseUntilUtc = leaseUntil, UpdatedAtUtc = now };
            return Task.FromResult<IReadOnlyCollection<Payment>>(stale.Select(p => _payments[p.Id]).ToList());
        }
    }

    public Task<int> AcquireUnprocessedEventsAsync(int limit, DateTimeOffset nowUtc, bool autoReverseChargeback = false, CancellationToken ct = default)
    {
        lock (_paymentSync)
        {
            var events = _paymentEvents.Values.Where(e => !e.Processed).Take(limit).ToArray();
            foreach (var evt in events)
            {
                var input = ToRecoveryInput(evt);
                if (string.Equals(evt.EventType, "paid", StringComparison.OrdinalIgnoreCase))
                    ConfirmPaymentAtomicUnsafe(input, nowUtc);
                else
                    ApplyPaymentEventAtomicUnsafe(input, nowUtc, autoReverseChargeback);
            }

            return Task.FromResult(events.Length);
        }
    }

    void IInMemoryBillingTestHooks.InjectPaymentEvent(PaymentEvent evt)
    {
        lock (_paymentSync)
            _paymentEvents[evt.Id] = evt;
    }

    private Payment? FindPaymentUnsafe(PaymentEventInput evt) =>
        _payments.Values.FirstOrDefault(p => p.Provider == evt.Provider &&
            ((!string.IsNullOrEmpty(evt.ProviderPaymentId) && p.ProviderPaymentId == evt.ProviderPaymentId) ||
             (!string.IsNullOrEmpty(evt.OrderId) && p.OrderId == evt.OrderId)));

    private PaymentEvent AddEventUnsafe(Payment payment, PaymentEventInput evt, DateTimeOffset nowUtc)
    {
        var existing = _paymentEvents.Values.FirstOrDefault(e => e.Provider == evt.Provider &&
            (!string.IsNullOrEmpty(evt.ProviderEventId)
                ? e.ProviderEventId == evt.ProviderEventId
                : e.PaymentId == payment.Id && e.EventType == evt.EventType));
        if (existing is not null)
            return existing;
        var added = new PaymentEvent(Guid.NewGuid().ToString("N"), payment.Id, evt.Provider, evt.ProviderEventId,
            evt.ProviderPaymentId, evt.EventType, evt.OrderId, evt.ConfirmedAmount, evt.ConfirmedCurrency,
            evt.Reason, evt.RawPayload, evt.SignatureOk, false, 0, nowUtc, null);
        _paymentEvents.Add(added.Id, added);
        return added;
    }

    private void MarkEventProcessedUnsafe(PaymentEvent paymentEvent, DateTimeOffset nowUtc) =>
        _paymentEvents[paymentEvent.Id] = paymentEvent with { Processed = true, Attempts = paymentEvent.Attempts + 1, ProcessedAtUtc = nowUtc };

    private static PaymentEventInput ToRecoveryInput(PaymentEvent evt) =>
        new(evt.Provider, evt.ProviderPaymentId, evt.OrderId, evt.EventType, evt.ConfirmedAmount,
            evt.ConfirmedCurrency, evt.Reason, evt.ProviderEventId, null, evt.SignatureOk);

    private decimal BalanceUnsafe(string userId) =>
        _userBalances.GetValueOrDefault(userId);

    public Task<IReadOnlyCollection<YandexMetrikaOfflineConversion>> AcquireYandexMetrikaOfflineConversionsAsync(
        string workerId,
        TimeSpan lease,
        DateTimeOffset nowUtc,
        int limit,
        CancellationToken ct = default)
    {
        lock (_paymentSync)
        {
            var due = _yandexMetrikaConversions.Values
                .Where(item =>
                    item.Status is YandexMetrikaOfflineConversionStatus.Pending
                        or YandexMetrikaOfflineConversionStatus.Reconciling
                        or YandexMetrikaOfflineConversionStatus.Uploaded
                    && item.NextAttemptAtUtc <= nowUtc
                    && (item.LeaseOwner is null || item.LeaseUntilUtc < nowUtc))
                .OrderBy(item => item.NextAttemptAtUtc)
                .ThenBy(item => item.OccurredAtUtc)
                .Take(limit)
                .Select(item => item with
                {
                    LeaseOwner = workerId,
                    LeaseUntilUtc = nowUtc.Add(lease),
                    UpdatedAtUtc = nowUtc
                })
                .ToArray();

            foreach (var item in due)
            {
                _yandexMetrikaConversions[item.DedupKey] = item;
            }

            return Task.FromResult<IReadOnlyCollection<YandexMetrikaOfflineConversion>>(due);
        }
    }

    public Task<string?> SetYandexMetrikaClientIdAsync(
        string id,
        string clientId,
        DateTimeOffset nowUtc,
        CancellationToken ct = default)
    {
        lock (_paymentSync)
        {
            var pair = _yandexMetrikaConversions.FirstOrDefault(item => item.Value.Id == id);
            if (pair.Value is null)
            {
                return Task.FromResult<string?>(null);
            }

            var resolved = pair.Value.ResolvedClientId ?? clientId;
            _yandexMetrikaConversions[pair.Key] = pair.Value with
            {
                ResolvedClientId = resolved,
                UpdatedAtUtc = nowUtc
            };
            return Task.FromResult<string?>(resolved);
        }
    }

    public Task UpdateYandexMetrikaOfflineConversionAsync(
        string id,
        YandexMetrikaOfflineConversionStatus status,
        DateTimeOffset nextAttemptAtUtc,
        long? uploadId,
        string? uploadStatus,
        string? lastError,
        DateTimeOffset nowUtc,
        CancellationToken ct = default)
    {
        lock (_paymentSync)
        {
            var pair = _yandexMetrikaConversions.FirstOrDefault(item => item.Value.Id == id);
            if (pair.Value is not null)
            {
                _yandexMetrikaConversions[pair.Key] = pair.Value with
                {
                    Status = status,
                    NextAttemptAtUtc = nextAttemptAtUtc,
                    UploadId = uploadId ?? pair.Value.UploadId,
                    UploadStatus = uploadStatus ?? pair.Value.UploadStatus,
                    LastError = lastError is { Length: > 512 } ? lastError[..512] : lastError,
                    Attempts = pair.Value.Attempts + 1,
                    LeaseOwner = null,
                    LeaseUntilUtc = null,
                    UpdatedAtUtc = nowUtc
                };
            }

            return Task.CompletedTask;
        }
    }

    private void EnqueueYandexMetrikaOfflineConversionUnsafe(
        string dedupKey,
        string userId,
        string target,
        DateTimeOffset occurredAtUtc,
        decimal? price,
        string? currency)
    {
        if (_yandexMetrikaConversions.ContainsKey(dedupKey))
        {
            return;
        }

        var id = Guid.NewGuid().ToString("N");
        _yandexMetrikaConversions[dedupKey] = new YandexMetrikaOfflineConversion(
            id,
            dedupKey,
            userId,
            target,
            occurredAtUtc,
            price,
            currency,
            null,
            YandexMetrikaOfflineConversionStatus.Pending,
            null,
            null,
            0,
            occurredAtUtc,
            null,
            null,
            $"orr:{id}",
            null,
            occurredAtUtc,
            occurredAtUtc);
    }

    private readonly Dictionary<string, ModelProvider> _modelProviders = new(StringComparer.Ordinal);

    public Task<IReadOnlyCollection<ModelProvider>> ListModelProvidersAsync(bool includeLogo = true, CancellationToken ct = default)
    {
        IReadOnlyCollection<ModelProvider> providers = _modelProviders.Values
            .OrderBy(p => p.DisplayName, StringComparer.Ordinal)
            .ToList();
        return Task.FromResult(providers);
    }

    public Task<ModelProvider?> GetModelProviderAsync(string id, CancellationToken ct = default) =>
        Task.FromResult(_modelProviders.GetValueOrDefault(id.ToLowerInvariant()));

    public Task UpsertModelProviderAsync(ModelProvider provider, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _modelProviders[provider.Id.ToLowerInvariant()] = provider;
        return Task.CompletedTask;
    }

    public Task<ModelProvider?> GetModelProviderLogoAsync(string id, CancellationToken ct = default) =>
        Task.FromResult(_modelProviders.GetValueOrDefault(id.ToLowerInvariant()));

    public Task DeleteModelProviderAsync(string id, CancellationToken ct = default)
    {
        _modelProviders.Remove(id);
        foreach (var model in _models.Values)
        {
            if (string.Equals(model.ProviderId, id, StringComparison.Ordinal))
                _models[model.ModelId] = model with { ProviderId = null };
        }
        return Task.CompletedTask;
    }

    private static ApiKeyLimitSummary CreateLimitSummary(
        string apiKeyId,
        MoneyAmount? dailyLimit,
        MoneyAmount? weeklyLimit,
        decimal dailySpent,
        decimal weeklySpent)
    {
        var dailySpentMoney = MoneyAmount.Usd(dailySpent);
        var weeklySpentMoney = MoneyAmount.Usd(weeklySpent);
        var dailyRemaining = MoneyAmount.Usd(dailyLimit.HasValue ? Math.Max(dailyLimit.Value.Amount - dailySpent, 0m) : 0m);
        var weeklyRemaining = MoneyAmount.Usd(weeklyLimit.HasValue ? Math.Max(weeklyLimit.Value.Amount - weeklySpent, 0m) : 0m);

        return new ApiKeyLimitSummary(
            apiKeyId,
            dailyLimit,
            weeklyLimit,
            dailySpentMoney,
            weeklySpentMoney,
            dailyRemaining,
            weeklyRemaining,
            dailyLimit.HasValue && dailySpent >= dailyLimit.Value.Amount,
            weeklyLimit.HasValue && weeklySpent >= weeklyLimit.Value.Amount);
    }

    public Task<UserUsageStats> GetUserUsageStatsAsync(
        string userId,
        DateTimeOffset summaryFromUtc,
        DateTimeOffset summaryToUtc,
        DateTimeOffset heatmapFromUtc,
        DateTimeOffset heatmapToUtc,
        CancellationToken ct = default)
    {
        var userRecords = _usageByRequestId.Values
            .Where(u => u.UserId == userId)
            .ToArray();

        // Обе границы включительно — как в PostgreSQL-реализации.
        var summaryRecords = userRecords
            .Where(u => u.CreatedAtUtc >= summaryFromUtc && u.CreatedAtUtc <= summaryToUtc)
            .ToArray();
        var heatmapRecords = userRecords
            .Where(u => u.CreatedAtUtc >= heatmapFromUtc && u.CreatedAtUtc <= heatmapToUtc)
            .ToArray();

        static IReadOnlyList<ActivityModelSummary> BuildModelSummaries(IEnumerable<UsageRecord> records) =>
            records
                .GroupBy(u => u.ModelId, StringComparer.Ordinal)
                .Select(g => new ActivityModelSummary(
                    g.Key,
                    g.LongCount(),
                    g.Sum(u => u.Usage.InputTokens),
                    g.Sum(u => u.Usage.OutputTokens),
                    g.Sum(u => u.Usage.CacheTokens),
                    MoneyAmount.Usd(g.Sum(u => u.Cost.Amount))))
                .OrderByDescending(m => m.Cost.Amount)
                .ThenByDescending(m => m.Requests)
                .ThenBy(m => m.ModelId, StringComparer.Ordinal)
                .ToArray();

        var models = BuildModelSummaries(summaryRecords);

        var dailyBuckets = heatmapRecords
            .GroupBy(u => DateOnly.FromDateTime(u.CreatedAtUtc.UtcDateTime))
            .OrderBy(g => g.Key)
            .Select(group =>
            {
                var groupRecords = group.ToArray();
                var dailyModels = groupRecords
                    .GroupBy(u => u.ModelId, StringComparer.Ordinal)
                    .Select(g => new DailyModelUsage(
                        g.Key,
                        g.LongCount(),
                        g.Sum(u => u.Usage.InputTokens),
                        g.Sum(u => u.Usage.OutputTokens),
                        g.Sum(u => u.Usage.CacheTokens),
                        MoneyAmount.Usd(g.Sum(u => u.Cost.Amount))))
                    .OrderByDescending(m => m.Cost.Amount)
                    .ThenByDescending(m => m.Requests)
                    .ThenBy(m => m.ModelId, StringComparer.Ordinal)
                    .ToArray();

                return new DailyTokenUsageBucket(
                    group.Key,
                    groupRecords.LongLength,
                    groupRecords.Sum(u => u.Usage.InputTokens),
                    groupRecords.Sum(u => u.Usage.OutputTokens),
                    groupRecords.Sum(u => u.Usage.CacheTokens),
                    MoneyAmount.Usd(groupRecords.Sum(u => u.Cost.Amount)),
                    dailyModels);
            })
            .ToArray();

        var stats = new UserUsageStats(
            summaryRecords.LongLength,
            summaryRecords.Sum(u => u.Usage.InputTokens),
            summaryRecords.Sum(u => u.Usage.OutputTokens),
            summaryRecords.Sum(u => u.Usage.CacheTokens),
            MoneyAmount.Usd(summaryRecords.Sum(u => u.Cost.Amount)),
            models,
            dailyBuckets);

        return Task.FromResult(stats);
    }

    public Task<DailyStatsResult> GetDailyStatsAsync(
        DateTimeOffset sinceUtc,
        IReadOnlyCollection<string>? excludeUserIds = null,
        IReadOnlyCollection<string>? newUserIds = null,
        CancellationToken ct = default)
    {
        var paid = _payments.Values
            .Where(p => p.Status == PaymentStatus.Paid && p.ConfirmedAtUtc >= sinceUtc)
            .ToList();

        var excludeSet = excludeUserIds is { Count: > 0 }
            ? new HashSet<string>(excludeUserIds, StringComparer.Ordinal)
            : null;

        var usageQuery = _usageByRequestId.Values
            .Where(u => u.CreatedAtUtc >= sinceUtc && (excludeSet == null || !excludeSet.Contains(u.UserId)))
            .ToList();

        var activeApiUsers = usageQuery
            .Select(u => u.UserId)
            .Distinct(StringComparer.Ordinal)
            .Count();

        var paidUserIds = _ledgerByIdempotencyKey.Values
            .Where(e => e.IsUserPayment)
            .Select(e => e.UserId)
            .ToHashSet(StringComparer.Ordinal);

        var userUsages = usageQuery
            .GroupBy(u => u.UserId)
            .Select(ug => new DailyUserUsageStat(
                UserId: ug.Key,
                TotalTokens: ug.Sum(u => u.Usage.TotalTokens),
                Cost: MoneyAmount.Usd(ug.Sum(u => u.Cost.Amount)),
                ModelUsages: ug
                    .GroupBy(u => u.ModelId)
                    .Select(mg => new DailyModelUsageStat(
                        ModelId: mg.Key,
                        TotalTokens: mg.Sum(u => u.Usage.TotalTokens),
                        Cost: MoneyAmount.Usd(mg.Sum(u => u.Cost.Amount)),
                        Requests: mg.Count()
                    ))
                    .OrderByDescending(m => m.Cost.Amount)
                    .ToList(),
                HasPaidTopup: paidUserIds.Contains(ug.Key),
                Balance: MoneyAmount.Usd(_userBalances.TryGetValue(ug.Key, out var bal) ? bal : 0m)
            ))
            .OrderByDescending(u => u.Cost.Amount)
            .ToList();

        var newUsers = newUserIds is { Count: > 0 }
            ? newUserIds.Select(id => new DailyNewUserStat(
                id,
                MoneyAmount.Usd(_userBalances.TryGetValue(id, out var b) ? b : 0m),
                paidUserIds.Contains(id)
            )).ToList()
            : (IReadOnlyList<DailyNewUserStat>)[];

        return Task.FromResult(new DailyStatsResult(
            paid.Count,
            paid.Sum(p => p.ProviderAmount),
            paid.Sum(p => p.CreditedUsd.Amount),
            activeApiUsers,
            userUsages,
            newUsers));
    }

    public Task<(int Inserted, int Duplicates)> InsertSubscriptionUsageAsync(
        string nodeId, IReadOnlyList<SubscriptionUsageInput> rows, CancellationToken ct = default)
    {
        var inserted = 0;
        var duplicates = 0;
        foreach (var row in rows)
        {
            if (_subscriptionUsage.TryAdd(row.UsageHistoryId, row)) inserted++;
            else duplicates++;
        }
        return Task.FromResult((inserted, duplicates));
    }

    public Task<int> InsertQuotaSnapshotsAsync(
        IReadOnlyList<QuotaSnapshotInput> snapshots, CancellationToken ct = default)
    {
        foreach (var snapshot in snapshots)
            _quotaSnapshots.Add(snapshot);
        return Task.FromResult(snapshots.Count);
    }

    public Task<DateTimeOffset?> GetUsageWatermarkAsync(string nodeId, CancellationToken ct = default) =>
        Task.FromResult(_usageWatermarks.TryGetValue(nodeId, out var value) ? value : (DateTimeOffset?)null);

    public Task SaveUsageWatermarkAsync(string nodeId, DateTimeOffset watermarkUtc, CancellationToken ct = default)
    {
        _usageWatermarks.AddOrUpdate(nodeId, watermarkUtc, (_, current) => watermarkUtc > current ? watermarkUtc : current);
        return Task.CompletedTask;
    }

    public Task UpsertSubscriptionAsync(UpsertSubscriptionInput input, CancellationToken ct = default)
    {
        _subscriptions[input.Id] = input;
        return Task.CompletedTask;
    }

    public Task<long> GetConsumedTokensAsync(
        IReadOnlyList<string> connectionIds,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken ct = default)
    {
        if (connectionIds.Count == 0) return Task.FromResult(0L);

        var ids = connectionIds.ToHashSet(StringComparer.Ordinal);
        var total = _subscriptionUsage.Values
            .Where(r => ids.Contains(r.ConnectionId)
                        && r.TimestampUtc >= fromUtc
                        && r.TimestampUtc <= toUtc)
            .Sum(r => r.TokensInput + r.TokensOutput + r.TokensCacheRead
                      + r.TokensCacheCreation + r.TokensReasoning);

        return Task.FromResult(total);
    }

    public Task<IReadOnlyList<SubscriptionModelLine>> GetModelUsageAsync(
        IReadOnlyList<string> connectionIds,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken ct = default)
    {
        if (connectionIds.Count == 0)
            return Task.FromResult<IReadOnlyList<SubscriptionModelLine>>([]);

        var ids = connectionIds.ToHashSet(StringComparer.Ordinal);
        // Каталога цен в памяти нет, поэтому стоимость не выводится (null), но расход
        // и разбивка по моделям считаются — этого достаточно для тестов логики окна.
        var lines = _subscriptionUsage.Values
            .Where(r => ids.Contains(r.ConnectionId)
                        && r.TimestampUtc >= fromUtc
                        && r.TimestampUtc <= toUtc)
            .GroupBy(r => new { r.Provider, r.Model })
            .Select(g => new SubscriptionModelLine(
                g.Key.Provider, g.Key.Model,
                g.Sum(r => r.TokensInput), g.Sum(r => r.TokensOutput),
                g.Sum(r => r.TokensCacheRead), g.Sum(r => r.TokensCacheCreation),
                g.Sum(r => r.TokensReasoning), g.Count(), g.Count(r => r.Success),
                new SubscriptionCost(null, null, null, null, null)))
            .OrderByDescending(m => m.ConsumedInput + m.ConsumedOutput + m.ConsumedCacheRead
                                    + m.ConsumedCacheCreation + m.ConsumedReasoning)
            .ToList();

        return Task.FromResult<IReadOnlyList<SubscriptionModelLine>>(lines);
    }

    public Task<IReadOnlyList<SubscriptionRawData>> ListSubscriptionsRawAsync(CancellationToken ct = default)
    {
        DateTimeOffset? watermark = _usageWatermarks.IsEmpty
            ? null
            : _usageWatermarks.Values.Min();

        var result = _subscriptions.Values.Select(sub =>
        {
            var ids = sub.ConnectionIds.ToHashSet(StringComparer.Ordinal);
            var rows = _subscriptionUsage.Values.Where(r => ids.Contains(r.ConnectionId)).ToList();
            var ok = rows.Where(r => r.Success).ToList();
            var snapshots = _quotaSnapshots.Where(s => ids.Contains(s.ConnectionId)).ToList();

            // In-memory репозиторий не держит каталог цен (billing.model_prices), поэтому
            // стоимость по моделям здесь не выводится: SubscriptionCost с null во всех
            // ставках — это честное «цены неизвестны», а не ноль рублей.
            var perModel = rows
                .GroupBy(r => new { r.Provider, r.Model })
                .Select(g =>
                {
                    var modelsOk = g.Where(r => r.Success).ToList();
                    return new SubscriptionModelLine(
                        g.Key.Provider, g.Key.Model,
                        g.Sum(r => r.TokensInput), g.Sum(r => r.TokensOutput),
                        g.Sum(r => r.TokensCacheRead), g.Sum(r => r.TokensCacheCreation),
                        g.Sum(r => r.TokensReasoning), g.Count(), modelsOk.Count,
                        new SubscriptionCost(null, null, null, null, null));
                })
                .OrderByDescending(m => m.ConsumedInput + m.ConsumedOutput + m.ConsumedCacheRead
                                        + m.ConsumedCacheCreation + m.ConsumedReasoning)
                .ToList();

            return new SubscriptionRawData(
                sub.Id, sub.Vendor, sub.Plan, sub.MonthlyPriceUsd, sub.LimitKind, sub.LimitUnit,
                sub.LimitValue, sub.ResetWindow, sub.StartsAtUtc, sub.EndsAtUtc, sub.Status,
                sub.ConnectionIds, rows.FirstOrDefault()?.Provider ?? "unknown",
                rows.Sum(r => r.TokensInput), rows.Sum(r => r.TokensOutput),
                rows.Sum(r => r.TokensCacheRead), rows.Sum(r => r.TokensCacheCreation),
                rows.Sum(r => r.TokensReasoning), rows.Count,
                ok.Sum(r => r.TokensInput), ok.Sum(r => r.TokensOutput),
                ok.Sum(r => r.TokensCacheRead), ok.Sum(r => r.TokensCacheCreation),
                ok.Sum(r => r.TokensReasoning), ok.Count,
                snapshots, watermark,
                rows.Count > 0 ? rows.Max(r => r.TimestampUtc) : null,
                perModel);
        }).ToList();

        return Task.FromResult<IReadOnlyList<SubscriptionRawData>>(result);
    }
}
