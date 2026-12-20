// Меню и форматирование ответов Telegram-бота по квотам провайдеров на нодах.
// Текст отправляется обычным сообщением (parse_mode не используется), поэтому
// пользовательские строки не требуют экранирования.

import { TELEGRAM_MESSAGE_LIMIT } from './format.js';
import type { TelegramInlineKeyboardMarkup } from './telegram.js';
import type { BotNode, BotNodeQuotas, BotProviderQuota, BotQuota } from './webappBotApi.js';

/** Единственная команда меню Telegram-бота. */
export const QUOTA_MENU_COMMAND = 'quotas';
/** Описание единственного пункта меню. */
export const QUOTA_MENU_DESCRIPTION = 'Получить квоты провайдеров подключенных к нодам';

/** Префикс callback_data для кнопок выбора ноды. */
export const NODE_CALLBACK_PREFIX = 'node:';

const COMPACT_QUOTA_THRESHOLD = 8;
const COMPACT_LINE_WIDTH = 72;
const QUOTA_TRUNCATION_NOTE = '\n… (сводка сокращена)';
const MAX_LABEL_LENGTH = 64;
const MAX_ERROR_LENGTH = 160;

// Antigravity отдаёт в UsageJson две summary-квоты и ~20 модельных дублей поверх них.
// Пользователю показываем только summary-квоты в фиксированном порядке.
const ANTIGRAVITY_PROVIDER = 'antigravity';
const ANTIGRAVITY_SUMMARY_QUOTAS: readonly string[] = ['gemini_weekly', 'gemini_session'];

export function isQuotaCommand(text: string): boolean {
  const match = /^\/([A-Za-z0-9_]+)(?:@[A-Za-z0-9_]+)?(?:\s|$)/.exec(text.trim());
  return match?.[1]?.toLowerCase() === QUOTA_MENU_COMMAND;
}

export function buildNodeCallbackData(nodeId: string): string {
  return `${NODE_CALLBACK_PREFIX}${nodeId}`;
}

export function parseNodeCallbackData(data: unknown): string | null {
  if (typeof data !== 'string' || !data.startsWith(NODE_CALLBACK_PREFIX)) return null;
  const nodeId = data.slice(NODE_CALLBACK_PREFIX.length);
  return nodeId.length > 0 ? nodeId : null;
}

export function buildNodesKeyboard(nodes: BotNode[]): TelegramInlineKeyboardMarkup {
  return {
    inline_keyboard: nodes.map((node) => [
      {
        text: truncateText(node.name.trim() || node.nodeId, MAX_LABEL_LENGTH),
        callback_data: buildNodeCallbackData(node.nodeId),
      },
    ]),
  };
}

export function formatNodesMessage(nodes: BotNode[]): string {
  if (nodes.length === 0) return '🖥 Ноды Rawrter\nСписок нод пуст.';
  return '🖥 Ноды Rawrter\nВыберите ноду, чтобы увидеть остатки квот провайдеров:';
}

function truncateText(value: string, maxLength: number): string {
  if (value.length <= maxLength) return value;
  return value.slice(0, Math.max(0, maxLength - 1)) + '…';
}

function formatPercent(value: number): string {
  if (!Number.isFinite(value)) return '0%';
  const rounded = Math.round(value * 10) / 10;
  const text = Number.isInteger(rounded) ? String(rounded) : rounded.toFixed(1);
  return `${text}%`;
}

function formatResetAt(resetAt: string | null): string | null {
  if (resetAt === null) return null;
  const timestamp = Date.parse(resetAt);
  if (!Number.isFinite(timestamp)) return null;
  const d = new Date(timestamp);
  const p = (n: number) => String(n).padStart(2, '0');
  return `${p(d.getUTCDate())}.${p(d.getUTCMonth() + 1)} ${p(d.getUTCHours())}:${p(d.getUTCMinutes())} UTC`;
}

function formatQuotaValue(quota: BotQuota): string {
  return quota.unlimited ? '∞' : formatPercent(quota.remainingPercentage);
}

function wrapCompactEntries(entries: string[]): string[] {
  const lines: string[] = [];
  let current = '';
  for (const entry of entries) {
    if (current.length === 0) {
      current = entry;
      continue;
    }
    const candidate = `${current} · ${entry}`;
    if (candidate.length <= COMPACT_LINE_WIDTH) {
      current = candidate;
    } else {
      lines.push(current);
      current = entry;
    }
  }
  if (current.length > 0) lines.push(current);
  return lines;
}

function antigravitySummaryRank(label: string): number {
  const normalized = label.trim().toLowerCase();
  const index = ANTIGRAVITY_SUMMARY_QUOTAS.indexOf(normalized);
  return index === -1 ? Number.POSITIVE_INFINITY : index;
}

/**
 * Для antigravity оставляет только summary-квоты gemini_weekly и gemini_session
 * (в этом порядке, регистр label не важен). Если ни одной из них нет — старые
 * данные или другой формат — возвращает все квоты как раньше.
 */
export function selectProviderQuotas(provider: BotProviderQuota): BotQuota[] {
  if (provider.provider.trim().toLowerCase() !== ANTIGRAVITY_PROVIDER) {
    return provider.quotas;
  }
  const summary = provider.quotas.filter((quota) => Number.isFinite(antigravitySummaryRank(quota.label)));
  if (summary.length === 0) return provider.quotas;
  return [...summary].sort((a, b) => antigravitySummaryRank(a.label) - antigravitySummaryRank(b.label));
}

function formatProviderBlock(provider: BotProviderQuota): string {
  const providerName = provider.provider.trim() || 'провайдер';
  const accountName = provider.name.trim();
  const title =
    accountName.length > 0 && accountName !== providerName
      ? `${providerName} / ${accountName}`
      : providerName;
  const lines = [`${truncateText(title, 120)}${provider.isActive ? '' : ' (неактивно)'}`];
  const quotas = selectProviderQuotas(provider);

  if (provider.error !== null) {
    lines.push(`  ⚠️ ошибка: ${truncateText(provider.error, MAX_ERROR_LENGTH)}`);
  } else if (!provider.quotaSupported) {
    lines.push('  квоты не поддерживаются');
  } else if (quotas.length === 0) {
    lines.push('  нет данных о квотах');
  } else if (quotas.length <= COMPACT_QUOTA_THRESHOLD) {
    for (const quota of quotas) {
      const label = truncateText(quota.label, MAX_LABEL_LENGTH);
      const reset = quota.unlimited ? null : formatResetAt(quota.resetAt);
      lines.push(`  • ${label}: ${formatQuotaValue(quota)}${reset ? ` (сброс ${reset})` : ''}`);
    }
  } else {
    // Длинные списки квот (например, fallback по antigravity или другие провайдеры)
    // сжимаем в компактные строки: каждый остаток остаётся читаемым, но занимает меньше строк.
    const entries = quotas.map((quota) => {
      const label = truncateText(quota.label, MAX_LABEL_LENGTH);
      return `${label}: ${formatQuotaValue(quota)}`;
    });
    for (const line of wrapCompactEntries(entries)) {
      lines.push(`  ${line}`);
    }
  }

  return lines.join('\n');
}

function truncateBlock(block: string, maxLength: number): string {
  if (block.length <= maxLength) return block;
  return block.slice(0, Math.max(0, maxLength - 1)) + '…';
}

export function formatNodeQuotasMessage(data: BotNodeQuotas): string {
  const nodeTitle = data.nodeName.trim() || data.nodeId || 'нода';
  const headerLines = ['📊 Остатки квот провайдеров', `Нода: ${truncateText(nodeTitle, 200)}`];
  if (data.apiError !== null) {
    headerLines.push(`⚠️ Ошибка API ноды: ${truncateText(data.apiError, 200)}`);
  }
  const header = headerLines.join('\n');

  if (data.providers.length === 0) {
    return `${header}\n\nПровайдеры не найдены.`;
  }

  const budget = TELEGRAM_MESSAGE_LIMIT - QUOTA_TRUNCATION_NOTE.length;
  let text = header.length <= budget ? header : truncateBlock(header, budget);
  let truncated = header.length > budget;

  for (const provider of data.providers) {
    const block = formatProviderBlock(provider);
    const candidate = `${text}\n\n${block}`;
    if (candidate.length <= budget) {
      text = candidate;
      continue;
    }
    const available = budget - text.length - 2;
    if (available >= 60) {
      text = `${text}\n\n${truncateBlock(block, available)}`;
    }
    truncated = true;
    break;
  }

  if (truncated) {
    text += QUOTA_TRUNCATION_NOTE;
  }
  return text.length <= TELEGRAM_MESSAGE_LIMIT ? text : text.slice(0, TELEGRAM_MESSAGE_LIMIT);
}
