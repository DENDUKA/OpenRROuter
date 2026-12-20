import { describe, expect, it } from 'vitest';
import { TelegramUpdatePoller } from '../src/botPoller.js';
import { QuotaBot } from '../src/botUpdates.js';
import { loadConfig } from '../src/config.js';
import {
  QUOTA_MENU_COMMAND,
  QUOTA_MENU_DESCRIPTION,
  buildNodeCallbackData,
  formatNodeQuotasMessage,
  formatNodesMessage,
  parseNodeCallbackData,
} from '../src/quotaFormat.js';
import type { SafeLogger } from '../src/safelog.js';
import { createTelegramTransport, type TelegramUpdate } from '../src/telegram.js';
import {
  createWebAppBotClient,
  type BotNode,
  type BotNodeQuotas,
  type BotProviderQuota,
} from '../src/webappBotApi.js';

const BOT_TOKEN = 'synthetic-bot-token';
const CHAT_ID = '777000';
const INBOUND_AUTH = 'synthetic-inbound-token';
const TG_BASE = 'https://telegram.test';
const WEBAPP = 'http://webapp.test';

interface RecordedCall {
  url: string;
  method: string;
  body: Record<string, unknown> | null;
  headers: Record<string, string>;
}

type Handler = (call: RecordedCall) => Response | Error;

interface HarnessHandlers {
  telegram?: Record<string, Handler>;
  webapp?: Handler;
}

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'content-type': 'application/json' },
  });
}

function makeLogger() {
  const entries: Array<{ level: string; msg: string; fields?: Record<string, unknown> }> = [];
  const push = (level: string) => (msg: string, fields?: Record<string, unknown>) => {
    entries.push({ level, msg, fields });
  };
  const logger: SafeLogger = {
    debug: push('debug'),
    info: push('info'),
    warn: push('warn'),
    error: push('error'),
  };
  return { logger, entries, serialized: () => JSON.stringify(entries) };
}

function createHarness(handlers: HarnessHandlers = {}) {
  const calls: RecordedCall[] = [];
  const log = makeLogger();
  const fetchFn = (async (input: string | URL | Request, init?: RequestInit) => {
    const url = String(input);
    const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null;
    const headers: Record<string, string> = {};
    const rawHeaders = (init?.headers ?? {}) as Record<string, string>;
    for (const [key, value] of Object.entries(rawHeaders)) headers[key.toLowerCase()] = String(value);
    const call: RecordedCall = { url, method: init?.method ?? 'GET', body, headers };
    calls.push(call);

    if (url.startsWith(TG_BASE)) {
      const method = url.slice(url.lastIndexOf('/') + 1);
      const handler = handlers.telegram?.[method];
      if (handler) {
        const out = handler(call);
        if (out instanceof Error) throw out;
        return out;
      }
      if (method === 'sendMessage') return jsonResponse({ ok: true, result: { message_id: 1 } });
      if (method === 'answerCallbackQuery') return jsonResponse({ ok: true, result: true });
      if (method === 'setMyCommands') return jsonResponse({ ok: true, result: true });
      if (method === 'getUpdates') return jsonResponse({ ok: true, result: [] });
      throw new Error(`unexpected Telegram method: ${method}`);
    }
    if (url.startsWith(WEBAPP)) {
      const out = handlers.webapp?.(call);
      if (!out) return jsonResponse({ error: 'not_found' }, 404);
      if (out instanceof Error) throw out;
      return out;
    }
    throw new Error(`unexpected URL: ${url}`);
  }) as typeof fetch;

  const sleeps: number[] = [];
  const transport = createTelegramTransport(
    { botToken: BOT_TOKEN, chatId: CHAT_ID, apiBaseUrl: TG_BASE },
    {
      fetchFn,
      logger: log.logger,
      sleep: async (ms) => {
        sleeps.push(ms);
      },
    },
  );
  const webapp = createWebAppBotClient({
    webappBaseUrl: WEBAPP,
    inboundAuthToken: INBOUND_AUTH,
    fetchFn,
    logger: log.logger,
  });
  const bot = new QuotaBot({ chatId: CHAT_ID, transport, webapp, logger: log.logger });

  const makePoller = (
    overrides: Partial<ConstructorParameters<typeof TelegramUpdatePoller>[0]> = {},
  ): TelegramUpdatePoller =>
    new TelegramUpdatePoller({
      transport,
      processor: bot,
      commands: [{ command: QUOTA_MENU_COMMAND, description: QUOTA_MENU_DESCRIPTION }],
      pollTimeoutSeconds: 0,
      logger: log.logger,
      sleep: async (ms) => {
        sleeps.push(ms);
      },
      ...overrides,
    });

  const telegramCalls = (method: string) => calls.filter((c) => c.url.endsWith(`/${method}`));
  const sendCalls = () => telegramCalls('sendMessage');

  return { calls, log, transport, webapp, bot, makePoller, sleeps, telegramCalls, sendCalls };
}

const node1: BotNode = { nodeId: 'node-1', name: 'Основная нода', status: 'Healthy' };
const node2: BotNode = { nodeId: 'node-2', name: 'Резервная нода', status: 'Unhealthy' };
const nodesPayload = { nodes: [node1, node2] };

const quotasPayload: BotNodeQuotas = {
  nodeId: 'node-1',
  nodeName: 'Основная нода',
  apiError: null,
  providers: [
    {
      connectionId: 'c1',
      provider: 'antigravity',
      name: 'acc-main',
      isActive: true,
      quotaSupported: true,
      error: null,
      quotas: [
        { label: 'gemini-3-pro', remainingPercentage: 87.5, resetAt: '2026-12-20T10:00:00Z', unlimited: false },
        { label: 'requests', remainingPercentage: 100, resetAt: null, unlimited: true },
      ],
    },
    {
      connectionId: 'c2',
      provider: 'minimax',
      name: 'coding-plan',
      isActive: false,
      quotaSupported: false,
      error: null,
      quotas: [],
    },
    {
      connectionId: 'c3',
      provider: 'openai',
      name: '',
      isActive: true,
      quotaSupported: true,
      error: 'timeout',
      quotas: [],
    },
    {
      connectionId: 'c4',
      provider: 'claude',
      name: 'side',
      isActive: true,
      quotaSupported: true,
      error: null,
      quotas: [],
    },
  ],
};

function messageUpdate(updateId: number, chatId: string, text: string): TelegramUpdate {
  return {
    update_id: updateId,
    message: { message_id: 1, chat: { id: chatId, type: 'private' }, text },
  };
}

function callbackUpdate(
  updateId: number,
  chatId: string | undefined,
  data: string,
  queryId = 'cb-1',
): TelegramUpdate {
  return {
    update_id: updateId,
    callback_query: {
      id: queryId,
      data,
      ...(chatId !== undefined ? { message: { message_id: 2, chat: { id: chatId } } } : {}),
    },
  };
}

function nodesWebappHandler(call: RecordedCall): Response {
  if (call.url === `${WEBAPP}/internal/bot/nodes`) return jsonResponse(nodesPayload);
  return jsonResponse({ error: 'not_found' }, 404);
}

describe('конфигурация polling', () => {
  const baseEnv = {
    TELEGRAM_BOT_TOKEN: BOT_TOKEN,
    TELEGRAM_CHAT_ID: CHAT_ID,
    INBOUND_AUTH_TOKEN: INBOUND_AUTH,
  };

  it('имеет безопасные значения по умолчанию и допускает переопределение', () => {
    const defaults = loadConfig({ ...baseEnv });
    expect(defaults.errors).toEqual([]);
    expect(defaults.config.telegramPollingEnabled).toBe(true);
    expect(defaults.config.telegramPollTimeoutSeconds).toBe(25);

    const overridden = loadConfig({
      ...baseEnv,
      TELEGRAM_POLLING_ENABLED: 'false',
      TELEGRAM_POLL_TIMEOUT_SECONDS: '10',
    }).config;
    expect(overridden.telegramPollingEnabled).toBe(false);
    expect(overridden.telegramPollTimeoutSeconds).toBe(10);

    expect(loadConfig({ ...baseEnv, TELEGRAM_POLL_TIMEOUT_SECONDS: '0' }).config.telegramPollTimeoutSeconds).toBe(0);
    expect(loadConfig({ ...baseEnv, TELEGRAM_POLL_TIMEOUT_SECONDS: '999' }).config.telegramPollTimeoutSeconds).toBe(25);
  });
});

describe('setMyCommands', () => {
  it('регистрирует ровно одну команду меню с нужным описанием', async () => {
    const h = createHarness();
    const poller = h.makePoller();
    expect(await poller.registerCommands()).toBe(true);

    const setCalls = h.telegramCalls('setMyCommands');
    expect(setCalls).toHaveLength(1);
    expect(setCalls[0]?.url).toBe(`${TG_BASE}/bot${BOT_TOKEN}/setMyCommands`);
    expect(setCalls[0]?.body?.commands).toEqual([
      { command: QUOTA_MENU_COMMAND, description: QUOTA_MENU_DESCRIPTION },
    ]);
    expect(QUOTA_MENU_DESCRIPTION).toBe('Получить квоты провайдеров подключенных к нодам');
  });
});

describe('команда меню → список нод', () => {
  it('команда /quotas присылает сообщение с inline-кнопками названий нод', async () => {
    const h = createHarness({ webapp: nodesWebappHandler });
    await h.bot.handleUpdate(messageUpdate(1, CHAT_ID, '/quotas'));

    const webCalls = h.calls.filter((c) => c.url.startsWith(WEBAPP));
    expect(webCalls).toHaveLength(1);
    expect(webCalls[0]?.url).toBe(`${WEBAPP}/internal/bot/nodes`);
    expect(webCalls[0]?.headers.authorization).toBe(`Bearer ${INBOUND_AUTH}`);

    const sends = h.sendCalls();
    expect(sends).toHaveLength(1);
    expect(sends[0]?.body?.chat_id).toBe(CHAT_ID);
    expect(String(sends[0]?.body?.text)).toContain('Выберите ноду');
    expect(sends[0]?.body?.reply_markup).toEqual({
      inline_keyboard: [
        [{ text: 'Основная нода', callback_data: 'node:node-1' }],
        [{ text: 'Резервная нода', callback_data: 'node:node-2' }],
      ],
    });
  });

  it('принимает команду с упоминанием бота (/quotas@RawrterBot)', async () => {
    const h = createHarness({ webapp: nodesWebappHandler });
    await h.bot.handleUpdate(messageUpdate(1, CHAT_ID, '/quotas@RawrterBot'));
    expect(h.sendCalls()).toHaveLength(1);
  });

  it('пустой список нод отправляет текст без кнопок', async () => {
    const h = createHarness({
      webapp: (call) =>
        call.url === `${WEBAPP}/internal/bot/nodes`
          ? jsonResponse({ nodes: [] })
          : jsonResponse({ error: 'not_found' }, 404),
    });
    await h.bot.handleUpdate(messageUpdate(1, CHAT_ID, '/quotas'));
    const sends = h.sendCalls();
    expect(sends).toHaveLength(1);
    expect(String(sends[0]?.body?.text)).toContain('Список нод пуст');
    expect(sends[0]?.body).not.toHaveProperty('reply_markup');
  });
});

describe('callback_query → сводка квот', () => {
  it('отвечает answerCallbackQuery и присылает одно сообщение со сводкой', async () => {
    const h = createHarness({
      webapp: (call) => {
        if (call.url === `${WEBAPP}/internal/bot/nodes/node-1/provider-quotas`) {
          return jsonResponse(quotasPayload);
        }
        return jsonResponse({ error: 'not_found' }, 404);
      },
    });
    await h.bot.handleUpdate(callbackUpdate(10, CHAT_ID, 'node:node-1', 'cb-42'));

    const answers = h.telegramCalls('answerCallbackQuery');
    expect(answers).toHaveLength(1);
    expect(answers[0]?.body).toEqual({ callback_query_id: 'cb-42' });

    const webCalls = h.calls.filter((c) => c.url.startsWith(WEBAPP));
    expect(webCalls).toHaveLength(1);
    expect(webCalls[0]?.url).toBe(`${WEBAPP}/internal/bot/nodes/node-1/provider-quotas`);
    expect(webCalls[0]?.headers.authorization).toBe(`Bearer ${INBOUND_AUTH}`);

    const sends = h.sendCalls();
    expect(sends).toHaveLength(1);
    expect(sends[0]?.body).not.toHaveProperty('reply_markup');
    const text = String(sends[0]?.body?.text);
    expect(text).toContain('Остатки квот провайдеров');
    expect(text).toContain('Нода: Основная нода');
    expect(text).toContain('antigravity / acc-main');
    expect(text).toContain('gemini-3-pro: 87.5%');
    expect(text).toContain('сброс 20.12 10:00 UTC');
    expect(text).toContain('requests: ∞');
    expect(text).toContain('minimax / coding-plan (неактивно)');
    expect(text).toContain('квоты не поддерживаются');
    expect(text).toContain('openai');
    expect(text).toContain('⚠️ ошибка: timeout');
    expect(text).toContain('нет данных о квотах');
    expect(text.length).toBeLessThanOrEqual(4096);
  });

  it('antigravity в сообщении бота: только gemini_weekly и gemini_session', async () => {
    const payload: BotNodeQuotas = {
      nodeId: 'node-1',
      nodeName: 'Основная нода',
      apiError: null,
      providers: [
        {
          connectionId: 'c1',
          provider: 'antigravity',
          name: 'acc-main',
          isActive: true,
          quotaSupported: true,
          error: null,
          quotas: [
            { label: 'gemini-4-pro', remainingPercentage: 38.1, resetAt: '2026-12-23T14:59:58Z', unlimited: false },
            { label: 'gemini_session', remainingPercentage: 100, resetAt: null, unlimited: false },
            { label: 'claude_gpt_weekly', remainingPercentage: 60, resetAt: '2026-12-23T14:59:58Z', unlimited: false },
            { label: 'gemini_weekly', remainingPercentage: 38.1, resetAt: '2026-12-23T14:59:58Z', unlimited: false },
            { label: 'claude_gpt_session', remainingPercentage: 55, resetAt: null, unlimited: false },
            { label: 'claude-sonnet-4', remainingPercentage: 70, resetAt: null, unlimited: false },
          ],
        },
      ],
    };
    const h = createHarness({
      webapp: (call) =>
        call.url === `${WEBAPP}/internal/bot/nodes/node-1/provider-quotas`
          ? jsonResponse(payload)
          : jsonResponse({ error: 'not_found' }, 404),
    });
    await h.bot.handleUpdate(callbackUpdate(10, CHAT_ID, 'node:node-1', 'cb-ag'));

    const sends = h.sendCalls();
    expect(sends).toHaveLength(1);
    const text = String(sends[0]?.body?.text);
    expect(text).toContain('antigravity / acc-main');
    expect(text).toContain('gemini_weekly: 38.1% (сброс 23.12 14:59 UTC)');
    expect(text).toContain('gemini_session: 100%');
    expect(text).not.toContain('claude_gpt');
    expect(text).not.toContain('gemini-4-');
    expect(text).not.toContain('claude-sonnet');
  });

  it('отвечает на неизвестную кнопку и не падает', async () => {
    const h = createHarness();
    await h.bot.handleUpdate(callbackUpdate(11, CHAT_ID, 'other:data', 'cb-unknown'));
    const answers = h.telegramCalls('answerCallbackQuery');
    expect(answers).toHaveLength(1);
    expect(answers[0]?.body?.text).toBe('Кнопка не распознана.');
    expect(h.sendCalls()).toHaveLength(0);
    expect(h.calls.filter((c) => c.url.startsWith(WEBAPP))).toHaveLength(0);
  });

  it('нода не найдена (404 WebApp) → short сообщение и answerCallbackQuery', async () => {
    const h = createHarness({
      webapp: () => jsonResponse({ error: 'node_not_found' }, 404),
    });
    await h.bot.handleUpdate(callbackUpdate(12, CHAT_ID, 'node:missing', 'cb-404'));
    expect(h.telegramCalls('answerCallbackQuery')).toHaveLength(1);
    const sends = h.sendCalls();
    expect(sends).toHaveLength(1);
    expect(String(sends[0]?.body?.text)).toContain('Нода не найдена');
  });
});

describe('доступ только из чата TELEGRAM_CHAT_ID', () => {
  it('молча игнорирует сообщения и callback из чужих чатов и без чата', async () => {
    const h = createHarness();
    await h.bot.handleUpdate(messageUpdate(1, '999', '/quotas'));
    await h.bot.handleUpdate(callbackUpdate(2, '999', 'node:node-1'));
    await h.bot.handleUpdate(callbackUpdate(3, undefined, 'node:node-1'));
    expect(h.calls).toHaveLength(0);
    expect(h.log.entries).toHaveLength(0);
  });

  it('игнорирует посторонние сообщения в разрешённом чате', async () => {
    const h = createHarness();
    await h.bot.handleUpdate(messageUpdate(1, CHAT_ID, 'обычный текст без команды'));
    await h.bot.handleUpdate(messageUpdate(2, CHAT_ID, '/other'));
    expect(h.calls).toHaveLength(0);
  });
});

describe('ошибки WebApp', () => {
  it('503 service_unavailable (WebApp без настроенного токена) → сообщение о недоступности сайта', async () => {
    const h = createHarness({
      webapp: () => jsonResponse({ error: 'service_unavailable' }, 503),
    });
    await h.bot.handleUpdate(messageUpdate(1, CHAT_ID, '/quotas'));
    const sends = h.sendCalls();
    expect(sends).toHaveLength(1);
    expect(String(sends[0]?.body?.text)).toContain('Сервис сайта временно недоступен');
    expect(String(sends[0]?.body?.text)).not.toContain('Сервис нод');
  });

  it('401 unauthorized → понятное сообщение об ошибке доступа', async () => {
    const h = createHarness({
      webapp: () => jsonResponse({ error: 'unauthorized' }, 401),
    });
    await h.bot.handleUpdate(messageUpdate(1, CHAT_ID, '/quotas'));
    const sends = h.sendCalls();
    expect(sends).toHaveLength(1);
    expect(String(sends[0]?.body?.text)).toContain('Ошибка доступа к данным сайта');
  });

  it('недоступность ControlPlane (503) → короткое сообщение пользователю', async () => {
    const h = createHarness({
      webapp: () => jsonResponse({ error: 'control_plane_unavailable' }, 503),
    });
    await expect(h.bot.handleUpdate(messageUpdate(1, CHAT_ID, '/quotas'))).resolves.toBeUndefined();
    const sends = h.sendCalls();
    expect(sends).toHaveLength(1);
    expect(String(sends[0]?.body?.text)).toContain('Сервис нод временно недоступен');
    expect(sends[0]?.body).not.toHaveProperty('reply_markup');
    expect(h.log.serialized()).not.toContain(INBOUND_AUTH);
  });

  it('сетевая ошибка WebApp → понятное сообщение, процесс не падает', async () => {
    const h = createHarness({
      webapp: () => new Error(`connect ECONNREFUSED ${INBOUND_AUTH}`),
    });
    await h.bot.handleUpdate(messageUpdate(1, CHAT_ID, '/quotas'));
    const sends = h.sendCalls();
    expect(sends).toHaveLength(1);
    expect(String(sends[0]?.body?.text)).toContain('Сайт недоступен');
    expect(h.log.serialized()).not.toContain(INBOUND_AUTH);
  });

  it('ошибка ControlPlane (502) при загрузке квот → короткое сообщение', async () => {
    const h = createHarness({
      webapp: () => jsonResponse({ error: 'control_plane_error' }, 502),
    });
    await h.bot.handleUpdate(callbackUpdate(1, CHAT_ID, 'node:node-1'));
    const sends = h.sendCalls();
    expect(sends).toHaveLength(1);
    expect(String(sends[0]?.body?.text)).toContain('Сервис нод вернул ошибку');
  });

  it('неожиданный формат JSON → сообщение об ошибке без исключения', async () => {
    const h = createHarness({ webapp: () => jsonResponse({ unexpected: true }) });
    await h.bot.handleUpdate(messageUpdate(1, CHAT_ID, '/quotas'));
    const sends = h.sendCalls();
    expect(sends).toHaveLength(1);
    expect(String(sends[0]?.body?.text)).toContain('неожиданный формат');
  });
});

describe('ошибки Telegram и long polling', () => {
  it('pollOnce обрабатывает updates, двигает offset и фильтрует чужие чаты', async () => {
    const h = createHarness({
      telegram: {
        getUpdates: (call) => {
          if (call.body?.offset === undefined) {
            return jsonResponse({
              ok: true,
              result: [
                messageUpdate(41, CHAT_ID, '/quotas'),
                messageUpdate(42, '999', '/quotas'),
              ],
            });
          }
          return jsonResponse({ ok: true, result: [] });
        },
      },
      webapp: nodesWebappHandler,
    });
    const poller = h.makePoller();
    const first = await poller.pollOnce();
    expect(first).toEqual({ ok: true, processed: 2 });
    expect(poller.currentOffset).toBe(43);
    expect(h.sendCalls()).toHaveLength(1);

    await poller.pollOnce();
    const getCalls = h.telegramCalls('getUpdates');
    expect(getCalls).toHaveLength(2);
    expect(getCalls[0]?.body).toMatchObject({
      timeout: 0,
      allowed_updates: ['message', 'callback_query'],
    });
    expect(getCalls[0]?.body).not.toHaveProperty('offset');
    expect(getCalls[1]?.body?.offset).toBe(43);
  });

  it('цикл polling переживает ошибки Telegram с нарастающей паузой', async () => {
    let pollCount = 0;
    const h = createHarness({
      telegram: {
        getUpdates: () => {
          pollCount++;
          if (pollCount <= 2) return jsonResponse({ ok: false }, 502);
          return jsonResponse({ ok: true, result: [] });
        },
      },
    });
    const delays: number[] = [];
    let poller!: TelegramUpdatePoller;
    poller = h.makePoller({
      sleep: async (ms) => {
        delays.push(ms);
        if (delays.length >= 2) poller.stop();
      },
    });
    poller.start();
    await poller.wait();

    expect(pollCount).toBe(2);
    expect(delays).toEqual([1000, 2000]);
    expect(h.calls[0]?.url).toBe(`${TG_BASE}/bot${BOT_TOKEN}/setMyCommands`);
    const failureLogs = h.log.entries.filter((e) => e.msg === 'telegram_poll_failed');
    expect(failureLogs.length).toBeGreaterThanOrEqual(2);
    expect(failureLogs[0]?.fields?.delayMs).toBe(1000);
    expect(h.log.serialized()).not.toContain(BOT_TOKEN);
    expect(h.log.serialized()).not.toContain(INBOUND_AUTH);
  });

  it('уважает retry_after при 429 от getUpdates', async () => {
    const h = createHarness({
      telegram: {
        getUpdates: () => jsonResponse({ ok: false, parameters: { retry_after: 3 } }, 429),
      },
    });
    const delays: number[] = [];
    let poller!: TelegramUpdatePoller;
    poller = h.makePoller({
      sleep: async (ms) => {
        delays.push(ms);
        poller.stop();
      },
    });
    poller.start();
    await poller.wait();
    expect(delays).toEqual([3000]);
  });

  it('сбой setMyCommands при старте не останавливает polling и не логирует токен', async () => {
    let polled = false;
    let poller!: TelegramUpdatePoller;
    const h = createHarness({
      telegram: {
        setMyCommands: () => new Error(`connect failed for ${BOT_TOKEN}`),
        getUpdates: () => {
          polled = true;
          poller.stop();
          return jsonResponse({ ok: true, result: [] });
        },
      },
    });
    poller = h.makePoller();
    poller.start();
    await poller.wait();

    expect(polled).toBe(true);
    expect(h.log.serialized()).not.toContain(BOT_TOKEN);
    expect(h.log.serialized()).toContain('***');
    expect(h.log.entries.some((e) => e.msg === 'telegram_set_my_commands_error')).toBe(true);
  });

  it('ошибка отправки в Telegram не роняет обработчик', async () => {
    const h = createHarness({
      telegram: {
        sendMessage: () => new Error(`send failed for ${BOT_TOKEN}`),
      },
      webapp: nodesWebappHandler,
    });
    await expect(h.bot.handleUpdate(messageUpdate(1, CHAT_ID, '/quotas'))).resolves.toBeUndefined();
    expect(h.log.serialized()).not.toContain(BOT_TOKEN);
    expect(h.log.serialized()).not.toContain(INBOUND_AUTH);
  });

  it('ошибка answerCallbackQuery не мешает отправке сводки', async () => {
    const h = createHarness({
      telegram: {
        answerCallbackQuery: () => jsonResponse({ ok: false, description: 'Bad Request' }, 400),
      },
      webapp: (call) =>
        call.url === `${WEBAPP}/internal/bot/nodes/node-1/provider-quotas`
          ? jsonResponse(quotasPayload)
          : jsonResponse({ error: 'not_found' }, 404),
    });
    await h.bot.handleUpdate(callbackUpdate(1, CHAT_ID, 'node:node-1'));
    expect(h.telegramCalls('answerCallbackQuery')).toHaveLength(1);
    expect(h.sendCalls()).toHaveLength(1);
    expect(String(h.sendCalls()[0]?.body?.text)).toContain('antigravity / acc-main');
  });
});

describe('формат сводки и кнопок', () => {
  function providerWithQuotas(quotas: BotNodeQuotas['providers'][number]['quotas']): BotProviderQuota {
    return {
      connectionId: 'c',
      provider: 'antigravity',
      name: 'account',
      isActive: true,
      quotaSupported: true,
      error: null,
      quotas,
    };
  }

  it('сжимает длинный список квот (antigravity 24 шт.), сохраняя все остатки', () => {
    const quotas = Array.from({ length: 24 }, (_, i) => ({
      label: `quota-${i + 1}`,
      remainingPercentage: 100 - i,
      resetAt: '2026-12-20T10:00:00Z',
      unlimited: false,
    }));
    const message = formatNodeQuotasMessage({
      nodeId: 'n24',
      nodeName: 'Нода 24',
      apiError: null,
      providers: [providerWithQuotas(quotas)],
    });
    expect(message.length).toBeLessThanOrEqual(4096);
    for (const quota of quotas) {
      expect(message).toContain(`${quota.label}: ${quota.remainingPercentage}%`);
    }
    // 24 квоты не занимают по строке на каждую.
    expect(message.split('\n').length).toBeLessThan(15);
  });

  it('показывает apiError и пустой список провайдеров', () => {
    const message = formatNodeQuotasMessage({
      nodeId: 'n1',
      nodeName: '',
      apiError: 'grpc timeout',
      providers: [],
    });
    expect(message).toContain('Нода: n1');
    expect(message).toContain('⚠️ Ошибка API ноды: grpc timeout');
    expect(message).toContain('Провайдеры не найдены');
  });

  it('укладывает большое число провайдеров в лимит 4096 и помечает сокращение', () => {
    const providers: BotProviderQuota[] = Array.from({ length: 120 }, (_, i) => ({
      connectionId: `c${i}`,
      provider: `provider-${i}`,
      name: `account-name-${i}`,
      isActive: true,
      quotaSupported: true,
      error: null,
      quotas: [
        { label: 'daily', remainingPercentage: 50, resetAt: null, unlimited: false },
        { label: 'weekly', remainingPercentage: 75.5, resetAt: null, unlimited: false },
      ],
    }));
    const message = formatNodeQuotasMessage({
      nodeId: 'big',
      nodeName: 'Большая нода',
      apiError: null,
      providers,
    });
    expect(message.length).toBeLessThanOrEqual(4096);
    expect(message).toContain('сводка сокращена');
    expect(message).toContain('provider-0');
  });

  it('корректно кодирует и разбирает callback_data ноды', () => {
    expect(buildNodeCallbackData('node-1')).toBe('node:node-1');
    expect(parseNodeCallbackData('node:node-1')).toBe('node-1');
    expect(parseNodeCallbackData('node:')).toBeNull();
    expect(parseNodeCallbackData('other')).toBeNull();
    expect(parseNodeCallbackData(undefined)).toBeNull();
  });

  it('antigravity показывает только gemini_weekly и gemini_session в фиксированном порядке', () => {
    const modelKeys = Array.from({ length: 20 }, (_, i) => ({
      label: i % 2 === 0 ? `gemini-4-model-${i}` : `claude-model-${i}`,
      remainingPercentage: 20 + i,
      resetAt: '2026-12-23T14:59:58Z',
      unlimited: false,
    }));
    const quotas = [
      { label: 'gemini_session', remainingPercentage: 100, resetAt: null, unlimited: false },
      { label: 'claude_gpt_weekly', remainingPercentage: 60, resetAt: '2026-12-23T14:59:58Z', unlimited: false },
      ...modelKeys,
      { label: 'Gemini_Weekly', remainingPercentage: 38.1, resetAt: '2026-12-23T14:59:58Z', unlimited: false },
      { label: 'claude_gpt_session', remainingPercentage: 55, resetAt: '2026-12-23T14:59:58Z', unlimited: false },
    ];
    for (const providerName of ['antigravity', 'AntiGravity']) {
      const message = formatNodeQuotasMessage({
        nodeId: 'jan',
        nodeName: 'jan',
        apiError: null,
        providers: [{ ...providerWithQuotas(quotas), provider: providerName }],
      });
      expect(message).toContain('  • Gemini_Weekly: 38.1% (сброс 23.12 14:59 UTC)');
      expect(message).toContain('  • gemini_session: 100%');
      expect(message).not.toContain('claude_gpt');
      expect(message).not.toContain('gemini-4-');
      expect(message).not.toContain('claude-model-');
      expect(message.indexOf('Gemini_Weekly')).toBeLessThan(message.indexOf('gemini_session'));
      expect(message.split('\n').length).toBeLessThan(8);
    }
  });

  it('другой провайдер не фильтруется и показывает все свои квоты', () => {
    const quotas = [
      { label: 'gemini_weekly', remainingPercentage: 10, resetAt: null, unlimited: false },
      { label: 'gemini_session', remainingPercentage: 20, resetAt: null, unlimited: false },
      { label: 'daily', remainingPercentage: 30, resetAt: null, unlimited: false },
      { label: 'model-key', remainingPercentage: 40, resetAt: null, unlimited: false },
    ];
    const message = formatNodeQuotasMessage({
      nodeId: 'n1',
      nodeName: 'Нода 1',
      apiError: null,
      providers: [{ ...providerWithQuotas(quotas), provider: 'MiniMax', name: 'coding-plan' }],
    });
    for (const quota of quotas) {
      expect(message).toContain(`${quota.label}: ${quota.remainingPercentage}%`);
    }
  });

  it('fallback: antigravity без summary-квот показывает все квоты как раньше', () => {
    const quotas = [
      { label: 'claude_gpt_weekly', remainingPercentage: 60, resetAt: null, unlimited: false },
      { label: 'claude_gpt_session', remainingPercentage: 55, resetAt: null, unlimited: false },
      { label: 'gemini-3-pro', remainingPercentage: 87.5, resetAt: '2026-12-20T10:00:00Z', unlimited: false },
    ];
    const message = formatNodeQuotasMessage({
      nodeId: 'old',
      nodeName: 'Старая нода',
      apiError: null,
      providers: [providerWithQuotas(quotas)],
    });
    expect(message).toContain('claude_gpt_weekly: 60%');
    expect(message).toContain('claude_gpt_session: 55%');
    expect(message).toContain('gemini-3-pro: 87.5% (сброс 20.12 10:00 UTC)');
    expect(message).not.toContain('нет данных о квотах');
  });

  it('antigravity с единственной summary-квотой показывает только её и снимает пробелы provider', () => {
    const message = formatNodeQuotasMessage({
      nodeId: 'n1',
      nodeName: 'Нода 1',
      apiError: null,
      providers: [
        {
          ...providerWithQuotas([
            { label: 'claude_gpt_weekly', remainingPercentage: 60, resetAt: null, unlimited: false },
            { label: 'gemini_session', remainingPercentage: 100, resetAt: null, unlimited: false },
          ]),
          provider: ' AntiGravity ',
        },
      ],
    });
    expect(message).toContain('gemini_session: 100%');
    expect(message).not.toContain('claude_gpt_weekly');
  });

  it('antigravity с ошибкой, quotaSupported=false или пустым quotas деградирует как раньше', () => {
    const quota = [{ label: 'gemini_weekly', remainingPercentage: 38.1, resetAt: null, unlimited: false }];
    const withError = formatNodeQuotasMessage({
      nodeId: 'n1',
      nodeName: 'Нода 1',
      apiError: null,
      providers: [{ ...providerWithQuotas(quota), error: 'timeout' }],
    });
    expect(withError).toContain('⚠️ ошибка: timeout');
    expect(withError).not.toContain('gemini_weekly');

    const unsupported = formatNodeQuotasMessage({
      nodeId: 'n1',
      nodeName: 'Нода 1',
      apiError: null,
      providers: [{ ...providerWithQuotas(quota), quotaSupported: false }],
    });
    expect(unsupported).toContain('квоты не поддерживаются');
    expect(unsupported).not.toContain('gemini_weekly');

    const empty = formatNodeQuotasMessage({
      nodeId: 'n1',
      nodeName: 'Нода 1',
      apiError: null,
      providers: [providerWithQuotas([])],
    });
    expect(empty).toContain('нет данных о квотах');
  });

  it('формирует текст пустого списка нод', () => {
    expect(formatNodesMessage([])).toContain('Список нод пуст');
    expect(formatNodesMessage([node1])).toContain('Выберите ноду');
  });
});
