import { afterAll, describe, expect, it } from 'vitest';
import type { FastifyInstance } from 'fastify';
import { loadConfig } from '../src/config.js';
import { BoundedEventQueue } from '../src/queue.js';
import { buildApp } from '../src/server.js';
import { DeliveryStats } from '../src/stats.js';
import { formatEventNotification } from '../src/format.js';
import { createTelegramTransport } from '../src/telegram.js';

const apps: FastifyInstance[] = [];
afterAll(async () => {
  for (const app of apps) await app.close();
});

interface Overrides {
  configErrors?: string[];
  queueMaxItems?: number;
  marketingNotifyEnabled?: boolean;
  supportNotifyEnabled?: boolean;
}

function makeApp(overrides: Overrides = {}) {
  const { config } = loadConfig({
    TELEGRAM_BOT_TOKEN: 'synthetic-token',
    TELEGRAM_CHAT_ID: 'fixed-chat-id',
    INBOUND_AUTH_TOKEN: 'inbound-secret',
  });
  const effective = {
    ...config,
    queueMaxItems: overrides.queueMaxItems ?? config.queueMaxItems,
    marketingNotifyEnabled: overrides.marketingNotifyEnabled ?? config.marketingNotifyEnabled,
    supportNotifyEnabled: overrides.supportNotifyEnabled ?? config.supportNotifyEnabled,
  };
  const queue = new BoundedEventQueue(effective.queueMaxItems, 100);
  const stats = new DeliveryStats();
  const app = buildApp({ config: effective, configErrors: overrides.configErrors ?? [], queue, stats });
  apps.push(app);
  return { app, queue };
}

const event = (id: string, payloadOverrides: Record<string, unknown> = {}) => ({
  id,
  type: 'marketing_report',
  occurredAt: '2026-12-20T09:00:00Z',
  payload: {
    reportType: 'daily_summary',
    period: '2026-12-20',
    summary: 'Расход 1200 ₽, 15 кликов, CPA 80 ₽',
    severity: 'info',
    ...payloadOverrides,
  },
});

const authHeaders = { authorization: 'Bearer inbound-secret', 'content-type': 'application/json' };

describe('POST /v1/events/marketing-report', () => {
  it('отклоняет запрос без авторизации и с неверным токеном', async () => {
    const { app } = makeApp();
    const noAuth = await app.inject({
      method: 'POST',
      url: '/v1/events/marketing-report',
      payload: event('a'),
    });
    expect(noAuth.statusCode).toBe(401);

    const badAuth = await app.inject({
      method: 'POST',
      url: '/v1/events/marketing-report',
      headers: { authorization: 'Bearer wrong', 'content-type': 'application/json' },
      payload: event('a'),
    });
    expect(badAuth.statusCode).toBe(401);
    expect(badAuth.body.includes('inbound-secret')).toBe(false);
  });

  it('принимает валидное событие (202) и дедуплицирует повтор (200)', async () => {
    const { app, queue } = makeApp();
    const first = await app.inject({
      method: 'POST',
      url: '/v1/events/marketing-report',
      headers: authHeaders,
      payload: event('mkt-1'),
    });
    expect(first.statusCode).toBe(202);
    expect(first.json()).toEqual({ status: 'queued' });

    const second = await app.inject({
      method: 'POST',
      url: '/v1/events/marketing-report',
      headers: authHeaders,
      payload: event('mkt-1'),
    });
    expect(second.statusCode).toBe(200);
    expect(second.json()).toEqual({ status: 'duplicate' });

    const item = await queue.take();
    expect(item?.event.type).toBe('marketing_report');
    queue.stop();
  });

  it('возвращает 400 invalid_event для неверного payload и лишнего поля', async () => {
    const { app } = makeApp();
    const invalidEvents = [
      event('bad-1', { reportType: 'unknown' }),
      event('bad-2', { period: '2026-02-30' }),
      event('bad-3', { severity: 'debug' }),
      event('bad-4', { summary: 'user@example.com' }),
      event('bad-5', { summary: 'A'.repeat(32) }),
      event('bad-6', { summary: 'строка\tс табуляцией' }),
      event('bad-7', { chatId: '-100999' }),
      event('bad-8', { extra: true }),
    ];
    for (const payload of invalidEvents) {
      const res = await app.inject({
        method: 'POST',
        url: '/v1/events/marketing-report',
        headers: authHeaders,
        payload,
      });
      expect(res.statusCode).toBe(400);
      expect(res.json().error).toBe('invalid_event');
      expect(Array.isArray(res.json().fields)).toBe(true);
    }
  });

  it('возвращает 503 notifications_disabled при выключенном маркетинговом флаге', async () => {
    const { app } = makeApp({ marketingNotifyEnabled: false });
    const res = await app.inject({
      method: 'POST',
      url: '/v1/events/marketing-report',
      headers: authHeaders,
      payload: event('disabled'),
    });
    expect(res.statusCode).toBe(503);
    expect(res.json()).toEqual({ error: 'notifications_disabled' });
  });

  it('не деградирует /healthz из-за выключенного маркетингового флага', async () => {
    const { app } = makeApp({ marketingNotifyEnabled: false });
    const health = await app.inject({ method: 'GET', url: '/healthz' });
    expect(health.statusCode).toBe(200);
    expect(health.json().status).toBe('ok');
  });

  it('не зависит от supportNotifyEnabled', async () => {
    const { app } = makeApp({ supportNotifyEnabled: false });
    const res = await app.inject({
      method: 'POST',
      url: '/v1/events/marketing-report',
      headers: authHeaders,
      payload: event('independent'),
    });
    expect(res.statusCode).toBe(202);
  });

  it('отправляет только на фиксированный TELEGRAM_CHAT_ID из конфигурации', async () => {
    const { app, queue } = makeApp();
    const withChatId = { ...event('fixed-1'), chat_id: '-100999', chatId: '-100999' };
    const res = await app.inject({
      method: 'POST',
      url: '/v1/events/marketing-report',
      headers: authHeaders,
      payload: withChatId,
    });
    expect(res.statusCode).toBe(202);

    const item = await queue.take();
    expect(item).not.toBeNull();
    const text = formatEventNotification(item!.event);
    expect(text).not.toMatch(/\S+@\S+\.\S+/);

    const calls: Array<{ url: string; body: Record<string, unknown> }> = [];
    const fetchFn = (async (url: string, init?: RequestInit) => {
      calls.push({ url, body: JSON.parse(String(init?.body)) as Record<string, unknown> });
      return new Response('{"ok":true}', { status: 200 });
    }) as typeof fetch;
    const transport = createTelegramTransport(
      { botToken: 'synthetic-token', chatId: 'fixed-chat-id' },
      { fetchFn },
    );
    expect(await transport.sendMessage(text)).toBe('sent');
    expect(calls).toHaveLength(1);
    expect(calls[0]?.body.chat_id).toBe('fixed-chat-id');
    expect(calls[0]?.body).not.toHaveProperty('parse_mode');
    expect(String(calls[0]?.body.text)).toContain('📊 Маркетинг Rawrter — daily_summary');
    queue.stop();
  });
});
