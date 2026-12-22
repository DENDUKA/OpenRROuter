import { afterAll, describe, expect, it } from 'vitest';
import type { FastifyInstance } from 'fastify';
import { loadConfig } from '../src/config.js';
import { BoundedEventQueue } from '../src/queue.js';
import { buildApp } from '../src/server.js';
import { DeliveryStats } from '../src/stats.js';
import type { SafeLogger } from '../src/safelog.js';
import {
  createTelegramTransport,
  type ChannelMemberChecker,
  type GetChatMemberResult,
} from '../src/telegram.js';

const MAIN_TOKEN = 'synthetic-main-bot-token';
const CHANNEL_TOKEN = 'synthetic-channel-bot-token';
const INBOUND = 'inbound-secret';
const API_BASE = 'https://telegram.test';
const URL_PATH = '/v1/telegram/channel-member';

const baseEnv: NodeJS.ProcessEnv = {
  TELEGRAM_BOT_TOKEN: MAIN_TOKEN,
  TELEGRAM_CHAT_ID: '777000',
  INBOUND_AUTH_TOKEN: INBOUND,
};

const authHeaders = { authorization: `Bearer ${INBOUND}`, 'content-type': 'application/json' };
const validBody = { chatId: '@rawrter_channel', userId: '123456789' };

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

interface TelegramCall {
  url: string;
  method: string;
  body: Record<string, unknown>;
  headers: Record<string, string>;
}

function recordingFetch(response: Response | (() => Response)) {
  const calls: TelegramCall[] = [];
  const fetchFn = (async (input: string | URL | Request, init?: RequestInit) => {
    const url = String(input);
    const body =
      typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : {};
    const headers: Record<string, string> = {};
    for (const [key, value] of Object.entries((init?.headers ?? {}) as Record<string, string>)) {
      headers[key.toLowerCase()] = String(value);
    }
    calls.push({ url, method: init?.method ?? 'GET', body, headers });
    return typeof response === 'function' ? response() : response;
  }) as typeof fetch;
  return { fetchFn, calls };
}

function makeTransport(
  fetchFn: typeof fetch,
  options: { token?: string; logger?: SafeLogger; requestTimeoutMs?: number } = {},
) {
  return createTelegramTransport(
    {
      botToken: options.token ?? CHANNEL_TOKEN,
      chatId: '1',
      apiBaseUrl: API_BASE,
    },
    {
      fetchFn,
      ...(options.logger !== undefined ? { logger: options.logger } : {}),
      ...(options.requestTimeoutMs !== undefined
        ? { requestTimeoutMs: options.requestTimeoutMs }
        : {}),
    },
  );
}

describe('getChatMember transport', () => {
  it.each([
    ['creator', true],
    ['administrator', true],
    ['member', true],
    ['left', false],
    ['kicked', false],
  ] as const)('status %s → isMember %s', async (status, expected) => {
    const { fetchFn, calls } = recordingFetch(jsonResponse({ ok: true, result: { status } }));
    const result = await makeTransport(fetchFn).getChatMember('@rawrter_channel', '123456789');
    expect(result).toEqual({ ok: true, isMember: expected, status });
    expect(calls).toHaveLength(1);
    expect(calls[0]?.url).toBe(`${API_BASE}/bot${CHANNEL_TOKEN}/getChatMember`);
    expect(calls[0]?.method).toBe('POST');
    expect(calls[0]?.headers['content-type']).toBe('application/json');
    expect(calls[0]?.body).toEqual({ chat_id: '@rawrter_channel', user_id: 123456789 });
  });

  it('restricted: isMember берётся из флага is_member', async () => {
    const allowed = recordingFetch(
      jsonResponse({ ok: true, result: { status: 'restricted', is_member: true } }),
    );
    expect(await makeTransport(allowed.fetchFn).getChatMember('@rawrter_channel', '1')).toEqual({
      ok: true,
      isMember: true,
      status: 'restricted',
    });

    const denied = recordingFetch(
      jsonResponse({ ok: true, result: { status: 'restricted', is_member: false } }),
    );
    expect(await makeTransport(denied.fetchFn).getChatMember('@rawrter_channel', '1')).toEqual({
      ok: true,
      isMember: false,
      status: 'restricted',
    });

    const missingFlag = recordingFetch(
      jsonResponse({ ok: true, result: { status: 'restricted' } }),
    );
    expect(await makeTransport(missingFlag.fetchFn).getChatMember('@rawrter_channel', '1')).toEqual({
      ok: true,
      isMember: false,
      status: 'restricted',
    });
  });

  it('числовой chatId передаётся числом, username — строкой', async () => {
    const { fetchFn, calls } = recordingFetch(
      jsonResponse({ ok: true, result: { status: 'member' } }),
    );
    const transport = makeTransport(fetchFn);
    await transport.getChatMember('-1001234567890', '42');
    expect(calls[0]?.body).toEqual({ chat_id: -1001234567890, user_id: 42 });
  });

  it('ошибка HTTP возвращает только reason/status: без тела ответа и токена', async () => {
    const log = makeLogger();
    const { fetchFn } = recordingFetch(
      jsonResponse({ ok: false, description: `Bad Request: secret-body ${CHANNEL_TOKEN}` }, 400),
    );
    const result = await makeTransport(fetchFn, { logger: log.logger }).getChatMember(
      '@rawrter_channel',
      '123456789',
    );
    expect(result).toEqual({ ok: false, reason: 'http', status: 400 });
    const serialized = JSON.stringify(result) + log.serialized();
    expect(serialized).not.toContain(CHANNEL_TOKEN);
    expect(serialized).not.toContain('secret-body');
  });

  it('ok:false в теле ответа и некорректный JSON → ошибка без утечки', async () => {
    const log = makeLogger();
    const apiError = recordingFetch(
      jsonResponse({ ok: false, description: `CHAT_ADMIN_REQUIRED ${CHANNEL_TOKEN}` }),
    );
    const apiResult = await makeTransport(apiError.fetchFn, { logger: log.logger }).getChatMember(
      '@rawrter_channel',
      '123456789',
    );
    expect(apiResult).toEqual({ ok: false, reason: 'api' });

    const broken = recordingFetch(
      new Response('not-json', { status: 200, headers: { 'content-type': 'application/json' } }),
    );
    const brokenResult = await makeTransport(broken.fetchFn, { logger: log.logger }).getChatMember(
      '@rawrter_channel',
      '123456789',
    );
    expect(brokenResult).toEqual({ ok: false, reason: 'invalid' });
    expect(log.serialized()).not.toContain(CHANNEL_TOKEN);
    expect(log.serialized()).not.toContain('CHAT_ADMIN_REQUIRED');
  });

  it('неизвестный или отсутствующий status → invalid', async () => {
    for (const body of [
      { ok: true, result: { status: 'pending' } },
      { ok: true, result: {} },
      { ok: true },
      { ok: true, result: [] },
    ]) {
      const { fetchFn } = recordingFetch(jsonResponse(body));
      expect(await makeTransport(fetchFn).getChatMember('@rawrter_channel', '1')).toEqual({
        ok: false,
        reason: 'invalid',
      });
    }
  });

  it('сетевые ошибки: connect, network, timeout; токен не попадает в результат и логи', async () => {
    const log = makeLogger();

    const connectFetch = (async () => {
      const err = new Error(`connect ECONNREFUSED ${CHANNEL_TOKEN}`) as NodeJS.ErrnoException;
      err.code = 'ECONNREFUSED';
      throw err;
    }) as typeof fetch;
    expect(
      await makeTransport(connectFetch, { logger: log.logger }).getChatMember('@rawrter_channel', '1'),
    ).toEqual({ ok: false, reason: 'connect' });

    const networkFetch = (async () => {
      throw new Error(`network down ${CHANNEL_TOKEN}`);
    }) as typeof fetch;
    expect(
      await makeTransport(networkFetch, { logger: log.logger }).getChatMember('@rawrter_channel', '1'),
    ).toEqual({ ok: false, reason: 'network' });

    const hangingFetch = ((_input: string | URL | Request, init?: RequestInit) =>
      new Promise<Response>((_resolve, reject) => {
        init?.signal?.addEventListener('abort', () => {
          reject(new DOMException('The operation was aborted', 'AbortError'));
        });
      })) as typeof fetch;
    expect(
      await makeTransport(hangingFetch, { logger: log.logger, requestTimeoutMs: 10 }).getChatMember(
        '@rawrter_channel',
        '1',
      ),
    ).toEqual({ ok: false, reason: 'timeout' });

    expect(log.serialized()).not.toContain(CHANNEL_TOKEN);
  });
});

const apps: FastifyInstance[] = [];
afterAll(async () => {
  for (const app of apps) await app.close();
});

interface RouteOverrides {
  channelToken?: string;
  checker?: ChannelMemberChecker;
  configErrors?: string[];
}

function makeApp(overrides: RouteOverrides = {}) {
  const env: NodeJS.ProcessEnv = { ...baseEnv };
  if (overrides.channelToken !== undefined) env.TELEGRAM_CHANNEL_BOT_TOKEN = overrides.channelToken;
  const { config, errors } = loadConfig(env);
  const queue = new BoundedEventQueue(10, 10);
  const stats = new DeliveryStats();
  const app = buildApp({
    config,
    configErrors: overrides.configErrors ?? errors,
    queue,
    stats,
    ...(overrides.checker !== undefined ? { channelMemberTransport: overrides.checker } : {}),
  });
  apps.push(app);
  return { app, queue, config, errors };
}

function syntheticChecker(result: GetChatMemberResult = { ok: true, isMember: true, status: 'member' }) {
  const calls: Array<{ chatId: string; userId: string }> = [];
  const checker: ChannelMemberChecker = {
    getChatMember: async (chatId, userId) => {
      calls.push({ chatId, userId });
      return result;
    },
  };
  return { checker, calls };
}

describe('конфигурация TELEGRAM_CHANNEL_BOT_TOKEN', () => {
  it('необязателен: пустое или отсутствующее значение не попадает в configErrors', () => {
    for (const value of [undefined, '', '   ']) {
      const env: NodeJS.ProcessEnv = { ...baseEnv };
      if (value !== undefined) env.TELEGRAM_CHANNEL_BOT_TOKEN = value;
      const { config, errors } = loadConfig(env);
      expect(errors).toEqual([]);
      expect(config.telegramChannelBotToken).toBe('');
      expect(config.telegramBotToken).toBe(MAIN_TOKEN);
    }
  });

  it('читает отдельный токен и не подменяет основной', () => {
    const { config, errors } = loadConfig({
      ...baseEnv,
      TELEGRAM_CHANNEL_BOT_TOKEN: `  ${CHANNEL_TOKEN}  `,
    });
    expect(errors).toEqual([]);
    expect(config.telegramChannelBotToken).toBe(CHANNEL_TOKEN);
    expect(config.telegramBotToken).toBe(MAIN_TOKEN);
  });

  it('не меняет настройки polling и меню', () => {
    const { config } = loadConfig({ ...baseEnv, TELEGRAM_CHANNEL_BOT_TOKEN: CHANNEL_TOKEN });
    expect(config.telegramPollingEnabled).toBe(true);
    expect(config.telegramPollTimeoutSeconds).toBe(25);
  });
});

describe('POST /v1/telegram/channel-member', () => {
  it('без авторизации или с чужим Bearer — 401 unauthorized', async () => {
    const { checker } = syntheticChecker();
    const { app, queue } = makeApp({ channelToken: CHANNEL_TOKEN, checker });

    const noAuth = await app.inject({ method: 'POST', url: URL_PATH, payload: validBody });
    expect(noAuth.statusCode).toBe(401);
    expect(noAuth.json()).toEqual({ error: 'unauthorized' });

    const wrong = await app.inject({
      method: 'POST',
      url: URL_PATH,
      headers: { ...authHeaders, authorization: 'Bearer wrong' },
      payload: validBody,
    });
    expect(wrong.statusCode).toBe(401);

    const mainToken = await app.inject({
      method: 'POST',
      url: URL_PATH,
      headers: { ...authHeaders, authorization: `Bearer ${MAIN_TOKEN}` },
      payload: validBody,
    });
    expect(mainToken.statusCode).toBe(401);
    expect(queue.size()).toBe(0);
  });

  it('без TELEGRAM_CHANNEL_BOT_TOKEN — 503 channel_bot_not_configured', async () => {
    const { checker, calls } = syntheticChecker();
    const { app, queue, config, errors } = makeApp({ checker });
    expect(errors).toEqual([]);
    expect(config.telegramChannelBotToken).toBe('');

    const res = await app.inject({
      method: 'POST',
      url: URL_PATH,
      headers: authHeaders,
      payload: validBody,
    });
    expect(res.statusCode).toBe(503);
    expect(res.json()).toEqual({ error: 'channel_bot_not_configured' });
    expect(calls).toEqual([]);
    expect(queue.size()).toBe(0);
  });

  it('токен задан, но транспорт не передан — 503 channel_bot_not_configured', async () => {
    const { app } = makeApp({ channelToken: CHANNEL_TOKEN });
    const res = await app.inject({
      method: 'POST',
      url: URL_PATH,
      headers: authHeaders,
      payload: validBody,
    });
    expect(res.statusCode).toBe(503);
    expect(res.json()).toEqual({ error: 'channel_bot_not_configured' });
  });

  const invalidBodies: Array<[string, unknown]> = [
    ['пустой объект', {}],
    ['только chatId', { chatId: '@rawrter_channel' }],
    ['только userId', { userId: '123456789' }],
    ['лишнее поле', { ...validBody, extra: true }],
    ['chatId не строка', { chatId: 12345, userId: '123456789' }],
    ['userId не строка', { chatId: '@rawrter_channel', userId: 123456789 }],
    ['массив', []],
    ['строка вместо объекта', 'not-an-object'],
    ['chatId пустой', { chatId: '', userId: '123456789' }],
    ['chatId без @', { chatId: 'rawrter_channel', userId: '123456789' }],
    ['chatId слишком короткий', { chatId: '@abc', userId: '123456789' }],
    ['chatId с дефисом', { chatId: '@rawrter-channel', userId: '123456789' }],
    ['chatId URL', { chatId: 'https://t.me/rawrter_channel', userId: '123456789' }],
    ['chatId ссылка', { chatId: 't.me/rawrter_channel', userId: '123456789' }],
    ['chatId с путём', { chatId: '12345/../other', userId: '123456789' }],
    ['chatId с плюсом', { chatId: '+12345', userId: '123456789' }],
    ['chatId ноль', { chatId: '0', userId: '123456789' }],
    ['userId буквы', { chatId: '@rawrter_channel', userId: 'abc' }],
    ['userId с @', { chatId: '@rawrter_channel', userId: '@user' }],
    ['userId отрицательный', { chatId: '@rawrter_channel', userId: '-123' }],
    ['userId ноль', { chatId: '@rawrter_channel', userId: '0' }],
    ['userId с ведущим нулём', { chatId: '@rawrter_channel', userId: '0123456' }],
    ['userId слишком длинный', { chatId: '@rawrter_channel', userId: '12345678901234567' }],
    ['userId с пробелом внутри', { chatId: '@rawrter_channel', userId: '123 456' }],
  ];

  it.each(invalidBodies)('400 invalid_request: %s', async (_title, payload) => {
    const { checker, calls } = syntheticChecker();
    const { app, queue } = makeApp({ channelToken: CHANNEL_TOKEN, checker });
    const res = await app.inject({
      method: 'POST',
      url: URL_PATH,
      headers: authHeaders,
      payload: payload as Record<string, unknown> | string,
    });
    expect(res.statusCode).toBe(400);
    expect(res.json()).toEqual({ error: 'invalid_request' });
    expect(calls).toEqual([]);
    expect(queue.size()).toBe(0);
  });

  it('200: валидный @username, userId передаётся в транспорт как строка', async () => {
    const { checker, calls } = syntheticChecker({ ok: true, isMember: true, status: 'member' });
    const { app, queue } = makeApp({ channelToken: CHANNEL_TOKEN, checker });
    const res = await app.inject({
      method: 'POST',
      url: URL_PATH,
      headers: authHeaders,
      payload: validBody,
    });
    expect(res.statusCode).toBe(200);
    expect(res.json()).toEqual({ isMember: true, status: 'member' });
    expect(calls).toEqual([{ chatId: '@rawrter_channel', userId: '123456789' }]);
    expect(queue.size()).toBe(0);
  });

  it('200: числовой chatId и статус restricted с isMember=false', async () => {
    const { checker, calls } = syntheticChecker({ ok: true, isMember: false, status: 'restricted' });
    const { app } = makeApp({ channelToken: CHANNEL_TOKEN, checker });
    const res = await app.inject({
      method: 'POST',
      url: URL_PATH,
      headers: authHeaders,
      payload: { chatId: '-1001234567890', userId: '42' },
    });
    expect(res.statusCode).toBe(200);
    expect(res.json()).toEqual({ isMember: false, status: 'restricted' });
    expect(calls).toEqual([{ chatId: '-1001234567890', userId: '42' }]);
  });

  it.each([
    ['api', { ok: false, reason: 'api' }],
    ['network', { ok: false, reason: 'network' }],
    ['timeout', { ok: false, reason: 'timeout' }],
    ['http', { ok: false, reason: 'http', status: 500 }],
    ['invalid', { ok: false, reason: 'invalid' }],
  ] as const)('ошибка транспорта (%s) → 502 telegram_unavailable', async (_reason, result) => {
    const { checker } = syntheticChecker(result as GetChatMemberResult);
    const { app } = makeApp({ channelToken: CHANNEL_TOKEN, checker });
    const res = await app.inject({
      method: 'POST',
      url: URL_PATH,
      headers: authHeaders,
      payload: validBody,
    });
    expect(res.statusCode).toBe(502);
    expect(res.json()).toEqual({ error: 'telegram_unavailable' });
    expect(res.body).not.toContain(CHANNEL_TOKEN);
  });

  it('исключение транспорта → 502 telegram_unavailable без утечки текста', async () => {
    const throwing: ChannelMemberChecker = {
      getChatMember: async () => {
        throw new Error(`boom ${CHANNEL_TOKEN} secret-body`);
      },
    };
    const { app } = makeApp({ channelToken: CHANNEL_TOKEN, checker: throwing });
    const res = await app.inject({
      method: 'POST',
      url: URL_PATH,
      headers: authHeaders,
      payload: validBody,
    });
    expect(res.statusCode).toBe(502);
    expect(res.json()).toEqual({ error: 'telegram_unavailable' });
    expect(res.body).not.toContain(CHANNEL_TOKEN);
    expect(res.body).not.toContain('secret-body');
  });

  it('пустой channel token не ломает /healthz и приём событий', async () => {
    const { app, errors } = makeApp();
    expect(errors).toEqual([]);
    const health = await app.inject({ method: 'GET', url: '/healthz' });
    expect(health.statusCode).toBe(200);
    expect(health.json()).toEqual({
      status: 'ok',
      supportNotifyEnabled: true,
      queueDepth: 0,
      supportSentToday: 0,
      deliveryErrorsToday: 0,
    });
    const event = {
      id: 'support-1',
      type: 'support_ticket',
      occurredAt: '2026-12-22T09:00:00Z',
      payload: { email: 'user@example.com', subject: 'Тема', message: 'Текст' },
    };
    const res = await app.inject({
      method: 'POST',
      url: '/v1/events/support',
      headers: authHeaders,
      payload: event,
    });
    expect(res.statusCode).toBe(202);
  });

  it('проверка канала использует токен отдельного бота, меню — основной токен', async () => {
    const urls: string[] = [];
    const fetchFn = (async (input: string | URL | Request) => {
      urls.push(String(input));
      return jsonResponse({ ok: true, result: { status: 'member' } });
    }) as typeof fetch;
    const main = createTelegramTransport(
      { botToken: MAIN_TOKEN, chatId: '1', apiBaseUrl: API_BASE },
      { fetchFn },
    );
    const channel = createTelegramTransport(
      { botToken: CHANNEL_TOKEN, chatId: '1', apiBaseUrl: API_BASE },
      { fetchFn },
    );
    await channel.getChatMember('@rawrter_channel', '123456789');
    await main.setMyCommands([
      { command: 'quotas', description: 'Получить квоты провайдеров подключенных к нодам' },
    ]);
    expect(urls[0]).toBe(`${API_BASE}/bot${CHANNEL_TOKEN}/getChatMember`);
    expect(urls[1]).toBe(`${API_BASE}/bot${MAIN_TOKEN}/setMyCommands`);
  });
});
