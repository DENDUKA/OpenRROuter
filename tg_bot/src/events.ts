// Контракт входящих событий и защитная валидация.
// Источник обязан передавать уже проверенные поля; бот не доверяет входу.

export const EVENT_LIMITS = {
  idMax: 64,
  occurredAtMax: 40,
  emailMax: 254,
  subjectMax: 200,
  messageMax: 5000,
  modelMax: 128,
  providerMax: 64,
  marketingSummaryMax: 800,
} as const;

export const MARKETING_REPORT_TYPES = [
  'health',
  'daily_summary',
  'spend_check',
  'weekly_review',
  'monthly_economics',
  'alert',
] as const;

export type MarketingReportType = (typeof MARKETING_REPORT_TYPES)[number];

export const MARKETING_REPORT_SEVERITIES = ['info', 'warning', 'critical'] as const;

export type MarketingReportSeverity = (typeof MARKETING_REPORT_SEVERITIES)[number];

export interface SupportTicketPayload {
  email: string;
  subject: string;
  message: string;
}

export interface SupportTicketEvent {
  id: string;
  type: 'support_ticket';
  occurredAt: string;
  payload: SupportTicketPayload;
}

export interface DuplicateAccountSummary {
  email: string;
  balanceUsd: number;
}

export interface UserRegisteredPayload {
  email: string;
  isDuplicate?: boolean;
  duplicates?: DuplicateAccountSummary[];
}

export interface UserRegisteredEvent {
  id: string;
  type: 'user_registered';
  occurredAt: string;
  payload: UserRegisteredPayload;
}

export interface TopUpCompletedPayload {
  email: string;
  amountRub: number;
  creditedUsd: number;
  provider: string;
}

export interface TopUpCompletedEvent {
  id: string;
  type: 'topup_completed';
  occurredAt: string;
  payload: TopUpCompletedPayload;
}

export interface FirstApiRequestPayload {
  email: string;
  model: string;
}

export interface FirstApiRequestEvent {
  id: string;
  type: 'first_api_request';
  occurredAt: string;
  payload: FirstApiRequestPayload;
}

export interface PaymentCreatedPayload {
  email: string;
  amountRub: number;
  creditedUsd: number;
  provider: string;
}

export interface PaymentCreatedEvent {
  id: string;
  type: 'payment_created';
  occurredAt: string;
  payload: PaymentCreatedPayload;
}

export interface MarketingReportPayload {
  reportType: MarketingReportType;
  period: string;
  summary: string;
  severity: MarketingReportSeverity;
}

export interface MarketingReportEvent {
  id: string;
  type: 'marketing_report';
  occurredAt: string;
  payload: MarketingReportPayload;
}

export type BotEvent =
  | SupportTicketEvent
  | UserRegisteredEvent
  | TopUpCompletedEvent
  | FirstApiRequestEvent
  | PaymentCreatedEvent
  | MarketingReportEvent;

export interface FieldError {
  field: string;
  reason: string;
}

export type ParseResult<T> =
  | { ok: true; event: T }
  | { ok: false; errors: FieldError[] };

function readString(value: unknown): string | null {
  return typeof value === 'string' ? value.trim() : null;
}

function readNumber(value: unknown): number | null {
  if (typeof value === 'number' && Number.isFinite(value)) return value;
  if (typeof value === 'string') {
    const parsed = Number.parseFloat(value);
    if (Number.isFinite(parsed)) return parsed;
  }
  return null;
}

function isMarketingReportType(value: string): value is MarketingReportType {
  return (MARKETING_REPORT_TYPES as readonly string[]).includes(value);
}

function isMarketingReportSeverity(value: string): value is MarketingReportSeverity {
  return (MARKETING_REPORT_SEVERITIES as readonly string[]).includes(value);
}

function isValidMarketingPeriod(value: string): boolean {
  const monthMatch = /^(\d{4})-(\d{2})$/.exec(value);
  if (monthMatch !== null) {
    const year = Number(monthMatch[1]);
    const month = Number(monthMatch[2]);
    return year >= 1 && year <= 9999 && month >= 1 && month <= 12;
  }

  const dateMatch = /^(\d{4})-(\d{2})-(\d{2})$/.exec(value);
  if (dateMatch !== null) {
    const year = Number(dateMatch[1]);
    const month = Number(dateMatch[2]);
    const day = Number(dateMatch[3]);
    if (year < 1 || year > 9999 || month < 1 || month > 12 || day < 1) return false;
    const date = new Date(0);
    date.setUTCHours(0, 0, 0, 0);
    date.setUTCFullYear(year, month - 1, day);
    return (
      date.getUTCFullYear() === year &&
      date.getUTCMonth() === month - 1 &&
      date.getUTCDate() === day
    );
  }

  return false;
}

const MARKETING_PAYLOAD_KEYS = new Set(['reportType', 'period', 'summary', 'severity']);
const MARKETING_EMAIL_PATTERN = /\S+@\S+\.\S+/;
const MARKETING_TOKEN_PATTERN = /[A-Za-z0-9_-]{32,}/;
const MARKETING_CONTROL_PATTERN = /[\u0000-\u0009\u000B-\u001F\u007F-\u009F]/;

export function parseSupportTicketEvent(input: unknown): ParseResult<SupportTicketEvent> {
  if (typeof input !== 'object' || input === null || Array.isArray(input)) {
    return { ok: false, errors: [{ field: 'body', reason: 'ожидается объект события' }] };
  }
  const obj = input as Record<string, unknown>;
  const errors: FieldError[] = [];

  const id = readString(obj.id);
  if (id === null || id.length === 0) errors.push({ field: 'id', reason: 'обязательная строка' });
  else if (id.length > EVENT_LIMITS.idMax) errors.push({ field: 'id', reason: `длина больше ${EVENT_LIMITS.idMax}` });

  if (obj.type !== 'support_ticket') errors.push({ field: 'type', reason: "допустимо только 'support_ticket'" });

  const occurredAt = readString(obj.occurredAt);
  if (occurredAt === null || occurredAt.length === 0) {
    errors.push({ field: 'occurredAt', reason: 'обязательная строка' });
  } else if (occurredAt.length > EVENT_LIMITS.occurredAtMax || Number.isNaN(Date.parse(occurredAt))) {
    errors.push({ field: 'occurredAt', reason: 'ожидается корректная дата в ISO 8601' });
  }

  if (typeof obj.payload !== 'object' || obj.payload === null || Array.isArray(obj.payload)) {
    errors.push({ field: 'payload', reason: 'ожидается объект payload' });
  } else {
    const payloadObj = obj.payload as Record<string, unknown>;
    const email = readString(payloadObj.email) ?? '';
    const subject = readString(payloadObj.subject) ?? '';
    const message = readString(payloadObj.message) ?? '';

    if (email.length === 0) errors.push({ field: 'payload.email', reason: 'обязательная строка' });
    else if (email.length > EVENT_LIMITS.emailMax || !email.includes('@') || /\s/.test(email)) {
      errors.push({ field: 'payload.email', reason: 'некорректный адрес' });
    }
    if (subject.length === 0) errors.push({ field: 'payload.subject', reason: 'обязательная строка' });
    else if (subject.length > EVENT_LIMITS.subjectMax) {
      errors.push({ field: 'payload.subject', reason: `длина больше ${EVENT_LIMITS.subjectMax}` });
    }
    if (message.length === 0) errors.push({ field: 'payload.message', reason: 'обязательная строка' });
    else if (message.length > EVENT_LIMITS.messageMax) {
      errors.push({ field: 'payload.message', reason: `длина больше ${EVENT_LIMITS.messageMax}` });
    }

    if (errors.length === 0 && id !== null && occurredAt !== null) {
      return { ok: true, event: { id, type: 'support_ticket', occurredAt, payload: { email, subject, message } } };
    }
  }

  return { ok: false, errors };
}

export function parseUserRegisteredEvent(input: unknown): ParseResult<UserRegisteredEvent> {
  if (typeof input !== 'object' || input === null || Array.isArray(input)) {
    return { ok: false, errors: [{ field: 'body', reason: 'ожидается объект события' }] };
  }
  const obj = input as Record<string, unknown>;
  const errors: FieldError[] = [];

  const id = readString(obj.id);
  if (id === null || id.length === 0) errors.push({ field: 'id', reason: 'обязательная строка' });
  else if (id.length > EVENT_LIMITS.idMax) errors.push({ field: 'id', reason: `длина больше ${EVENT_LIMITS.idMax}` });

  if (obj.type !== 'user_registered') errors.push({ field: 'type', reason: "допустимо только 'user_registered'" });

  const occurredAt = readString(obj.occurredAt);
  if (occurredAt === null || occurredAt.length === 0) {
    errors.push({ field: 'occurredAt', reason: 'обязательная строка' });
  } else if (occurredAt.length > EVENT_LIMITS.occurredAtMax || Number.isNaN(Date.parse(occurredAt))) {
    errors.push({ field: 'occurredAt', reason: 'ожидается корректная дата в ISO 8601' });
  }

  if (typeof obj.payload !== 'object' || obj.payload === null || Array.isArray(obj.payload)) {
    errors.push({ field: 'payload', reason: 'ожидается объект payload' });
  } else {
    const payloadObj = obj.payload as Record<string, unknown>;
    const email = readString(payloadObj.email) ?? '';
    if (email.length === 0) errors.push({ field: 'payload.email', reason: 'обязательная строка' });
    else if (email.length > EVENT_LIMITS.emailMax || !email.includes('@') || /\s/.test(email)) {
      errors.push({ field: 'payload.email', reason: 'некорректный адрес' });
    }

    const isDuplicate = typeof payloadObj.isDuplicate === 'boolean'
      ? payloadObj.isDuplicate
      : (typeof payloadObj.isDuplicate === 'string' ? payloadObj.isDuplicate === 'true' : false);

    let duplicates: DuplicateAccountSummary[] | undefined;
    if (Array.isArray(payloadObj.duplicates)) {
      duplicates = [];
      for (const item of payloadObj.duplicates) {
        if (typeof item === 'object' && item !== null && !Array.isArray(item)) {
          const itemObj = item as Record<string, unknown>;
          const dupEmail = readString(itemObj.email) ?? '';
          const dupBalance = readNumber(itemObj.balanceUsd) ?? 0;
          if (dupEmail.length > 0 && dupEmail.includes('@')) {
            duplicates.push({ email: dupEmail, balanceUsd: dupBalance });
          }
        }
      }
    }

    if (errors.length === 0 && id !== null && occurredAt !== null) {
      return {
        ok: true,
        event: {
          id,
          type: 'user_registered',
          occurredAt,
          payload: {
            email,
            ...(isDuplicate ? { isDuplicate: true } : {}),
            ...(duplicates && duplicates.length > 0 ? { duplicates } : {}),
          },
        },
      };
    }
  }

  return { ok: false, errors };
}

export function parseTopUpCompletedEvent(input: unknown): ParseResult<TopUpCompletedEvent> {
  if (typeof input !== 'object' || input === null || Array.isArray(input)) {
    return { ok: false, errors: [{ field: 'body', reason: 'ожидается объект события' }] };
  }
  const obj = input as Record<string, unknown>;
  const errors: FieldError[] = [];

  const id = readString(obj.id);
  if (id === null || id.length === 0) errors.push({ field: 'id', reason: 'обязательная строка' });
  else if (id.length > EVENT_LIMITS.idMax) errors.push({ field: 'id', reason: `длина больше ${EVENT_LIMITS.idMax}` });

  if (obj.type !== 'topup_completed') errors.push({ field: 'type', reason: "допустимо только 'topup_completed'" });

  const occurredAt = readString(obj.occurredAt);
  if (occurredAt === null || occurredAt.length === 0) {
    errors.push({ field: 'occurredAt', reason: 'обязательная строка' });
  } else if (occurredAt.length > EVENT_LIMITS.occurredAtMax || Number.isNaN(Date.parse(occurredAt))) {
    errors.push({ field: 'occurredAt', reason: 'ожидается корректная дата в ISO 8601' });
  }

  if (typeof obj.payload !== 'object' || obj.payload === null || Array.isArray(obj.payload)) {
    errors.push({ field: 'payload', reason: 'ожидается объект payload' });
  } else {
    const payloadObj = obj.payload as Record<string, unknown>;
    const email = readString(payloadObj.email) ?? '';
    const amountRub = readNumber(payloadObj.amountRub);
    const creditedUsd = readNumber(payloadObj.creditedUsd);
    const provider = readString(payloadObj.provider) ?? 'СБП';

    if (email.length === 0) errors.push({ field: 'payload.email', reason: 'обязательная строка' });
    else if (email.length > EVENT_LIMITS.emailMax || !email.includes('@') || /\s/.test(email)) {
      errors.push({ field: 'payload.email', reason: 'некорректный адрес' });
    }

    if (amountRub === null || amountRub <= 0) {
      errors.push({ field: 'payload.amountRub', reason: 'ожидается положительное число' });
    }
    if (creditedUsd === null || creditedUsd <= 0) {
      errors.push({ field: 'payload.creditedUsd', reason: 'ожидается положительное число' });
    }
    if (provider.length > EVENT_LIMITS.providerMax) {
      errors.push({ field: 'payload.provider', reason: `длина больше ${EVENT_LIMITS.providerMax}` });
    }

    if (errors.length === 0 && id !== null && occurredAt !== null && amountRub !== null && creditedUsd !== null) {
      return {
        ok: true,
        event: {
          id,
          type: 'topup_completed',
          occurredAt,
          payload: { email, amountRub, creditedUsd, provider },
        },
      };
    }
  }

  return { ok: false, errors };
}

export function parseFirstApiRequestEvent(input: unknown): ParseResult<FirstApiRequestEvent> {
  if (typeof input !== 'object' || input === null || Array.isArray(input)) {
    return { ok: false, errors: [{ field: 'body', reason: 'ожидается объект события' }] };
  }
  const obj = input as Record<string, unknown>;
  const errors: FieldError[] = [];

  const id = readString(obj.id);
  if (id === null || id.length === 0) errors.push({ field: 'id', reason: 'обязательная строка' });
  else if (id.length > EVENT_LIMITS.idMax) errors.push({ field: 'id', reason: `длина больше ${EVENT_LIMITS.idMax}` });

  if (obj.type !== 'first_api_request') errors.push({ field: 'type', reason: "допустимо только 'first_api_request'" });

  const occurredAt = readString(obj.occurredAt);
  if (occurredAt === null || occurredAt.length === 0) {
    errors.push({ field: 'occurredAt', reason: 'обязательная строка' });
  } else if (occurredAt.length > EVENT_LIMITS.occurredAtMax || Number.isNaN(Date.parse(occurredAt))) {
    errors.push({ field: 'occurredAt', reason: 'ожидается корректная дата в ISO 8601' });
  }

  if (typeof obj.payload !== 'object' || obj.payload === null || Array.isArray(obj.payload)) {
    errors.push({ field: 'payload', reason: 'ожидается объект payload' });
  } else {
    const payloadObj = obj.payload as Record<string, unknown>;
    const email = readString(payloadObj.email) ?? '';
    const model = readString(payloadObj.model) ?? '';

    if (email.length === 0) errors.push({ field: 'payload.email', reason: 'обязательная строка' });
    else if (email.length > EVENT_LIMITS.emailMax || !email.includes('@') || /\s/.test(email)) {
      errors.push({ field: 'payload.email', reason: 'некорректный адрес' });
    }

    if (model.length === 0) errors.push({ field: 'payload.model', reason: 'обязательная строка' });
    else if (model.length > EVENT_LIMITS.modelMax) {
      errors.push({ field: 'payload.model', reason: `длина больше ${EVENT_LIMITS.modelMax}` });
    }

    if (errors.length === 0 && id !== null && occurredAt !== null) {
      return {
        ok: true,
        event: {
          id,
          type: 'first_api_request',
          occurredAt,
          payload: { email, model },
        },
      };
    }
  }

  return { ok: false, errors };
}

export function parsePaymentCreatedEvent(input: unknown): ParseResult<PaymentCreatedEvent> {
  if (typeof input !== 'object' || input === null || Array.isArray(input)) {
    return { ok: false, errors: [{ field: 'body', reason: 'ожидается объект события' }] };
  }
  const obj = input as Record<string, unknown>;
  const errors: FieldError[] = [];

  const id = readString(obj.id);
  if (id === null || id.length === 0) errors.push({ field: 'id', reason: 'обязательная строка' });
  else if (id.length > EVENT_LIMITS.idMax) errors.push({ field: 'id', reason: `длина больше ${EVENT_LIMITS.idMax}` });

  if (obj.type !== 'payment_created') errors.push({ field: 'type', reason: "допустимо только 'payment_created'" });

  const occurredAt = readString(obj.occurredAt);
  if (occurredAt === null || occurredAt.length === 0) {
    errors.push({ field: 'occurredAt', reason: 'обязательная строка' });
  } else if (occurredAt.length > EVENT_LIMITS.occurredAtMax || Number.isNaN(Date.parse(occurredAt))) {
    errors.push({ field: 'occurredAt', reason: 'ожидается корректная дата в ISO 8601' });
  }

  if (typeof obj.payload !== 'object' || obj.payload === null || Array.isArray(obj.payload)) {
    errors.push({ field: 'payload', reason: 'ожидается объект payload' });
  } else {
    const payloadObj = obj.payload as Record<string, unknown>;
    const email = readString(payloadObj.email) ?? '';
    const amountRub = readNumber(payloadObj.amountRub);
    const creditedUsd = readNumber(payloadObj.creditedUsd);
    const provider = readString(payloadObj.provider) ?? 'СБП';

    if (email.length === 0) errors.push({ field: 'payload.email', reason: 'обязательная строка' });
    else if (email.length > EVENT_LIMITS.emailMax || !email.includes('@') || /\s/.test(email)) {
      errors.push({ field: 'payload.email', reason: 'некорректный адрес' });
    }

    if (amountRub === null || amountRub <= 0) {
      errors.push({ field: 'payload.amountRub', reason: 'ожидается положительное число' });
    }
    if (creditedUsd === null || creditedUsd <= 0) {
      errors.push({ field: 'payload.creditedUsd', reason: 'ожидается положительное число' });
    }
    if (provider.length > EVENT_LIMITS.providerMax) {
      errors.push({ field: 'payload.provider', reason: `длина больше ${EVENT_LIMITS.providerMax}` });
    }

    if (errors.length === 0 && id !== null && occurredAt !== null && amountRub !== null && creditedUsd !== null) {
      return {
        ok: true,
        event: {
          id,
          type: 'payment_created',
          occurredAt,
          payload: { email, amountRub, creditedUsd, provider },
        },
      };
    }
  }

  return { ok: false, errors };
}

export function parseMarketingReportEvent(input: unknown): ParseResult<MarketingReportEvent> {
  if (typeof input !== 'object' || input === null || Array.isArray(input)) {
    return { ok: false, errors: [{ field: 'body', reason: 'ожидается объект события' }] };
  }
  const obj = input as Record<string, unknown>;
  const errors: FieldError[] = [];

  const id = readString(obj.id);
  if (id === null || id.length === 0) errors.push({ field: 'id', reason: 'обязательная строка' });
  else if (id.length > EVENT_LIMITS.idMax) errors.push({ field: 'id', reason: `длина больше ${EVENT_LIMITS.idMax}` });

  if (obj.type !== 'marketing_report') {
    errors.push({ field: 'type', reason: "допустимо только 'marketing_report'" });
  }

  const occurredAt = readString(obj.occurredAt);
  if (occurredAt === null || occurredAt.length === 0) {
    errors.push({ field: 'occurredAt', reason: 'обязательная строка' });
  } else if (occurredAt.length > EVENT_LIMITS.occurredAtMax || Number.isNaN(Date.parse(occurredAt))) {
    errors.push({ field: 'occurredAt', reason: 'ожидается корректная дата в ISO 8601' });
  }

  if (typeof obj.payload !== 'object' || obj.payload === null || Array.isArray(obj.payload)) {
    errors.push({ field: 'payload', reason: 'ожидается объект payload' });
  } else {
    const payloadObj = obj.payload as Record<string, unknown>;

    for (const key of Object.keys(payloadObj)) {
      if (!MARKETING_PAYLOAD_KEYS.has(key)) {
        errors.push({ field: `payload.${key}`, reason: 'неизвестное поле' });
      }
    }

    const reportTypeRaw = readString(payloadObj.reportType);
    const reportType = reportTypeRaw !== null && isMarketingReportType(reportTypeRaw) ? reportTypeRaw : null;
    if (reportType === null) {
      errors.push({
        field: 'payload.reportType',
        reason: `допустимо только ${MARKETING_REPORT_TYPES.join(', ')}`,
      });
    }

    const period = readString(payloadObj.period) ?? '';
    if (period.length === 0) {
      errors.push({ field: 'payload.period', reason: 'обязательная строка' });
    } else if (!isValidMarketingPeriod(period)) {
      errors.push({ field: 'payload.period', reason: 'ожидается YYYY-MM-DD или YYYY-MM' });
    }

    const summary = readString(payloadObj.summary) ?? '';
    if (summary.length === 0) {
      errors.push({ field: 'payload.summary', reason: 'обязательная строка' });
    } else {
      if (summary.length > EVENT_LIMITS.marketingSummaryMax) {
        errors.push({ field: 'payload.summary', reason: `длина больше ${EVENT_LIMITS.marketingSummaryMax}` });
      }
      if (MARKETING_EMAIL_PATTERN.test(summary)) {
        errors.push({ field: 'payload.summary', reason: 'email-адреса запрещены' });
      }
      if (MARKETING_TOKEN_PATTERN.test(summary)) {
        errors.push({ field: 'payload.summary', reason: 'похожие на секреты последовательности запрещены' });
      }
      if (MARKETING_CONTROL_PATTERN.test(summary)) {
        errors.push({ field: 'payload.summary', reason: 'управляющие символы запрещены (кроме \\n)' });
      }
    }

    const severityRaw = readString(payloadObj.severity);
    const severity = severityRaw !== null && isMarketingReportSeverity(severityRaw) ? severityRaw : null;
    if (severity === null) {
      errors.push({
        field: 'payload.severity',
        reason: `допустимо только ${MARKETING_REPORT_SEVERITIES.join(', ')}`,
      });
    }

    if (
      errors.length === 0 &&
      id !== null &&
      occurredAt !== null &&
      reportType !== null &&
      severity !== null
    ) {
      return {
        ok: true,
        event: {
          id,
          type: 'marketing_report',
          occurredAt,
          payload: { reportType, period, summary, severity },
        },
      };
    }
  }

  return { ok: false, errors };
}
