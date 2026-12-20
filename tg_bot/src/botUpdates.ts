// Обработчик входящих Telegram updates для меню «Квоты провайдеров на нодах».
// Updates принимаются ТОЛЬКО из чата TELEGRAM_CHAT_ID; чужие чаты и пользователи
// молча игнорируются (без ответа и без логирования содержимого сообщений).
// Тексты сообщений и токены не логируются.

import {
  buildNodesKeyboard,
  formatNodeQuotasMessage,
  formatNodesMessage,
  isQuotaCommand,
  parseNodeCallbackData,
} from './quotaFormat.js';
import type { SafeLogger } from './safelog.js';
import type {
  SendMessageOptions,
  TelegramCallbackQuery,
  TelegramMessage,
  TelegramTransport,
  TelegramUpdate,
} from './telegram.js';
import type { BotNode, BotNodeQuotas, WebAppBotClient, WebAppResult } from './webappBotApi.js';

export interface QuotaBotDeps {
  chatId: string;
  transport: TelegramTransport;
  webapp: WebAppBotClient;
  logger?: SafeLogger;
}

export class QuotaBot {
  constructor(private readonly deps: QuotaBotDeps) {}

  async handleUpdate(update: TelegramUpdate): Promise<void> {
    if (update.message) {
      await this.handleMessage(update.message);
      return;
    }
    if (update.callback_query) {
      await this.handleCallbackQuery(update.callback_query);
    }
  }

  private isAllowedChat(chat: { id?: unknown } | undefined): boolean {
    if (!chat) return false;
    const id = chat.id;
    if (typeof id !== 'string' && typeof id !== 'number') return false;
    return String(id) === this.deps.chatId;
  }

  private async handleMessage(message: TelegramMessage): Promise<void> {
    if (!this.isAllowedChat(message.chat)) return;
    const text = typeof message.text === 'string' ? message.text : '';
    if (!isQuotaCommand(text)) return;
    await this.showNodes();
  }

  private async handleCallbackQuery(query: TelegramCallbackQuery): Promise<void> {
    if (!this.isAllowedChat(query.message?.chat)) return;

    const nodeId = parseNodeCallbackData(query.data);
    if (nodeId === null) {
      await this.safeAnswerCallback(query.id, 'Кнопка не распознана.');
      return;
    }
    await this.safeAnswerCallback(query.id);

    let result: WebAppResult<BotNodeQuotas>;
    try {
      result = await this.deps.webapp.fetchProviderQuotas(nodeId);
    } catch (err) {
      this.deps.logger?.error('quota_bot_quotas_request_failed', { error: errorName(err) });
      await this.safeSend('⚠️ Не удалось получить данные о квотах. Попробуйте позже.');
      return;
    }
    if (!result.ok) {
      await this.safeSend(`⚠️ ${result.message}`);
      return;
    }
    await this.safeSend(formatNodeQuotasMessage(result.data));
  }

  private async showNodes(): Promise<void> {
    let result: WebAppResult<BotNode[]>;
    try {
      result = await this.deps.webapp.fetchNodes();
    } catch (err) {
      this.deps.logger?.error('quota_bot_nodes_request_failed', { error: errorName(err) });
      await this.safeSend('⚠️ Не удалось получить список нод. Попробуйте позже.');
      return;
    }
    if (!result.ok) {
      await this.safeSend(`⚠️ ${result.message}`);
      return;
    }
    const nodes = result.data;
    const options: SendMessageOptions | undefined =
      nodes.length > 0 ? { replyMarkup: buildNodesKeyboard(nodes) } : undefined;
    await this.safeSend(formatNodesMessage(nodes), options);
  }

  private async safeAnswerCallback(callbackQueryId: string, text?: string): Promise<void> {
    try {
      await this.deps.transport.answerCallbackQuery(callbackQueryId, text);
    } catch (err) {
      this.deps.logger?.warn('quota_bot_answer_failed', { error: errorName(err) });
    }
  }

  private async safeSend(text: string, options?: SendMessageOptions): Promise<void> {
    try {
      const outcome = await this.deps.transport.sendMessage(text, options);
      if (outcome !== 'sent') {
        this.deps.logger?.warn('quota_bot_send_failed', { outcome });
      }
    } catch (err) {
      this.deps.logger?.error('quota_bot_send_error', { error: errorName(err) });
    }
  }
}

function errorName(err: unknown): string {
  return err instanceof Error ? err.name : 'unknown';
}
