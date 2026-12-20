// Клиент закрытых внутренних эндпоинтов WebApp для Telegram-бота:
//   GET /internal/bot/nodes
//   GET /internal/bot/nodes/{nodeId}/provider-quotas
// Авторизация — Bearer INBOUND_AUTH_TOKEN. Ответы валидируются защитно: бот не доверяет
// формату JSON и никогда не логирует токен, тела ответов и тексты сообщений.

import { sanitizeError, type SafeLogger } from './safelog.js';

export interface BotNode {
  nodeId: string;
  name: string;
  status: string;
}

export interface BotQuota {
  label: string;
  remainingPercentage: number;
  resetAt: string | null;
  unlimited: boolean;
}

export interface BotProviderQuota {
  connectionId: string;
  provider: string;
  name: string;
  isActive: boolean;
  quotaSupported: boolean;
  error: string | null;
  quotas: BotQuota[];
}

export interface BotNodeQuotas {
  nodeId: string;
  nodeName: string;
  apiError: string | null;
  providers: BotProviderQuota[];
}

export type WebAppFailureKind = 'unavailable' | 'not_found' | 'access' | 'error';

export type WebAppResult<T> =
  | { ok: true; data: T }
  | { ok: false; kind: WebAppFailureKind; message: string };

export interface WebAppBotClient {
  fetchNodes(): Promise<WebAppResult<BotNode[]>>;
  fetchProviderQuotas(nodeId: string): Promise<WebAppResult<BotNodeQuotas>>;
}

export interface WebAppBotClientOptions {
  webappBaseUrl: string;
  inboundAuthToken: string;
  fetchFn?: typeof fetch;
  timeoutMs?: number;
  logger?: SafeLogger;
}

const DEFAULT_TIMEOUT_MS = 10_000;

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function readString(value: unknown): string | null {
  return typeof value === 'string' ? value : null;
}

function mapHttpFailure(status: number, errorCode: string | undefined): { ok: false; kind: WebAppFailureKind; message: string } {
  if (status === 404) {
    return { ok: false, kind: 'not_found', message: 'Нода не найдена.' };
  }
  if (status === 401 || errorCode === 'unauthorized') {
    return { ok: false, kind: 'access', message: 'Ошибка доступа к данным сайта.' };
  }
  if (errorCode === 'control_plane_unavailable' || status === 503) {
    return { ok: false, kind: 'unavailable', message: 'Сервис нод временно недоступен. Попробуйте позже.' };
  }
  if (errorCode === 'service_unavailable') {
    return { ok: false, kind: 'unavailable', message: 'Сервис сайта временно недоступен. Попробуйте позже.' };
  }
  if (errorCode === 'control_plane_error' || status === 502) {
    return { ok: false, kind: 'error', message: 'Сервис нод вернул ошибку. Попробуйте позже.' };
  }
  return { ok: false, kind: 'error', message: 'Не удалось получить данные с сайта.' };
}

function parseNodes(body: unknown): BotNode[] | null {
  if (!isRecord(body) || !Array.isArray(body.nodes)) return null;
  const nodes: BotNode[] = [];
  for (const item of body.nodes) {
    if (!isRecord(item)) continue;
    const nodeId = readString(item.nodeId);
    if (nodeId === null || nodeId.length === 0) continue;
    nodes.push({
      nodeId,
      name: readString(item.name) ?? '',
      status: readString(item.status) ?? '',
    });
  }
  return nodes;
}

function parseQuotas(raw: unknown): BotQuota[] {
  if (!Array.isArray(raw)) return [];
  const quotas: BotQuota[] = [];
  for (const item of raw) {
    if (!isRecord(item)) continue;
    const label = readString(item.label) ?? '';
    const pct = item.remainingPercentage;
    quotas.push({
      label: label.length > 0 ? label : 'квота',
      remainingPercentage: typeof pct === 'number' && Number.isFinite(pct) ? pct : 0,
      resetAt: readString(item.resetAt),
      unlimited: item.unlimited === true,
    });
  }
  return quotas;
}

function parseProviderQuotas(body: unknown): BotNodeQuotas | null {
  if (!isRecord(body) || !Array.isArray(body.providers)) return null;
  const nodeId = readString(body.nodeId) ?? '';
  const nodeName = readString(body.nodeName) ?? nodeId;
  const apiError = typeof body.apiError === 'string' && body.apiError.length > 0 ? body.apiError : null;
  const providers: BotProviderQuota[] = [];
  for (const item of body.providers) {
    if (!isRecord(item)) continue;
    providers.push({
      connectionId: readString(item.connectionId) ?? '',
      provider: readString(item.provider) ?? '',
      name: readString(item.name) ?? '',
      isActive: item.isActive === true,
      quotaSupported: item.quotaSupported === true,
      error: typeof item.error === 'string' && item.error.length > 0 ? item.error : null,
      quotas: parseQuotas(item.quotas),
    });
  }
  return { nodeId, nodeName, apiError, providers };
}

export function createWebAppBotClient(options: WebAppBotClientOptions): WebAppBotClient {
  const baseUrl = options.webappBaseUrl.replace(/\/+$/, '');
  const fetchFn = options.fetchFn ?? fetch;
  const timeoutMs = options.timeoutMs ?? DEFAULT_TIMEOUT_MS;
  const logger = options.logger;

  async function getJson(path: string): Promise<{ ok: true; body: unknown } | { ok: false; kind: WebAppFailureKind; message: string }> {
    const url = `${baseUrl}${path}`;
    let res: Response;
    try {
      res = await fetchFn(url, {
        method: 'GET',
        headers: {
          authorization: `Bearer ${options.inboundAuthToken}`,
          accept: 'application/json',
        },
        signal: AbortSignal.timeout(timeoutMs),
      });
    } catch (err) {
      logger?.warn('webapp_bot_api_request_failed', { reason: sanitizeError(err, options.inboundAuthToken) });
      return { ok: false, kind: 'unavailable', message: 'Сайт недоступен. Попробуйте позже.' };
    }

    if (!res.ok) {
      let errorCode: string | undefined;
      try {
        const body = (await res.json()) as { error?: unknown };
        if (typeof body.error === 'string') errorCode = body.error;
      } catch {
        // Тело ошибки необязательно является JSON.
      }
      logger?.warn('webapp_bot_api_failed', {
        status: res.status,
        ...(errorCode !== undefined ? { errorCode } : {}),
      });
      return mapHttpFailure(res.status, errorCode);
    }

    try {
      return { ok: true, body: (await res.json()) as unknown };
    } catch {
      logger?.warn('webapp_bot_api_invalid_json', {});
      return { ok: false, kind: 'error', message: 'Сайт вернул некорректный ответ.' };
    }
  }

  return {
    async fetchNodes(): Promise<WebAppResult<BotNode[]>> {
      const response = await getJson('/internal/bot/nodes');
      if (!response.ok) return response;
      const nodes = parseNodes(response.body);
      if (nodes === null) {
        logger?.warn('webapp_bot_api_invalid_nodes_payload', {});
        return { ok: false, kind: 'error', message: 'Сайт вернул неожиданный формат списка нод.' };
      }
      return { ok: true, data: nodes };
    },

    async fetchProviderQuotas(nodeId: string): Promise<WebAppResult<BotNodeQuotas>> {
      const response = await getJson(`/internal/bot/nodes/${encodeURIComponent(nodeId)}/provider-quotas`);
      if (!response.ok) return response;
      const quotas = parseProviderQuotas(response.body);
      if (quotas === null) {
        logger?.warn('webapp_bot_api_invalid_quotas_payload', {});
        return { ok: false, kind: 'error', message: 'Сайт вернул неожиданный формат данных о квотах.' };
      }
      return { ok: true, data: quotas };
    },
  };
}
