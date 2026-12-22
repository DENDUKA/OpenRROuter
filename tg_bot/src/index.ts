// Точка входа бота: HTTP API + воркер доставки + ежедневный сигнал.
// Best-effort: незавершённые события теряются при рестарте (устойчивость — BOT-002).

import { loadConfig } from './config.js';
import { TelegramUpdatePoller } from './botPoller.js';
import { QuotaBot } from './botUpdates.js';
import { formatEventNotification, type DailySummaryData } from './format.js';
import { HeartbeatScheduler, type DailySummaryFetcher } from './heartbeat.js';
import { QUOTA_MENU_COMMAND, QUOTA_MENU_DESCRIPTION } from './quotaFormat.js';
import { BoundedEventQueue } from './queue.js';
import { createSafeLogger, sanitizeError, type SafeLogger } from './safelog.js';
import { buildApp } from './server.js';
import { DeliveryStats } from './stats.js';
import { createTelegramTransport, type SendOutcome, type TelegramTransport } from './telegram.js';
import { createWebAppBotClient } from './webappBotApi.js';

async function runWorker(
  queue: BoundedEventQueue,
  transport: TelegramTransport,
  stats: DeliveryStats,
  logger: SafeLogger,
): Promise<void> {
  for (;;) {
    const item = await queue.take();
    if (item === null) return;
    try {
      const text = formatEventNotification(item.event);
      const outcome = await transport.sendMessage(text);
      const now = Date.now();
      if (outcome === 'sent') {
        stats.recordSupportSent(now);
        logger.info(`${item.event.type}_notified`, { eventId: item.event.id });
      } else {
        stats.recordDeliveryFailure(now);
        logger.warn('notify_failed', { eventId: item.event.id, outcome });
      }
    } catch (err) {
      stats.recordDeliveryFailure(Date.now());
      logger.error('worker_unexpected_error', { eventId: item.event.id, reason: sanitizeError(err, '') });
    }
  }
}

async function main(): Promise<void> {
  const { config, errors } = loadConfig();
  const logger = createSafeLogger();
  if (errors.length > 0) logger.error('bot_misconfigured', { fields: errors });

  const stats = new DeliveryStats();
  const queue = new BoundedEventQueue(config.queueMaxItems, config.dedupMemory);
  const transport = createTelegramTransport(
    { botToken: config.telegramBotToken, chatId: config.telegramChatId, apiBaseUrl: config.telegramApiBaseUrl },
    { logger, requestTimeoutMs: config.telegramRequestTimeoutMs },
  );
  // Отдельный бот канала: свой токен, используется только для getChatMember.
  // Пустой токен = проверка выключена; основной транспорт и polling не затрагиваются.
  const channelMemberTransport =
    config.telegramChannelBotToken.length > 0
      ? createTelegramTransport(
          {
            botToken: config.telegramChannelBotToken,
            chatId: config.telegramChatId,
            apiBaseUrl: config.telegramApiBaseUrl,
          },
          { logger, requestTimeoutMs: config.telegramRequestTimeoutMs },
        )
      : undefined;
  const app = buildApp({
    config,
    configErrors: errors,
    queue,
    stats,
    ...(channelMemberTransport !== undefined ? { channelMemberTransport } : {}),
  });

  void runWorker(queue, transport, stats, logger);

  let heartbeat: HeartbeatScheduler | null = null;
  if (config.heartbeatEnabled) {
    if (errors.length > 0) {
      logger.warn('heartbeat_skipped_misconfigured', {});
    } else {
      const sendHeartbeat = async (text: string): Promise<void> => {
        const outcome: SendOutcome = await transport.sendMessage(text);
        stats.recordHeartbeat(Date.now());
        if (outcome !== 'sent') logger.error('heartbeat_delivery_failed', { outcome });
      };

      const summaryFetcher: DailySummaryFetcher = {
        fetchSummary: async () => {
          try {
            const res = await fetch(`${config.webappBaseUrl}/internal/bot/daily-summary`, {
              headers: {
                authorization: `Bearer ${config.inboundAuthToken}`,
              },
              signal: AbortSignal.timeout(10_000),
            });
            if (!res.ok) return null;
            return (await res.json()) as DailySummaryData;
          } catch {
            return null;
          }
        },
      };

      heartbeat = new HeartbeatScheduler(
        sendHeartbeat,
        () => stats.snapshot(Date.now(), queue.size()),
        { summaryFetcher },
      );
    }
  }

  await app.listen({ port: config.port, host: '0.0.0.0' });
  logger.info('bot_started', { port: config.port, misconfigured: errors.length > 0 });
  heartbeat?.start();

  let poller: TelegramUpdatePoller | null = null;
  if (config.telegramPollingEnabled) {
    if (errors.length > 0) {
      logger.warn('telegram_polling_skipped_misconfigured', {});
    } else {
      const webapp = createWebAppBotClient({
        webappBaseUrl: config.webappBaseUrl,
        inboundAuthToken: config.inboundAuthToken,
        logger,
      });
      const quotaBot = new QuotaBot({
        chatId: config.telegramChatId,
        transport,
        webapp,
        logger,
      });
      poller = new TelegramUpdatePoller({
        transport,
        processor: quotaBot,
        commands: [{ command: QUOTA_MENU_COMMAND, description: QUOTA_MENU_DESCRIPTION }],
        pollTimeoutSeconds: config.telegramPollTimeoutSeconds,
        logger,
      });
      poller.start();
      logger.info('telegram_polling_started', {});
    }
  }

  let shuttingDown = false;
  const shutdown = (signal: string): void => {
    if (shuttingDown) return;
    shuttingDown = true;
    logger.info('bot_stopping', { signal });
    heartbeat?.stop();
    poller?.stop();
    queue.stop();
    void app.close().finally(() => process.exit(0));
  };
  process.on('SIGTERM', () => shutdown('SIGTERM'));
  process.on('SIGINT', () => shutdown('SIGINT'));
}

main().catch((err: unknown) => {
  const { config } = loadConfig();
  let reason = sanitizeError(err, config.telegramBotToken);
  if (config.telegramChannelBotToken.length > 0) {
    reason = reason.split(config.telegramChannelBotToken).join('***');
  }
  const line = JSON.stringify({
    t: new Date().toISOString(),
    level: 'error',
    msg: 'bot_fatal',
    reason,
  });
  process.stderr.write(line + '\n');
  process.exit(1);
});
