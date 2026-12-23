# Статус приёмки окружения `orr-marketing`

Дата: **2026-12-21**. Регион: Россия. Активной рекламы нет; рекламные расходы — **0 ₽**. Wordstat: один тестовый запрос — **20 ₽ из стартового гранта**, собственных денег 0 ₽.
Утверждённый план: [ImplementationPlan.md](ImplementationPlan.md).

## Итог

Первый этап (подготовка окружения без запуска маркетинга) выполнен в объёме, доступном на этом ПК.  
**Готово:** роли и профили, навыки, методы, MCP-адаптер только для чтения, общие задачи/журнал/согласования, агрегатор и проверки, расписание Windows, структура Google Таблицы, локальная модель доставки в бота, Wordstat API (в пределах бюджета), Codex CLI из приложения ChatGPT (подключён и проверен вживую).

**Ожидает владельца/сервера** (не считается подключённым): Google Sheets API, живая выгрузка Rawrter-аналитики, выкладка бота и контрольная отправка, отдельная учётная запись Windows для фоновых задач.

**Дополнение от 2026-12-23.** В команду добавлен `lifecycle-marketer` для активации и возврата ранее зарегистрированных пользователей. Профиль DSH Desktop обновлён, в Codex добавлена проектная роль и общий навык `orr-lifecycle`. Для работы по базе используются обезличенные сводки. Первую отправку владелец поручает отдельно.

## 1. Проверки на реальных данных

| Что | Команда/инструмент | Результат | Доказательство |
| --- | --- | --- | --- |
| Версии окружения | `launch.ps1 -Mode versions` / `versions.snapshot()` | снят снимок: Python 3.14.0, Node v24.11.0, **Codex CLI `codex-cli 0.179.0-alpha.5.1`** (внутри ChatGPT `OpenAI.Codex 26.1215.2850.0`, обёртка `C:\Users\pro\.local\bin\codex.cmd`; вход ChatGPT), commit `0f491fa8`, профили DSH (orr-team 10 чел., orr-marketing 6 специалистов + капитан), `mcp-yandex-ads` disabled, `mcp-orr-marketing` включён | `%LOCALAPPDATA%\Rawrter\Marketing\backups\versions-latest.json` |
| Директ: чтение кампаний | `direct_campaigns` (MCP) / probe | **OK**: 3 кампании (2 ARCHIVED, 1 DRAFT/OFF), активных показов нет | `reports/2026-12-21/health.json`, лог MCP-смоука |
| Метрика: цели | `metrika_goals` | **OK**: 33 цели счётчика 111582266 | `health.json` |
| Метрика: визиты | `metrika_visits` текущий месяц | **OK**: данные получены, `sampled=false`; часовой пояс счётчика — Москва | `health.json` |
| Google Таблица: чтение через API | `sheet_expenses` | **не подтверждено**: `ORR_GOOGLE_SHEETS_TOKEN` не задан | `health.json` → `sheet_expenses: unavailable` |
| Google Таблица: структура | редакторская сессия владельца + выгрузка xlsx | **OK**: добавлены 3 листа, исходные 6 листов и формулы сохранены; формулы проверены в Google (с разделителем `;`), «Сводка» показывает «нет данных за месяц»; копия в Drive создана | `backup/google-sheet-2026-12-21.xlsx` (до), `google-sheet-2026-12-21-final.xlsx` (после), Drive-копия |
| Rawrter-аналитика | `rawrter_analytics` | **не подключено**: агрегат не опубликован, ответ `aggregate is not published` | `health.json` |
| Wordstat API | `wordstat_top` | **OK**: платёжный аккаунт активен (карта), стартовый грант 4000 ₽ (21.12.2026–19.02.2027); сервисный аккаунт `orr-marketing-wordstat` (ID `ajetj79lbmcho8r5b2op`, роль `search-api.webSearch.user`), API-ключ (ID `aje4gqts3is3bi9nf9o1`, scope `yc.search-api.execute`) и `folderId` в DPAPI. Тестовый `topRequests` «api» (регион 225) успешен: 20 результатов, списание 20 ₽; локальный бюджет: грант использован на 20/4000 ₽, реальных денег 0 ₽. Лимит владельца: **500 ₽/мес собственных денег**; грант 4000 ₽ до 19.02.2027. Предохранитель `wordstat_budget.py` | запись в журнале, задача №3, `wordstat_budget.sqlite3` |
| Доставка в бота | локальный симулятор + тесты | **локально OK**, серверная выкладка и контрольная отправка **не выполнялись** | `tg_bot` tests, `acceptance.py` |

## 2. Проверки на тестовых примерах

`marketing/tools/acceptance.py` → `reports/acceptance-2026-12-21.json`: **7 из 7 сценариев пройдены**.

| Сценарий | Результат | Где доказательство |
| --- | --- | --- |
| Общая карточка Codex → DSH → Codex, версии/владелец/журнал | OK | `acceptance.py` s1, `tests/test_workflow.py` |
| Атрибуция first/last/assist, 5 000 ₽ один раз в финансовом итоге, непривязанные оплаты | OK (в контрольном наборе: net 11 000 ₽, first Search 9 000 ₽, last Retarget 5 000 ₽, unattributed 2 000 ₽, компания 15 000 ₽ отдельно) | `tests/test_data.py`, `acceptance.py` s2 |
| Расходы: 3 100 ₽ за 31 день → 1 000 ₽ и 2 100 ₽ | OK | `tests/test_expenses.py`, `acceptance.py` s3 |
| Возврат, дубль операции, отсутствие курса/периода, нулевой знаменатель | OK (помечаются, не превращаются в 0) | `tests/test_expenses.py` |
| Повторная покупка, инфраструктура отдельно, малые группы скрыты | OK | `tests/test_expenses.py`, `tests/test_data.py` |
| Согласование: чужой кабинет, пустой id, подмена параметров, повтор, `confirm=true` без токена, производственный транспорт запрещён | OK (все отклонены; тестовый транспорт применяет только с валидным одноразовым токеном) | `tests/test_approvals.py`, `acceptance.py` s4 |
| Доставка: повтор не отправляет второй раз, `failed` можно повторить, `unknown` требует сверки, прерванный `pending` → `unknown` | OK | `tests/test_workflow.py`, `acceptance.py` s5 |
| Health: пропущенные дни помечены `late`, повторный запуск не дублирует | OK | `tests/test_workflow.py`, `acceptance.py` s6 |
| Импорт Вордстата CSV/TSV/XLSX; ошибки формата/чисел/отрицательных значений | OK | `tests/test_wordstat_import.py`, `acceptance.py` s7 |
| Бюджет Wordstat: грант расходуется первым, лимит 500 ₽/мес собственных денег, сброс месяца, истечение гранта 19.02.2027, возврат резерва при 4xx, unknown удерживает резерв | OK | `tests/test_wordstat_budget.py` |
| Telegram-бот: новый маршрут/валидация/дедупликация/фиксированный получатель/запрет email и токенов | OK: typecheck, 153 теста (14 файлов), build | `tg_bot/test/marketing-report.test.ts` и существующие тесты |
| Локальная сборка баннера (fallback): SVG 1200×628, экранирование, перенос заголовка, ошибки входа | OK | `tests/test_banner.py`, `marketing/tools/banner.py`, `marketing/templates/banner.svg` |

Дополнительно: `marketing/tools/tests` — **78 unit-тестов**, все пройдены.

**Каталог навыков и Codex (аудит 2026-12-21).** В DSH видны все запланированные: проектные `orr-marketing`, `orr-wordstat`, `orr-direct`, `orr-metrika`, `orr-economics`, `orr-b2b`, `orr-creative`, `orr-marketing-review`; заимствованные `analytics`, `attribution`, `conversion-tracking`, `ad-creative`, `copywriting`, `cro`; дополнительные `market-research`, `competitive-platform-analysis`. В `orr-direct` исправлено YAML-экранирование `description` (незакавыченное двоеточие ломало разбор, и навык не попадал в каталог). Генератор изображений: в DSH инструмент не предоставлен; добавлен локальный fallback `banner.py` + `templates/banner.svg` (SVG 1200×628).
**Codex CLI найден** внутри приложения ChatGPT (`C:\Program Files\WindowsApps\OpenAI.Codex_26.1215.2850.0_x64__2p2nqsd0c76g0\app\resources\codex.exe`, v0.179.0-alpha.5.1), вход выполнен через ChatGPT; в PATH добавлена устойчивая обёртка `C:\Users\pro\.local\bin\codex.cmd` (ищет актуальный пакет OpenAI.Codex). `codex mcp get orr_marketing` → enabled; проектные skills и 7 субагентов (`marketing-lead`, `market-research`, `direct-specialist`, `marketing-analyst`, `b2b-marketer`, `creative`, `marketing-auditor`) видны в Codex. Живой `codex exec` и `comment.codex_comment` проверены: получен валидный JSON-комментарий.
**Чистка навыков (2026-12-21):** лишние глобальные ECC-навыки убраны в архив `%LOCALAPPDATA%\Rawrter\Marketing\backups\skills-trim-2026-12-21\` (манифест `skills-trim-manifest.json`; источник `C:\Users\pro\ECC\skills` не тронут): из `~/.codex/skills` убрано 325 (осталось `.system`, `market-research`, `competitive-platform-analysis`), из `~/.dsh/skills` — 328 (осталось `market-research`, `competitive-platform-analysis`, `coderun-cp`, `csharp-cp-perf`). Проектные 17 (`marketing/.agents` → `.agents/skills`) и общие пользовательские `~/.agents/skills` (27) оставлены. После чистки `codex exec` проходит без предупреждения о бюджете навыков; `codex debug prompt-input` перечисляет проектные навыки и `orr-direct`.
MCP-смоук по stdio: `initialize` → `orr-marketing 1.0.0`, **23 инструмента**, чтение Директа и Метрики работает, `rawrter_analytics` честно отвечает ошибкой.

## 3. Безопасность и границы

- В MCP нет инструментов записи в Директ, согласования/применения изменений, произвольного URL/SQL/выбора кабинета. `confirm=true` без токена отклоняется.
- Секреты — только в DPAPI текущего пользователя; каталог состояния закрыт ACL только для текущего пользователя. Ключ согласования не попадает в MCP-процесс. В репозитории/отчётах секретов нет.
- В отчётах и событии бота нет email, ClientID, ключей и строк исходных таблиц; группы меньше 5 скрыты; бан-поля в опубликованном агрегате отклоняются.
- Рабочий рекламный кабинет не менялся: выполнялись только чтения.

## 4. Решения владельца: выполнено и ожидает

Решения владельца от 2026-12-21 и карточки в общем журнале:

1. **Google Sheets API — задача №2.** Пока токен не выдаётся (решение владельца). Когда будет готово: выдать токен только на чтение книги `13SKNgGLNRFUh49GpXY8tIqnImAmug4kgghkb0P2y5ng` (OAuth или сервис-аккаунт с доступом читателя), сохранить `ORR_GOOGLE_SHEETS_TOKEN` через `store_credential.ps1`, повторить `probe` и сравнить итоги с браузерной выгрузкой.
2. **Wordstat — задача №3 (выполнена).** API подключён и проверен одним запросом (20 ₽ из гранта). Правило бюджета: **не более 500 ₽ собственных денег в календарный месяц**, стартовый грант **4000 ₽** расходуется первым до **19.02.2027** (грант покрывает Search API/Wordstat; исключения: Compute Cloud GPU, Marketplace, Support, Postbox). Предохранитель — `wordstat_budget.py` + `settings.json`; остаток — в `marketing_source_status.wordstat_budget`, сверять с Yandex Cloud Billing (локальный учёт считает только Wordstat). Плановые health-проверки API не вызывают; каждый платный запрос — ручной, в пределах бюджета. Лимит/грант без владельца не менять.
3. **Rawrter-аналитика — задача №4.** Источник и владелец доступа уточняются. Нужна доверенная выгрузка `rawrter.marketing.export.v1` (без персональных данных) и публикация агрегата (`publish.py`); сырые события агентам не передавать.
4. **Бот — задача №5, выкладка ОТЛОЖЕНА.** Владелец решил пока не выкатывать обновлённый `tg_bot`. Без отдельного поручения выкладку не выполнять. После поручения: выложить, задать в DPAPI `ORR_MARKETING_BOT_URL` и `ORR_MARKETING_BOT_INBOUND_TOKEN` (не токен Telegram-бота), выполнить контрольную отправку владельцу и только потом включить `ORR_MARKETING_SEND_ENABLED=1`.
5. **Фоновая учётная запись Windows — задача №6.** Создать отдельную учётную запись с доступом только к необходимым ресурсам и перенести на неё задание «ORR Marketing Daily Health». Требуются права администратора; сейчас задание работает под текущим пользователем.
6. **Codex CLI — найден и проверен.** Используется CLI из приложения ChatGPT (`OpenAI.Codex`, v0.179.0-alpha.5.1), вход через ChatGPT; обёртка `C:\Users\pro\.local\bin\codex.cmd`. `codex exec` с `--sandbox read-only` и таймаутом работает; `comment.codex_comment` вживую вернул JSON-комментарий. Автоматические комментарии в расписании **пока выключены** (`ORR_MARKETING_CODEX_COMMENT=1` не задан) — включить отдельным решением, чтобы не расходовать лимит ChatGPT без согласования. `versions.snapshot()` теперь фиксирует версию и путь Codex.

## 5. Откат

- Расписание: `pwsh -File marketing/tools/launch.ps1 -Mode schedule uninstall-task`.
- Конфигурации: файлы в `%LOCALAPPDATA%\Rawrter\Marketing\backups\` (`codex.config.toml*`, `dsh.cordis.patch.yml*`); либо удалить только `mcp-orr-marketing` и профиль `orr-marketing`.
- Google Таблица: исходная копия xlsx и копия в Drive; новые листы можно удалить — исходные листы не менялись.
- Отчёты и журнал остаются в `%LOCALAPPDATA%\Rawrter\Marketing`.
