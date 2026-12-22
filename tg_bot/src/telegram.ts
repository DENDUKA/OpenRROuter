// Транспорт Telegram Bot API.
// Правила повторов (BOT-001):
//   - 429: ждём retry_after (с потолком), повторяем; всего не больше maxAttempts;
//   - 5xx: нарастающая пауза, повторяем в пределах maxAttempts;
//   - прочие 4xx: постоянная ошибка, без повтора;
//   - сбой подключения (connect error): запрос гарантированно не ушёл в Telegram,
//     повторяем до maxAttempts с нарастающей паузой;
//   - таймаут ответа/неизвестный сбой: результат «unknown» (запрос мог дойти), без повтора,
//     чтобы не плодить дубли; absolute exactly-once не обещается.
// Токен не попадает в логи: ошибки проходят через sanitizeError.

import { sanitizeError, type SafeLogger } from './safelog.js';

export type SendOutcome = 'sent' | 'failed' | 'unknown';

export interface TelegramInlineKeyboardButton {
  text: string;
  callback_data: string;
}

export interface TelegramInlineKeyboardMarkup {
  inline_keyboard: TelegramInlineKeyboardButton[][];
}

export interface SendMessageOptions {
  replyMarkup?: TelegramInlineKeyboardMarkup;
}

export interface TelegramCommand {
  command: string;
  description: string;
}

export interface TelegramChat {
  id: number | string;
  type?: string;
}

export interface TelegramUser {
  id: number;
  is_bot?: boolean;
  username?: string;
}

export interface TelegramMessage {
  message_id: number;
  from?: TelegramUser;
  chat: TelegramChat;
  date?: number;
  text?: string;
}

export interface TelegramCallbackQuery {
  id: string;
  from?: TelegramUser;
  message?: TelegramMessage;
  chat_instance?: string;
  data?: string;
}

export interface TelegramUpdate {
  update_id: number;
  message?: TelegramMessage;
  callback_query?: TelegramCallbackQuery;
}

export type GetUpdatesResult =
  | { ok: true; updates: TelegramUpdate[] }
  | {
      ok: false;
      reason: 'timeout' | 'connect' | 'network' | 'http' | 'invalid';
      status?: number;
      retryAfterMs?: number;
    };

export type ChatMemberStatus =
  | 'creator'
  | 'administrator'
  | 'member'
  | 'restricted'
  | 'left'
  | 'kicked';

export type GetChatMemberResult =
  | { ok: true; isMember: boolean; status: ChatMemberStatus }
  | {
      ok: false;
      reason: 'timeout' | 'connect' | 'network' | 'http' | 'api' | 'invalid';
      status?: number;
    };

/** Узкий контракт проверки членства: используется только отдельным ботом канала. */
export interface ChannelMemberChecker {
  getChatMember(chatId: string, userId: string): Promise<GetChatMemberResult>;
}

export interface TelegramTransport extends ChannelMemberChecker {
  sendMessage(text: string, options?: SendMessageOptions): Promise<SendOutcome>;
  answerCallbackQuery(callbackQueryId: string, text?: string): Promise<boolean>;
  setMyCommands(commands: TelegramCommand[]): Promise<boolean>;
  getUpdates(offset: number | null, timeoutSeconds: number): Promise<GetUpdatesResult>;
}

export interface TelegramTransportDeps {
  fetchFn?: typeof fetch;
  sleep?: (ms: number) => Promise<void>;
  logger?: SafeLogger;
  requestTimeoutMs?: number;
  maxAttempts?: number;
  maxRetryAfterMs?: number;
}

export interface TelegramOptions {
  botToken: string;
  chatId: string;
  /** По умолчанию https://api.telegram.org. Без завершающего '/'. */
  apiBaseUrl?: string;
}

const DEFAULT_REQUEST_TIMEOUT_MS = 30_000;
const DEFAULT_MAX_ATTEMPTS = 3;
const DEFAULT_MAX_RETRY_AFTER_MS = 30_000;

export function isConnectError(err: unknown): boolean {
  if (!err || typeof err !== 'object') return false;

  const checkSingle = (e: unknown): boolean => {
    if (!e || typeof e !== 'object') return false;
    const rec = e as Record<string, unknown>;
    if (rec.name === 'ConnectTimeoutError') return true;
    if (rec.syscall === 'connect' || rec.syscall === 'getaddrinfo') return true;
    if (typeof rec.code === 'string') {
      const connectCodes = [
        'ECONNREFUSED',
        'ENETUNREACH',
        'EHOSTUNREACH',
        'EADDRNOTAVAIL',
        'ENETDOWN',
        'ENOTFOUND',
        'ETIMEDOUT',
        'UND_ERR_CONNECT_TIMEOUT',
        'UND_ERR_SOCKET',
      ];
      if (connectCodes.includes(rec.code)) return true;
    }
    return false;
  };

  const anyErr = err as { cause?: unknown };
  if (checkSingle(anyErr)) return true;
  if (anyErr.cause && checkSingle(anyErr.cause)) return true;

  const cause = (anyErr.cause ?? anyErr) as { errors?: unknown[] };
  if (Array.isArray(cause.errors) && cause.errors.length > 0) {
    if (cause.errors.every(checkSingle)) return true;
  }

  return false;
}

async function readRetryAfterMs(res: Response): Promise<number> {
  try {
    const body = (await res.json()) as { parameters?: { retry_after?: number } };
    const seconds = body.parameters?.retry_after;
    return typeof seconds === 'number' && Number.isFinite(seconds) && seconds > 0 ? seconds * 1000 : 0;
  } catch {
    return 0;
  }
}

export function createTelegramTransport(options: TelegramOptions, deps: TelegramTransportDeps = {}): TelegramTransport {
  let activeChatId = options.chatId;
  const fetchFn = deps.fetchFn ?? fetch;
  const sleep =
    deps.sleep ?? ((ms: number) => new Promise<void>((resolve) => setTimeout(resolve, ms)));
  const logger = deps.logger;
  const requestTimeoutMs = deps.requestTimeoutMs ?? DEFAULT_REQUEST_TIMEOUT_MS;
  const maxAttempts = deps.maxAttempts ?? DEFAULT_MAX_ATTEMPTS;
  const maxRetryAfterMs = deps.maxRetryAfterMs ?? DEFAULT_MAX_RETRY_AFTER_MS;

  const apiBase = options.apiBaseUrl ?? 'https://api.telegram.org';

  async function sendMessage(text: string, sendOptions?: SendMessageOptions): Promise<SendOutcome> {
    const url = `${apiBase}/bot${options.botToken}/sendMessage`;
    const payload: Record<string, unknown> = {
      chat_id: activeChatId,
      text,
      link_preview_options: { is_disabled: true },
    };
    if (sendOptions?.replyMarkup) payload.reply_markup = sendOptions.replyMarkup;
    for (let attempt = 1; attempt <= maxAttempts; attempt++) {
      payload.chat_id = activeChatId;
      const controller = new AbortController();
      const timer = setTimeout(() => controller.abort(), requestTimeoutMs);
      let res: Response;
      try {
        res = await fetchFn(url, {
          method: 'POST',
          headers: { 'content-type': 'application/json' },
          body: JSON.stringify(payload),
          signal: controller.signal,
        });
      } catch (err) {
        clearTimeout(timer);
        if (isConnectError(err)) {
          if (attempt < maxAttempts) {
            logger?.warn('telegram_send_connect_retry', {
              attempt,
              reason: sanitizeError(err, options.botToken),
            });
            await sleep(attempt * 1000);
            continue;
          }
          logger?.error('telegram_send_connect_failed', {
            attempt,
            reason: sanitizeError(err, options.botToken),
          });
          return 'failed';
        }
        logger?.warn('telegram_send_unknown', { attempt, reason: sanitizeError(err, options.botToken) });
        return 'unknown';
      }
      clearTimeout(timer);

      if (res.ok) return 'sent';

      if (res.status === 429 || res.status >= 500) {
        const waitMs =
          res.status === 429
            ? Math.min(await readRetryAfterMs(res), maxRetryAfterMs) || attempt * 1000
            : attempt * 1000;
        if (attempt < maxAttempts) {
          await sleep(waitMs);
          continue;
        }
        logger?.warn('telegram_send_retries_exhausted', { attempt, status: res.status });
        return 'failed';
      }

      let description: string | undefined;
      let migrateToChatId: number | undefined;
      try {
        const body = (await res.json()) as {
          description?: string;
          parameters?: { migrate_to_chat_id?: number };
        };
        if (typeof body.description === 'string') {
          description = body.description.slice(0, 200);
        }
        if (typeof body.parameters?.migrate_to_chat_id === 'number') {
          migrateToChatId = body.parameters.migrate_to_chat_id;
        }
      } catch {
        // ignore parse error
      }

      if (migrateToChatId !== undefined) {
        logger?.warn('telegram_chat_migrated', {
          oldChatId: activeChatId,
          newChatId: migrateToChatId,
        });
        activeChatId = String(migrateToChatId);
        if (attempt < maxAttempts) {
          continue;
        }
      }

      logger?.error('telegram_send_rejected', {
        attempt,
        status: res.status,
        ...(description ? { description: sanitizeError(description, options.botToken) } : {}),
        ...(migrateToChatId !== undefined ? { migrateToChatId } : {}),
      });
      return 'failed';
    }
    return 'failed';
  }

  async function answerCallbackQuery(callbackQueryId: string, text?: string): Promise<boolean> {
    const url = `${apiBase}/bot${options.botToken}/answerCallbackQuery`;
    const payload: Record<string, unknown> = { callback_query_id: callbackQueryId };
    if (text) payload.text = text.slice(0, 200);
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), requestTimeoutMs);
    try {
      const res = await fetchFn(url, {
        method: 'POST',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify(payload),
        signal: controller.signal,
      });
      clearTimeout(timer);
      if (res.ok) return true;
      logger?.warn('telegram_answer_callback_failed', { status: res.status });
      return false;
    } catch (err) {
      clearTimeout(timer);
      logger?.warn('telegram_answer_callback_error', { reason: sanitizeError(err, options.botToken) });
      return false;
    }
  }

  async function setMyCommands(commands: TelegramCommand[]): Promise<boolean> {
    const url = `${apiBase}/bot${options.botToken}/setMyCommands`;
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), requestTimeoutMs);
    try {
      const res = await fetchFn(url, {
        method: 'POST',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify({ commands }),
        signal: controller.signal,
      });
      clearTimeout(timer);
      if (res.ok) return true;
      logger?.warn('telegram_set_my_commands_failed', { status: res.status });
      return false;
    } catch (err) {
      clearTimeout(timer);
      logger?.warn('telegram_set_my_commands_error', { reason: sanitizeError(err, options.botToken) });
      return false;
    }
  }

  async function getUpdates(offset: number | null, timeoutSeconds: number): Promise<GetUpdatesResult> {
    const url = `${apiBase}/bot${options.botToken}/getUpdates`;
    const pollRequestTimeoutMs = Math.max(requestTimeoutMs, timeoutSeconds * 1000 + 10_000);
    const payload: Record<string, unknown> = {
      timeout: timeoutSeconds,
      allowed_updates: ['message', 'callback_query'],
    };
    if (offset !== null) payload.offset = offset;
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), pollRequestTimeoutMs);
    let res: Response;
    try {
      res = await fetchFn(url, {
        method: 'POST',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify(payload),
        signal: controller.signal,
      });
    } catch (err) {
      clearTimeout(timer);
      const reason = controller.signal.aborted ? 'timeout' : isConnectError(err) ? 'connect' : 'network';
      return { ok: false, reason };
    }
    clearTimeout(timer);

    if (!res.ok) {
      let retryAfterMs: number | undefined;
      if (res.status === 429) {
        const waitMs = await readRetryAfterMs(res);
        if (waitMs > 0) retryAfterMs = waitMs;
      }
      return {
        ok: false,
        reason: 'http',
        status: res.status,
        ...(retryAfterMs !== undefined ? { retryAfterMs } : {}),
      };
    }

    try {
      const body = (await res.json()) as { ok?: unknown; result?: unknown };
      if (body.ok !== true || !Array.isArray(body.result)) return { ok: false, reason: 'invalid' };
      return { ok: true, updates: body.result as TelegramUpdate[] };
    } catch {
      return { ok: false, reason: 'invalid' };
    }
  }

  function numericOrString(value: string): number | string {
    if (/^-?\d+$/.test(value)) {
      const parsed = Number(value);
      if (Number.isSafeInteger(parsed)) return parsed;
    }
    return value;
  }

  /**
   * getChatMember для отдельного бота канала. Один запрос с таймаутом, без повторов.
   * Наружу возвращаются только нормализованные поля; тело ответа Telegram и токен
   * не попадают ни в результат, ни в логи (токен вырезается sanitizeError).
   */
  async function getChatMember(chatId: string, userId: string): Promise<GetChatMemberResult> {
    const url = `${apiBase}/bot${options.botToken}/getChatMember`;
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), requestTimeoutMs);
    let res: Response;
    try {
      res = await fetchFn(url, {
        method: 'POST',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify({
          chat_id: numericOrString(chatId),
          user_id: numericOrString(userId),
        }),
        signal: controller.signal,
      });
    } catch (err) {
      clearTimeout(timer);
      const reason = controller.signal.aborted ? 'timeout' : isConnectError(err) ? 'connect' : 'network';
      logger?.warn('telegram_get_chat_member_failed', {
        reason,
        error: sanitizeError(err, options.botToken),
      });
      return { ok: false, reason };
    }
    clearTimeout(timer);

    if (!res.ok) {
      logger?.warn('telegram_get_chat_member_failed', { reason: 'http', status: res.status });
      return { ok: false, reason: 'http', status: res.status };
    }

    try {
      const body = (await res.json()) as { ok?: unknown; result?: unknown };
      if (body.ok !== true) {
        logger?.warn('telegram_get_chat_member_failed', { reason: 'api' });
        return { ok: false, reason: 'api' };
      }
      const result = body.result;
      if (typeof result !== 'object' || result === null || Array.isArray(result)) {
        logger?.warn('telegram_get_chat_member_failed', { reason: 'invalid' });
        return { ok: false, reason: 'invalid' };
      }
      const record = result as Record<string, unknown>;
      const status = record.status;
      if (typeof status !== 'string') {
        logger?.warn('telegram_get_chat_member_failed', { reason: 'invalid' });
        return { ok: false, reason: 'invalid' };
      }
      switch (status) {
        case 'creator':
        case 'administrator':
        case 'member':
          return { ok: true, isMember: true, status };
        case 'restricted':
          return { ok: true, isMember: record.is_member === true, status };
        case 'left':
        case 'kicked':
          return { ok: true, isMember: false, status };
        default:
          logger?.warn('telegram_get_chat_member_failed', { reason: 'invalid' });
          return { ok: false, reason: 'invalid' };
      }
    } catch {
      logger?.warn('telegram_get_chat_member_failed', { reason: 'invalid' });
      return { ok: false, reason: 'invalid' };
    }
  }

  return { sendMessage, answerCallbackQuery, setMyCommands, getUpdates, getChatMember };
}
