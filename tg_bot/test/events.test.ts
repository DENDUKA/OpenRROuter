import { describe, expect, it } from 'vitest';
import {
  EVENT_LIMITS,
  MARKETING_REPORT_SEVERITIES,
  MARKETING_REPORT_TYPES,
  parseFirstApiRequestEvent,
  parseMarketingReportEvent,
  parsePaymentCreatedEvent,
  parseSupportTicketEvent,
  parseTopUpCompletedEvent,
  parseUserRegisteredEvent,
} from '../src/events.js';

const validEvent = {
  id: 'evt-1',
  type: 'support_ticket',
  occurredAt: '2026-09-07T09:00:00Z',
  payload: { email: 'user@example.com', subject: 'Тема', message: 'Текст' },
};

describe('parseSupportTicketEvent', () => {
  it('принимает синтетическое валидное событие', () => {
    const result = parseSupportTicketEvent(validEvent);
    expect(result.ok).toBe(true);
  });

  it('обрезает пробелы в полях', () => {
    const result = parseSupportTicketEvent({
      ...validEvent,
      payload: { email: ' user@example.com ', subject: ' Тема ', message: ' Текст ' },
    });
    expect(result.ok && result.event.payload.email).toBe('user@example.com');
  });

  it('отклоняет не-объект', () => {
    for (const input of ['x', 1, null, [validEvent]]) {
      expect(parseSupportTicketEvent(input).ok).toBe(false);
    }
  });

  it('отклоняет чужой тип события', () => {
    const result = parseSupportTicketEvent({ ...validEvent, type: 'ad_hoc_message' });
    expect(result.ok).toBe(false);
    expect(result.ok === false && result.errors.some((e) => e.field === 'type')).toBe(true);
  });

  it('отклоняет пустой и слишком длинный id', () => {
    expect(parseSupportTicketEvent({ ...validEvent, id: '' }).ok).toBe(false);
    expect(parseSupportTicketEvent({ ...validEvent, id: 'x'.repeat(EVENT_LIMITS.idMax + 1) }).ok).toBe(false);
  });

  it('отклоняет некорректную дату', () => {
    expect(parseSupportTicketEvent({ ...validEvent, occurredAt: 'не-дата' }).ok).toBe(false);
    expect(parseSupportTicketEvent({ ...validEvent, occurredAt: '' }).ok).toBe(false);
  });

  it('отклоняет некорректный payload', () => {
    expect(parseSupportTicketEvent({ ...validEvent, payload: null }).ok).toBe(false);
    expect(
      parseSupportTicketEvent({ ...validEvent, payload: { email: 'user@example.com', subject: 'Тема' } }).ok,
    ).toBe(false);
    expect(parseSupportTicketEvent({ ...validEvent, payload: { ...validEvent.payload, email: 'без-собаки' } }).ok).toBe(
      false,
    );
    expect(
      parseSupportTicketEvent({ ...validEvent, payload: { ...validEvent.payload, email: 'user @example.com' } }).ok,
    ).toBe(false);
    expect(
      parseSupportTicketEvent({ ...validEvent, payload: { ...validEvent.payload, subject: '' } }).ok,
    ).toBe(false);
  });

  it('игнорирует посторонние поля вроде chat_id', () => {
    const result = parseSupportTicketEvent({ ...validEvent, chat_id: '-100999', token: 'nope' });
    expect(result.ok).toBe(true);
    expect(result.ok && (result.event as unknown as Record<string, unknown>)['chat_id']).toBeUndefined();
  });
});

describe('parseUserRegisteredEvent', () => {
  const validReg = {
    id: 'reg-1',
    type: 'user_registered',
    occurredAt: '2026-09-07T10:00:00Z',
    payload: { email: 'newuser@example.com' },
  };

  it('принимает корректное событие регистрации', () => {
    const res = parseUserRegisteredEvent(validReg);
    expect(res.ok).toBe(true);
    if (res.ok) {
      expect(res.event.type).toBe('user_registered');
      expect(res.event.payload.email).toBe('newuser@example.com');
    }
  });

  it('принимает корректное событие регистрации с дублями', () => {
    const res = parseUserRegisteredEvent({
      ...validReg,
      payload: {
        email: 'newuser@example.com',
        isDuplicate: true,
        duplicates: [
          { email: 'olduser@example.com', balanceUsd: 0.25 },
        ],
      },
    });
    expect(res.ok).toBe(true);
    if (res.ok) {
      expect(res.event.payload.isDuplicate).toBe(true);
      const dups = res.event.payload.duplicates;
      expect(dups).toBeDefined();
      if (dups && dups[0]) {
        expect(dups).toHaveLength(1);
        expect(dups[0].email).toBe('olduser@example.com');
        expect(dups[0].balanceUsd).toBe(0.25);
      }
    }
  });

  it('отклоняет некорректный email', () => {
    expect(parseUserRegisteredEvent({ ...validReg, payload: { email: '' } }).ok).toBe(false);
    expect(parseUserRegisteredEvent({ ...validReg, payload: { email: 'invalid' } }).ok).toBe(false);
    expect(parseUserRegisteredEvent({ ...validReg, payload: null }).ok).toBe(false);
  });
});

describe('parseTopUpCompletedEvent', () => {
  const validTopup = {
    id: 'top-1',
    type: 'topup_completed',
    occurredAt: '2026-09-08T10:00:00Z',
    payload: {
      email: 'payer@example.com',
      amountRub: 1500,
      creditedUsd: 16.25,
      provider: 'Rollypay (СБП)',
    },
  };

  it('принимает корректное событие пополнения', () => {
    const res = parseTopUpCompletedEvent(validTopup);
    expect(res.ok).toBe(true);
    if (res.ok) {
      expect(res.event.payload.amountRub).toBe(1500);
      expect(res.event.payload.creditedUsd).toBe(16.25);
      expect(res.event.payload.provider).toBe('Rollypay (СБП)');
    }
  });

  it('отклоняет нулевую или отрицательную сумму', () => {
    expect(parseTopUpCompletedEvent({ ...validTopup, payload: { ...validTopup.payload, amountRub: 0 } }).ok).toBe(false);
    expect(parseTopUpCompletedEvent({ ...validTopup, payload: { ...validTopup.payload, creditedUsd: -1 } }).ok).toBe(false);
  });
});

describe('parseFirstApiRequestEvent', () => {
  const validReq = {
    id: 'first-1',
    type: 'first_api_request',
    occurredAt: '2026-09-08T10:00:00Z',
    payload: {
      email: 'apiuser@example.com',
      model: 'anthropic/claude-3-5-sonnet',
    },
  };

  it('принимает корректное событие первого запроса', () => {
    const res = parseFirstApiRequestEvent(validReq);
    expect(res.ok).toBe(true);
    if (res.ok) {
      expect(res.event.payload.email).toBe('apiuser@example.com');
      expect(res.event.payload.model).toBe('anthropic/claude-3-5-sonnet');
    }
  });

  it('отклоняет событие без модели', () => {
    expect(parseFirstApiRequestEvent({ ...validReq, payload: { ...validReq.payload, model: '' } }).ok).toBe(false);
  });
});

describe('parsePaymentCreatedEvent', () => {
  const validPayment = {
    id: 'pay-1',
    type: 'payment_created',
    occurredAt: '2026-09-08T10:00:00Z',
    payload: {
      email: 'payer@example.com',
      amountRub: 1500,
      creditedUsd: 16.25,
      provider: 'Rollypay (СБП)',
    },
  };

  it('принимает корректное событие создания платежа', () => {
    const res = parsePaymentCreatedEvent(validPayment);
    expect(res.ok).toBe(true);
    if (res.ok) {
      expect(res.event.type).toBe('payment_created');
      expect(res.event.payload.amountRub).toBe(1500);
      expect(res.event.payload.creditedUsd).toBe(16.25);
      expect(res.event.payload.provider).toBe('Rollypay (СБП)');
    }
  });

  it('отклоняет нулевую или отрицательную сумму', () => {
    expect(parsePaymentCreatedEvent({ ...validPayment, payload: { ...validPayment.payload, amountRub: 0 } }).ok).toBe(false);
    expect(parsePaymentCreatedEvent({ ...validPayment, payload: { ...validPayment.payload, creditedUsd: -1 } }).ok).toBe(false);
  });

  it('отклоняет некорректный email', () => {
    expect(parsePaymentCreatedEvent({ ...validPayment, payload: { ...validPayment.payload, email: 'bad' } }).ok).toBe(false);
  });
});

describe('parseMarketingReportEvent', () => {
  const validMarketing = {
    id: 'mkt-1',
    type: 'marketing_report',
    occurredAt: '2026-12-20T09:00:00Z',
    payload: {
      reportType: 'daily_summary',
      period: '2026-12-20',
      summary: 'Расход 1200 ₽, 15 кликов, CPA 80 ₽',
      severity: 'info',
    },
  };

  it('принимает валидное событие и обрезает пробелы summary', () => {
    const res = parseMarketingReportEvent({
      ...validMarketing,
      payload: { ...validMarketing.payload, summary: '  Расход 1200 ₽  ' },
    });
    expect(res.ok).toBe(true);
    if (res.ok) {
      expect(res.event.type).toBe('marketing_report');
      expect(res.event.payload).toEqual({
        reportType: 'daily_summary',
        period: '2026-12-20',
        summary: 'Расход 1200 ₽',
        severity: 'info',
      });
    }
  });

  it('принимает все reportType, severity и период YYYY-MM', () => {
    for (const reportType of MARKETING_REPORT_TYPES) {
      for (const severity of MARKETING_REPORT_SEVERITIES) {
        const res = parseMarketingReportEvent({
          ...validMarketing,
          payload: { ...validMarketing.payload, reportType, severity, period: '2026-12' },
        });
        expect(res.ok).toBe(true);
      }
    }
  });

  it('принимает граничные id, occurredAt и summary, а также 31-символьную последовательность', () => {
    const res = parseMarketingReportEvent({
      ...validMarketing,
      id: 'i'.repeat(EVENT_LIMITS.idMax),
      payload: {
        ...validMarketing.payload,
        summary: 'т'.repeat(EVENT_LIMITS.marketingSummaryMax),
      },
    });
    expect(res.ok).toBe(true);
    expect(
      parseMarketingReportEvent({
        ...validMarketing,
        payload: { ...validMarketing.payload, summary: 'a'.repeat(31) },
      }).ok,
    ).toBe(true);
  });

  it('отклоняет не-объект и чужой тип события', () => {
    for (const input of ['x', 1, null, [validMarketing]]) {
      expect(parseMarketingReportEvent(input).ok).toBe(false);
    }
    const wrongType = parseMarketingReportEvent({ ...validMarketing, type: 'support_ticket' });
    expect(wrongType.ok).toBe(false);
    expect(wrongType.ok === false && wrongType.errors.some((e) => e.field === 'type')).toBe(true);
  });

  it('отклоняет неизвестный reportType', () => {
    for (const reportType of ['', 'weekly', 'unknown', null, 42]) {
      expect(
        parseMarketingReportEvent({
          ...validMarketing,
          payload: { ...validMarketing.payload, reportType },
        }).ok,
      ).toBe(false);
    }
  });

  it('отклоняет неверный формат и несуществующие календарные период', () => {
    for (const period of [
      '',
      '2026',
      '2026-1',
      '2026-1-01',
      '2026-13',
      '2026-00',
      '2026-02-29',
      '2026-13-01',
      '2026-04-31',
      '2026-12-32',
      '2026/12/20',
      '2026-12-20T00:00:00Z',
    ]) {
      expect(
        parseMarketingReportEvent({
          ...validMarketing,
          payload: { ...validMarketing.payload, period },
        }).ok,
      ).toBe(false);
    }
    expect(
      parseMarketingReportEvent({
        ...validMarketing,
        payload: { ...validMarketing.payload, period: '2024-02-29' },
      }).ok,
    ).toBe(true);
  });

  it('отклоняет неверную severity', () => {
    for (const severity of ['', 'debug', 'error', 'WARNING', null]) {
      expect(
        parseMarketingReportEvent({
          ...validMarketing,
          payload: { ...validMarketing.payload, severity },
        }).ok,
      ).toBe(false);
    }
  });

  it('отклоняет пустую и слишком длинную summary', () => {
    expect(
      parseMarketingReportEvent({
        ...validMarketing,
        payload: { ...validMarketing.payload, summary: '   ' },
      }).ok,
    ).toBe(false);
    expect(
      parseMarketingReportEvent({
        ...validMarketing,
        payload: { ...validMarketing.payload, summary: 'т'.repeat(EVENT_LIMITS.marketingSummaryMax + 1) },
      }).ok,
    ).toBe(false);
  });

  it('отклоняет email, токеноподобную строку и управляющие символы', () => {
    const badSummaries = [
      'Пишите на user@example.com',
      'Ключ sk_live_0123456789abcdef0123456789abcdef',
      'Обычный текст с токеном ' + 'A'.repeat(32),
      'Строка\tс табуляцией',
      'Строка\rс возвратом каретки',
      'Строка\u0007со звонком',
    ];
    for (const summary of badSummaries) {
      const res = parseMarketingReportEvent({
        ...validMarketing,
        payload: { ...validMarketing.payload, summary },
      });
      expect(res.ok).toBe(false);
      if (!res.ok) {
        expect(res.errors.some((e) => e.field === 'payload.summary')).toBe(true);
      }
    }
    expect(
      parseMarketingReportEvent({
        ...validMarketing,
        payload: { ...validMarketing.payload, summary: 'Первая строка\nВторая строка' },
      }).ok,
    ).toBe(true);
  });

  it('отклоняет неизвестные поля payload', () => {
    for (const extra of [
      { chatId: '-100999' },
      { chat_id: '-100999' },
      { rows: ['a', 'b'] },
      { sourceRows: 'a|b' },
    ]) {
      const res = parseMarketingReportEvent({
        ...validMarketing,
        payload: { ...validMarketing.payload, ...extra },
      });
      expect(res.ok).toBe(false);
      if (!res.ok) {
        expect(res.errors.some((e) => e.field.startsWith('payload.'))).toBe(true);
      }
    }
  });

  it('не переносит chat id из верхнего уровня события', () => {
    const res = parseMarketingReportEvent({
      ...validMarketing,
      chat_id: '-100999',
      chatId: '-100999',
    });
    expect(res.ok).toBe(true);
    if (res.ok) {
      const event = res.event as unknown as Record<string, unknown>;
      expect(event['chat_id']).toBeUndefined();
      expect(event['chatId']).toBeUndefined();
    }
  });

  it('отклоняет некорректные id и occurredAt', () => {
    expect(parseMarketingReportEvent({ ...validMarketing, id: '' }).ok).toBe(false);
    expect(
      parseMarketingReportEvent({ ...validMarketing, id: 'i'.repeat(EVENT_LIMITS.idMax + 1) }).ok,
    ).toBe(false);
    expect(parseMarketingReportEvent({ ...validMarketing, occurredAt: 'не-дата' }).ok).toBe(false);
    expect(
      parseMarketingReportEvent({
        ...validMarketing,
        occurredAt: '2026-12-20T09:00:00Z'.padEnd(EVENT_LIMITS.occurredAtMax + 1, 'x'),
      }).ok,
    ).toBe(false);
  });
});
