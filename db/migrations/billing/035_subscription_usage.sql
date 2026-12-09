-- db/migrations/billing/035_subscription_usage.sql
-- Учёт usage по подпискам нод (не $-биллинг): строки usage_history ноды, watermark сбора,
-- снапшоты квот и справочник подписок с привязкой connection → subscription.

create schema if not exists billing;

-- billing.subscription_usage: одна строка = одна строка usage_history ноды.
-- PK по usage_history_id: перекрытие окон при сборе не создаёт дубль,
-- поэтому двойного учёта нет по построению.
create table if not exists billing.subscription_usage (
    usage_history_id      bigint primary key,
    node_id               varchar(64)  not null,
    connection_id         varchar(64)  not null,
    provider              varchar(64)  not null,
    model                 varchar(256) not null,
    account_label         varchar(256),
    api_key_id            varchar(64),
    api_key_name          varchar(256),
    tokens_input          bigint not null,
    tokens_output         bigint not null,
    tokens_cache_read     bigint not null,
    tokens_cache_creation bigint not null default 0,
    tokens_reasoning      bigint not null default 0,
    success               boolean not null,
    status                varchar(32),
    usage_provenance      varchar(32) not null,
    timestamp_utc         timestamptz not null,
    collected_at_utc      timestamptz not null default now(),
    constraint ck_billing_subscription_usage_provenance
        check (usage_provenance in ('reported', 'estimated', 'unknown')),
    constraint ck_billing_subscription_usage_tokens
        check (tokens_input >= 0 and tokens_output >= 0 and tokens_cache_read >= 0
               and tokens_cache_creation >= 0 and tokens_reasoning >= 0)
);
create index if not exists ix_billing_subscription_usage_connection_time
    on billing.subscription_usage (connection_id, timestamp_utc desc);
create index if not exists ix_billing_subscription_usage_connection_success
    on billing.subscription_usage (connection_id, success, timestamp_utc desc);

-- Watermark: до какого момента данные по ноде полны. В БД, а не в памяти воркера,
-- поэтому рестарт Collector не сбрасывает сбор на начало истории.
create table if not exists billing.usage_collection_cursor (
    node_id        varchar(64) primary key,
    watermark_utc  timestamptz not null,
    updated_at_utc timestamptz not null default now()
);

-- Снапшоты квот. Провайдер отдаёт ПРОЦЕНТ остатка, а не токены:
-- у MiniMax used/total в ответе ноды — это проценты (used 22, total 100).
create table if not exists billing.subscription_quota_snapshots (
    id                bigserial primary key,
    connection_id     varchar(64) not null,
    window_key        varchar(64) not null,
    remaining_percent numeric(6,3) not null,
    reset_at_utc      timestamptz,
    collected_at_utc  timestamptz not null default now(),
    constraint ck_billing_quota_snapshots_percent
        check (remaining_percent >= 0 and remaining_percent <= 100)
);
create index if not exists ix_billing_quota_snapshots_connection_window
    on billing.subscription_quota_snapshots (connection_id, window_key, collected_at_utc desc);

-- Справочник подписок. limit_kind расширяемый: у разных подписок лимит
-- считается по-разному, формулы в схеме нет.
create table if not exists billing.subscriptions (
    id                varchar(64) primary key,
    vendor            varchar(128) not null,
    plan              varchar(128) not null,
    monthly_price_usd numeric(18, 6) not null,
    limit_kind        varchar(32) not null,
    limit_unit        varchar(32) not null,
    limit_value       numeric(18, 6),
    reset_window      varchar(32),
    starts_at_utc     timestamptz,
    ends_at_utc       timestamptz,
    status            varchar(32) not null,
    created_at_utc    timestamptz not null default now(),
    updated_at_utc    timestamptz not null default now(),
    constraint ck_billing_subscriptions_limit_kind
        check (limit_kind in ('tokens', 'credits', 'usd_allowance', 'rate_limit_window', 'unmetered')),
    constraint ck_billing_subscriptions_status
        check (status in ('active', 'expired', 'disabled')),
    constraint ck_billing_subscriptions_price
        check (monthly_price_usd >= 0)
);

-- Связь connection → subscription отдельной таблицей: привязка может меняться,
-- а историю usage переписывать нельзя.
create table if not exists billing.subscription_connections (
    connection_id   varchar(64) primary key,
    subscription_id varchar(64) not null references billing.subscriptions (id) on delete cascade,
    created_at_utc  timestamptz not null default now(),
    updated_at_utc  timestamptz not null default now()
);
create index if not exists ix_billing_subscription_connections_subscription
    on billing.subscription_connections (subscription_id);
