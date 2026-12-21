// Форматирование уведомлений для Telegram:
// 1) Обращение Support: email, тема и краткий текст обращения (сокращение помечается явно).
// 2) Регистрация пользователя: краткое сообщение с email.
// 3) Успешное пополнение: email, сумма RUB и USD, способ оплаты.
// 4) Первый API-запрос: email, модель.
// 5) Создание платежа: email, сумма RUB и USD, способ оплаты.
// 6) Утренняя сводка (daily digest): статистика за 24 часа.
// 7) Маркетинговый отчёт: агрегированная сводка без персональных данных.
// Отправляется обычным текстом: parse_mode не используется, предпросмотр ссылок отключается в транспорте.

import type {
  BotEvent,
  FirstApiRequestEvent,
  MarketingReportEvent,
  PaymentCreatedEvent,
  SupportTicketEvent,
  TopUpCompletedEvent,
  UserRegisteredEvent,
} from './events.js';

export const TELEGRAM_MESSAGE_LIMIT = 4096;
export const TRUNCATION_NOTE = '… (текст обращения сокращён)';
export const MARKETING_SUMMARY_TRUNCATION_NOTE = '… (сводка сокращена)';

function truncateBody(message: string, budget: number): string {
  if (message.length <= budget) return message;
  const usable = Math.max(0, budget - TRUNCATION_NOTE.length - 1);
  return message.slice(0, usable) + '\n' + TRUNCATION_NOTE;
}

function formatRub(amount: number): string {
  return amount.toLocaleString('ru-RU', { minimumFractionDigits: 0, maximumFractionDigits: 2 });
}

function formatUsd(amount: number): string {
  return amount.toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
}

export function formatSupportNotification(event: SupportTicketEvent): string {
  const header = `Новое обращение Support\nОт: ${event.payload.email}\nТема: ${event.payload.subject}\n\n`;
  const body = truncateBody(event.payload.message, TELEGRAM_MESSAGE_LIMIT - header.length);
  return header + body;
}

export function formatRegistrationNotification(event: UserRegisteredEvent): string {
  const lines = [
    '🎉 Новая регистрация',
    `Email: ${event.payload.email}`,
  ];

  if (event.payload.isDuplicate || (event.payload.duplicates && event.payload.duplicates.length > 0)) {
    lines.push('');
    lines.push('⚠️ Подозрение на дубль (совпадение по Яндекс.Метрике)');
    if (event.payload.duplicates && event.payload.duplicates.length > 0) {
      lines.push('Связанные аккаунты:');
      for (const dup of event.payload.duplicates) {
        lines.push(`• ${dup.email} — баланс: $${formatUsd(dup.balanceUsd)}`);
      }
    }
  }

  return lines.join('\n');
}

export function formatTopUpNotification(event: TopUpCompletedEvent): string {
  const rub = formatRub(event.payload.amountRub);
  const usd = formatUsd(event.payload.creditedUsd);
  return [
    '💳 Успешное пополнение баланса',
    `Пользователь: ${event.payload.email}`,
    `Сумма: ${rub} ₽ ($${usd})`,
    `Способ: ${event.payload.provider}`,
  ].join('\n');
}

export function formatFirstApiRequestNotification(event: FirstApiRequestEvent): string {
  return [
    '⚡️ Первый API-запрос пользователя',
    `Пользователь: ${event.payload.email}`,
    `Модель: ${event.payload.model}`,
  ].join('\n');
}

export function formatPaymentCreatedNotification(event: PaymentCreatedEvent): string {
  const rub = formatRub(event.payload.amountRub);
  const usd = formatUsd(event.payload.creditedUsd);
  return [
    '🧾 Создан платёж',
    `Пользователь: ${event.payload.email}`,
    `Сумма: ${rub} ₽ ($${usd})`,
    `Способ: ${event.payload.provider}`,
  ].join('\n');
}

function truncateMarketingSummary(header: string, summary: string): string {
  const body = summary.replace(/\S+@\S+\.\S+/g, '[email скрыт]');
  const full = header + body;
  if (full.length <= TELEGRAM_MESSAGE_LIMIT) return full;
  const note = `\n${MARKETING_SUMMARY_TRUNCATION_NOTE}`;
  const budget = TELEGRAM_MESSAGE_LIMIT - header.length - note.length;
  if (budget <= 0) return full.slice(0, TELEGRAM_MESSAGE_LIMIT);
  return header + body.slice(0, budget) + note;
}

export function formatMarketingReportNotification(event: MarketingReportEvent): string {
  const header = [
    `📊 Маркетинг Rawrter — ${event.payload.reportType}`,
    `Период: ${event.payload.period}`,
    `Важность: ${event.payload.severity}`,
    '',
    '',
  ].join('\n');
  return truncateMarketingSummary(header, event.payload.summary);
}

export interface ModelUsageSummary {
  modelId: string;
  tokens: number;
  costUsd: number;
}

export interface ClientUsageSummary {
  email: string;
  totalTokens: number;
  totalCostUsd: number;
  hasPaidTopup?: boolean;
  balanceUsd?: number;
  models: ModelUsageSummary[];
}

export interface RegisteredUserSummary {
  email: string;
  balanceUsd?: number;
  hasPaidTopup?: boolean;
}

export interface DailySummaryData {
  periodHours?: number;
  newRegistrations: number;
  topupsCount: number;
  topupsTotalRub: number;
  topupsTotalUsd: number;
  uniqueUsers: number;
  activeApiUsers?: number;
  clientsUsage?: ClientUsageSummary[];
  registeredUsers?: RegisteredUserSummary[];
}

function formatTokens(count: number): string {
  return count.toLocaleString('ru-RU').replace(/[\u00A0\u202F]/g, ' ');
}

function formatCostUsd(amount: number): string {
  if (amount === 0) return '0.00';
  if (amount < 0.0001) return '<0.0001';
  return amount.toLocaleString('en-US', {
    minimumFractionDigits: 2,
    maximumFractionDigits: amount < 0.01 ? 4 : 2,
  });
}

function formatClientBlock(client: ClientUsageSummary): string {
  const paymentTag = client.hasPaidTopup ? 'купленные $' : 'бесплатные $';
  const balanceStr = client.balanceUsd !== undefined ? `, баланс: $${formatCostUsd(client.balanceUsd)}` : '';
  const lines = [
    `• ${client.email} (${paymentTag}${balanceStr}) — $${formatCostUsd(client.totalCostUsd)} (${formatTokens(client.totalTokens)} токенов)`,
  ];
  for (const m of client.models) {
    lines.push(`  └ ${m.modelId}: ${formatTokens(m.tokens)} токенов ($${formatCostUsd(m.costUsd)})`);
  }
  return lines.join('\n');
}

export function formatDailySummaryMessages(summary: DailySummaryData): string[] {
  const rub = formatRub(summary.topupsTotalRub);
  const usd = formatUsd(summary.topupsTotalUsd);

  const regLines: string[] = [`👥 Новых регистраций: ${summary.newRegistrations}`];
  if (summary.registeredUsers && summary.registeredUsers.length > 0) {
    for (const u of summary.registeredUsers) {
      const status = u.hasPaidTopup ? 'пополнил' : 'не пополнял';
      const bal = u.balanceUsd !== undefined ? `$${formatCostUsd(u.balanceUsd)}` : '$0.00';
      regLines.push(`  • ${u.email} (${status}, баланс: ${bal})`);
    }
  }

  const baseText = [
    '📊 Утренняя сводка Rawrter',
    'Период: за последние 24 часа',
    '',
    ...regLines,
    `💳 Пополнений: ${summary.topupsCount} на сумму ${rub} ₽ ($${usd})`,
    `🌐 Уникальных пользователей: ${summary.uniqueUsers}`,
    `⚡️ Пользовались API: ${summary.activeApiUsers ?? 0}`,
  ].join('\n');

  if (!summary.clientsUsage || summary.clientsUsage.length === 0) {
    return [baseText];
  }

  const clientBlocks = summary.clientsUsage.map(formatClientBlock);

  // Проверяем, помещаются ли все клиенты в одно сообщение
  const singleHeader = '\n\nКлиенты API:\n';
  const totalSingleLength = baseText.length + singleHeader.length + clientBlocks.join('\n').length;
  if (totalSingleLength <= TELEGRAM_MESSAGE_LIMIT) {
    return [`${baseText}${singleHeader}${clientBlocks.join('\n')}`];
  }

  // Если не помещаются в одно сообщение, разбиваем клиентов на страницы (пагинация)
  const pages: string[][] = [[]];
  const maxFirstPage = TELEGRAM_MESSAGE_LIMIT - baseText.length - 60;
  const maxFollowPage = TELEGRAM_MESSAGE_LIMIT - 60;

  let currentPageIndex = 0;
  let currentPageLength = 0;

  for (const block of clientBlocks) {
    const limit = currentPageIndex === 0 ? maxFirstPage : maxFollowPage;
    const additionalLength = (currentPageLength > 0 ? 1 : 0) + block.length;

    if (currentPageLength > 0 && currentPageLength + additionalLength > limit) {
      currentPageIndex++;
      pages[currentPageIndex] = [];
      currentPageLength = 0;
    }

    pages[currentPageIndex]!.push(block);
    currentPageLength += (currentPageLength > 0 ? 1 : 0) + block.length;
  }

  const totalPages = pages.length;
  const result: string[] = [];

  for (let i = 0; i < totalPages; i++) {
    const pageBlocks = pages[i]!;
    if (i === 0) {
      const header = `\n\nКлиенты API (часть 1/${totalPages}):\n`;
      result.push(`${baseText}${header}${pageBlocks.join('\n')}`);
    } else {
      const header = `Клиенты API (часть ${i + 1}/${totalPages}):\n`;
      result.push(`${header}${pageBlocks.join('\n')}`);
    }
  }

  return result;
}

export function formatDailySummaryMessage(summary: DailySummaryData): string {
  const messages = formatDailySummaryMessages(summary);
  return messages[0]!;
}

export function formatEventNotification(event: BotEvent): string {
  switch (event.type) {
    case 'user_registered':
      return formatRegistrationNotification(event);
    case 'topup_completed':
      return formatTopUpNotification(event);
    case 'first_api_request':
      return formatFirstApiRequestNotification(event);
    case 'payment_created':
      return formatPaymentCreatedNotification(event);
    case 'marketing_report':
      return formatMarketingReportNotification(event);
    case 'support_ticket':
    default:
      return formatSupportNotification(event);
  }
}
