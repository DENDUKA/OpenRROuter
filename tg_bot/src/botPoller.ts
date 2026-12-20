// Long polling входящих Telegram updates (getUpdates) с offset и backoff при ошибках.
// Регистрирует команды меню (setMyCommands) при старте. Ошибки логируются без токенов
// и без текстов сообщений; цикл не роняет процесс.

import { sanitizeError, type SafeLogger } from './safelog.js';
import type { TelegramCommand, TelegramTransport, TelegramUpdate } from './telegram.js';

export interface UpdateProcessor {
  handleUpdate(update: TelegramUpdate): Promise<void>;
}

export interface TelegramUpdatePollerOptions {
  transport: TelegramTransport;
  processor: UpdateProcessor;
  commands: TelegramCommand[];
  pollTimeoutSeconds: number;
  logger?: SafeLogger;
  /** Подменяемый sleep для тестов. */
  sleep?: (ms: number) => Promise<void>;
  backoffBaseMs?: number;
  backoffMaxMs?: number;
}

export type PollOnceResult =
  | { ok: true; processed: number }
  | { ok: false; reason: string; status?: number; retryAfterMs?: number };

const DEFAULT_BACKOFF_BASE_MS = 1_000;
const DEFAULT_BACKOFF_MAX_MS = 30_000;
const RETRY_AFTER_CAP_MS = 60_000;

export class TelegramUpdatePoller {
  private offset: number | null = null;
  private stopped = false;
  private failures = 0;
  private loopPromise: Promise<void> | null = null;
  private wake: (() => void) | null = null;
  private readonly backoffBaseMs: number;
  private readonly backoffMaxMs: number;

  constructor(private readonly options: TelegramUpdatePollerOptions) {
    this.backoffBaseMs = options.backoffBaseMs ?? DEFAULT_BACKOFF_BASE_MS;
    this.backoffMaxMs = options.backoffMaxMs ?? DEFAULT_BACKOFF_MAX_MS;
  }

  get currentOffset(): number | null {
    return this.offset;
  }

  /** Запускает фоновый цикл: setMyCommands, затем бесконечный long polling. */
  start(): void {
    if (this.loopPromise !== null) return;
    this.stopped = false;
    this.loopPromise = this.loop();
  }

  /** Останавливает цикл; текущий запрос getUpdates доиграет до таймаута/ответа. */
  stop(): void {
    this.stopped = true;
    this.wake?.();
  }

  async wait(): Promise<void> {
    if (this.loopPromise !== null) await this.loopPromise;
  }

  /** Регистрирует набор команд меню. Ошибка не останавливает polling. */
  async registerCommands(): Promise<boolean> {
    try {
      const ok = await this.options.transport.setMyCommands(this.options.commands);
      if (!ok) {
        this.options.logger?.warn('telegram_commands_registration_failed', {});
        return false;
      }
      this.options.logger?.info('telegram_commands_registered', { count: this.options.commands.length });
      return true;
    } catch (err) {
      this.options.logger?.warn('telegram_commands_registration_error', {
        reason: sanitizeError(err, ''),
      });
      return false;
    }
  }

  /** Один запрос getUpdates и последовательная обработка полученных updates. */
  async pollOnce(): Promise<PollOnceResult> {
    let result;
    try {
      result = await this.options.transport.getUpdates(this.offset, this.options.pollTimeoutSeconds);
    } catch {
      return { ok: false, reason: 'network' };
    }
    if (!result.ok) {
      return {
        ok: false,
        reason: result.reason,
        ...(result.status !== undefined ? { status: result.status } : {}),
        ...(result.retryAfterMs !== undefined ? { retryAfterMs: result.retryAfterMs } : {}),
      };
    }

    let processed = 0;
    for (const update of result.updates) {
      if (update && typeof update === 'object' && typeof update.update_id === 'number' && Number.isFinite(update.update_id)) {
        const nextOffset = update.update_id + 1;
        if (this.offset === null || nextOffset > this.offset) this.offset = nextOffset;
      }
      processed++;
      try {
        await this.options.processor.handleUpdate(update);
      } catch (err) {
        this.options.logger?.error('telegram_update_processing_failed', {
          reason: sanitizeError(err, ''),
        });
      }
    }
    return { ok: true, processed };
  }

  private async loop(): Promise<void> {
    await this.registerCommands();
    while (!this.stopped) {
      const result = await this.pollOnce();
      if (this.stopped) break;
      if (result.ok) {
        this.failures = 0;
        continue;
      }
      this.failures++;
      const backoff = Math.min(this.backoffMaxMs, this.backoffBaseMs * 2 ** (this.failures - 1));
      const delay =
        result.retryAfterMs !== undefined && result.retryAfterMs > 0
          ? Math.min(result.retryAfterMs, RETRY_AFTER_CAP_MS)
          : backoff;
      this.options.logger?.warn('telegram_poll_failed', {
        reason: result.reason,
        ...(result.status !== undefined ? { status: result.status } : {}),
        attempt: this.failures,
        delayMs: delay,
      });
      await this.sleep(delay);
    }
  }

  private sleep(ms: number): Promise<void> {
    const customSleep = this.options.sleep;
    if (customSleep) return customSleep(ms);
    return new Promise<void>((resolve) => {
      const timer = setTimeout(() => {
        this.wake = null;
        resolve();
      }, ms);
      this.wake = () => {
        clearTimeout(timer);
        this.wake = null;
        resolve();
      };
    });
  }
}
