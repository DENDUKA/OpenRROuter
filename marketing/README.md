# Маркетинг Rawrter — рабочее окружение

Первая версия окружения для команды `orr-marketing` в **Codex** и **DSH**.  
Регион — Россия. Направления — Поиск, РСЯ и ретаргетинг Яндекс Директа, активация и реактивация зарегистрированных пользователей.

**Первый этап: подготовка и проверки без рекламных расходов. Активных кампаний, ставок и бюджетов никто не меняет.**

Утверждённый план: [ImplementationPlan.md](ImplementationPlan.md).  
Текущий статус и протокол приёмки: [STATUS.md](STATUS.md).  
Память команды: [MarketingMemory.md](MarketingMemory.md) (обновлять после каждой работы).

## Быстрый старт

### Codex

Навык `$orr-marketing` и проектные роли из `.codex/agents/`. В запросе к Codex явно перечислите нужных специалистов, например:

> `$orr-marketing` Подключи `market-research` и `marketing-analyst`: проверь спрос и сверь цели Метрики за ноябрь–декабрь 2026, запиши результат в общую карточку задачи. Ничего не запускай и не меняй бюджет.

Основная сессия выполняет роль `marketing-lead` (капитан). Профильные роли — `market-research`, `direct-specialist`, `marketing-analyst`, `b2b-marketer`, `lifecycle-marketer`, `creative`, `marketing-auditor`.

**Codex CLI** установлен внутри приложения ChatGPT для Windows (`OpenAI.Codex`, `resources\codex.exe`, проверено v0.179.0-alpha.5.1; вход — ChatGPT). Для запуска из консоли создана устойчивая обёртка `C:\Users\pro\.local\bin\codex.cmd` (+ `codex-locate.ps1`), которая находит актуальную версию пакета `OpenAI.Codex`; `codex --version`, `codex mcp get orr_marketing` (enabled) и `codex exec` проверены вживую. Проектные навыки и роли загружаются из репозитория. Лишние глобальные ECC-навыки убраны в архив `%LOCALAPPDATA%\Rawrter\Marketing\backups\skills-trim-2026-12-21\` (325 из `~/.codex/skills`, 328 из `~/.dsh/skills`; исходник `C:\Users\pro\ECC\skills` сохранён, манифест — `skills-trim-manifest.json`); предупреждение о бюджете навыков больше не появляется. Автокомментарии в расписании по умолчанию выключены.

### DSH

Выберите профиль `orr-marketing` (8 участников: капитан и семь специалистов) или попросите капитана вести задачу через `/agent-teams --profile orr-marketing`. Для реактивации передайте, например, такую задачу:

```text
/agent-teams-orr-marketing Подключи lifecycle-marketer и marketing-analyst. Подготовь пилот по возврату зарегистрированных пользователей Rawrter: сегменты по обезличенным данным, черновик сообщения и критерий успеха. Запиши результат в общую карточку.
```

### Общая карточка задачи

Обе среды работают с одной локальной базой состояния вне Git:

```
%LOCALAPPDATA%\Rawrter\Marketing\
  workflow.sqlite3      задачи, журнал, запуски, статусы доставки
  approvals.sqlite3     запросы на изменение и одноразовые согласования
  reports\<YYYY-MM-DD>\<job>.json
  aggregates\aggregate.json   опубликованный обезличенный агрегат Rawrter
  drafts\               локальные черновики кампаний
  credentials\*.dpapi   секреты, зашифрованные DPAPI только для текущего пользователя
  backups\              копии конфигураций и книги Google Таблицы
  samples\              учебные данные
```

Карточка задачи содержит: цель, владельца, этап, версию, артефакты, принятые решения, ожидаемое решение и следующий шаг. Продолжать занятую задачу может только текущий владелец; другая среда получает доступ через передачу (`task-transfer`) с проверкой версии. Одновременная правка одного черновика двумя средами запрещена — версия и владелец в SQLite не дадут перезаписать чужое изменение.

Примеры CLI (то же доступно как MCP-инструменты `marketing_task_*`, `marketing_journal_*`):

```powershell
$tools = "C:\Program\OpenRussiaRouter\marketing\tools"
$py = "$env:LOCALAPPDATA\Rawrter\Marketing\venv\Scripts\python.exe"
& $py "$tools\workflow.py" task-create --title "Спрос на API" --goal "Собрать спрос по России" --owner codex --expected-decision "Выбрать кластеры"
& $py "$tools\workflow.py" task-transfer --id 1 --version 1 --from codex --to dsh --note "Продолжить анализ"
& $py "$tools\workflow.py" journal-list --limit 10
```

## Роли

| Роль | Ответственность |
| --- | --- |
| `marketing-lead` (капитан) | уточняет задачу, назначает исполнителей, ведёт карточку, собирает вывод и выносит изменения на согласование |
| `market-research` | спрос, аудитории, конкуренты, источники; отделяет факты от гипотез |
| `direct-specialist` | семантика, Поиск, РСЯ, ретаргетинг; локальные черновики и запросы на изменение |
| `marketing-analyst` | Метрика, биллинг, закупки, атрибуция, конверсия страниц |
| `b2b-marketer` | путь корпоративного клиента, условия API, заявки/счёта/оплаты |
| `lifecycle-marketer` | активация и возврат зарегистрированных пользователей, сегменты по обезличенным данным, черновики сообщений и измерение пилота |
| `creative` | тексты, баннеры, варианты страниц; помечает утверждения, требующие подтверждения |
| `marketing-auditor` | независимая проверка цифр, источников, лимитов и прав; не запускает рекламу |

Исходные инструкции ролей — `AgenTeams/marketing/*.md`. Профиль DSH — `AgenTeams/orr-marketing.profile.yml`. Роли Codex — `.codex/agents/*.toml`. Одинаковые обязанности действуют в обеих средах.

## Навыки

- Проектные: `orr-marketing`, `orr-wordstat`, `orr-direct`, `orr-metrika`, `orr-economics`, `orr-b2b`, `orr-lifecycle`, `orr-creative`, `orr-marketing-review` — в `.agents/skills/`.
- Внешние (закреплены коммитом и лицензией MIT): `analytics`, `attribution`, `conversion-tracking`, `ad-creative`, `copywriting`, `cro` — см. [playbooks/upstream-skills.md](playbooks/upstream-skills.md) и `marketing/tools/vendor/marketingskills.lock.json`.
- Уже доступные в DSH исследования: `market-research`, `competitive-platform-analysis`.

Методики — в `marketing/playbooks/`, формы отчётов — в `marketing/templates/`.

## Инструменты и доступы

MCP-сервер `orr-marketing` (stdio, `marketing/tools/server.py`) зарегистрирован в Codex (`.codex/config.toml`, сервер `orr_marketing`) и DSH (`mcp-orr-marketing`). Исходный широкий `yandex-ads-mcp` в DSH отключён и не возвращается.

Только чтение:

| Инструмент | Что делает |
| --- | --- |
| `direct_campaigns` | список кампаний закреплённого кабинета `denduka` (поля Id, Name, State, Status, Type) |
| `metrika_goals` | цели счётчика 111582266 |
| `metrika_visits(start, end)` | визиты/посетители, признак выборки и доля |
| `sheet_expenses` / `sheet_monthly` / `sheet_summary` | фиксированные финансовые диапазоны Google Таблицы |
| `wordstat_top(phrase)` | Вордстат по России: платно 20 ₽ за запрос; лимит **500 ₽/мес собственных денег**, сначала расходуется грант 4000 ₽ до 19.02.2027 |
| `rawrter_analytics` | опубликованный обезличенный агрегат Rawrter |
| `marketing_source_status` | какие ключи источников настроены и последняя проверка (без значений) |

Локальные операции без выхода в Директ: `marketing_draft_validate`, `marketing_draft_save`, `marketing_draft_list`, `marketing_change_propose`, `marketing_change_get`, `marketing_task_*`, `marketing_journal_*`, `marketing_report_read`, `marketing_delivery_list`.

### Бюджет Wordstat

Правило владельца (2026-12-21): **не более 500 ₽ собственных (реальных) денег в календарный месяц** (МСК); стартовый грант **4 000 ₽** можно расходовать до **19.02.2027**, сначала расходуется грант. Один вызов `topRequests` = **20 ₽**. Предохранитель — `marketing/tools/wordstat_budget.py` (SQLite `wordstat_budget.sqlite3`): резервирует стоимость до запроса и отказывает при превышении лимита. Параметры — в `%LOCALAPPDATA%\Rawrter\Marketing\settings.json` (`wordstat.monthly_real_money_limit_rub`, `wordstat.grant.*`); `wordstat_api_enabled: true`. Остаток — в `marketing_source_status.wordstat_budget`; сверять с Yandex Cloud Billing (локальный учёт считает только Wordstat, другие сервисы тоже могут тратить грант). Плановые health-проверки Wordstat не вызывают. Для массовых данных — бесплатный импорт выгрузки.

Чего в адаптере принципиально нет: записи в Директ, произвольного URL/SQL, выбора кабинета, токенов в ответах, HTTP-клиента для модели, инструмента согласования или применения изменений.

### Секреты

Секреты в репозиторий не попадают. Они лежат в `%LOCALAPPDATA%\Rawrter\Marketing\credentials\*.dpapi` и расшифровываются только процессом-лаунчером под текущим пользователем Windows. Посмотреть/добавить секрет:

```powershell
# значение берётся из переменной окружения, не печатается
$env:YD_OAUTH_TOKEN = "<значение>"
pwsh -NoProfile -File marketing\tools\store_credential.ps1 -Name YD_OAUTH_TOKEN -FromEnv
Remove-Item Env:YD_OAUTH_TOKEN
```

Имя разрешено только вида `^[A-Z][A-Z0-9_]{2,63}$`; файл получает ACL только для текущего пользователя.

| Имя | Назначение | Статус на 2026-12-21 |
| --- | --- | --- |
| `YD_OAUTH_TOKEN` | Директ (чтение) и как общий для Метрики | сохранён, чтение проверено |
| `YD_METRIKA_TOKEN` | отдельный токен Метрики | не нужен: используется общий |
| `ORR_GOOGLE_SHEETS_TOKEN` | чтение Google Sheets API | **пока нет** — решение владельца 2026-12-21 (задача 2) |
| `ORR_WORDSTAT_KEY`, `ORR_WORDSTAT_FOLDER` | платный Wordstat API | **настроено**: сервисный аккаунт `orr-marketing-wordstat` (роль `search-api.webSearch.user`), API-ключ и folderId в DPAPI; платёжный аккаунт активен, грант 4000 ₽ до 19.02.2027, лимит 500 ₽/мес собственных денег; тестовый запрос выполнен (20 ₽, 20 результатов). Задача 3 закрыта |
| `ORR_MARKETING_BOT_URL`, `ORR_MARKETING_BOT_INBOUND_TOKEN` | отправка сводок в служебный бот | **выкладка бота отложена** владельцем (задача 5); без отдельного поручения не выкатывать |
| `ORR_MARKETING_APPROVAL_KEY` | подпись одноразовых согласований; в MCP-процесс не передаётся | создан локально |

## Что уже проверено

См. подробный протокол в [STATUS.md](STATUS.md). Кратко:

- Директ: чтение работает (3 кампании, из них 1 черновик DRAFT/OFF; активных показов нет). Старый черновик не используется.
- Метрика: чтение целей (33) и визитов работает; счётчик 111582266, часовой пояс Москва.
- Google Таблица: структура добавлена в редакторской сессии владельца, исходные листы и формулы сохранены, сняты резервные копии (xlsx и копия в Drive). Формулы новых листов проверены в Google (русский разделитель аргументов `;`, на листе «Сводка» пустой месяц показывает «нет данных за месяц»). Генератор структуры — `marketing/tools/sheet_structure.py`. Чтение через API ждёт токен.
- Wordstat: API включён; платёжный аккаунт активен, грант 4000 ₽ до 19.02.2027, месячный лимит 500 ₽ собственных денег. Тестовый `topRequests` по «api» (регион 225) успешен: 20 результатов, 20 ₽ из гранта (локальный учёт: грант использован на 20/4000 ₽, реальных денег 0). Импорт выгрузки проверен на тестовых CSV/TSV/XLSX.
- Локальная сборка баннера (fallback, если генератор изображений недоступен): `marketing/tools/banner.py` + редактируемый SVG-шаблон `marketing/templates/banner.svg` (1200×628, без сети); проверено `tests/test_banner.py`. В DSH генератор изображений не предоставлен; в Codex отдельный инструмент генерации не проверялся — fallback работает в обеих средах через Python.
- Rawrter-аналитика: агрегатор и тесты готовы; реальная выгрузка ещё не подключена, поэтому `rawrter_analytics` честно отвечает «aggregate is not published».
- Расписание: задание Windows «ORR Marketing Daily Health» установлено на 10:00 локального времени (= 09:00 МСК, ПК в Europe/Saratov); ручной запуск задания сформировал отчёт за 2026-12-21 и пометил пропущенные дни как период без контроля.

## Как устроен отчёт и расписание

`marketing/tools/workflow.py` — единый процесс: техническая проверка источников, один результат на задание и период, статусы доставки. `marketing/tools/schedule.py` запускает дневную проверку и регистрирует задание Планировщика Windows.

- Первый этап: по расписанию идёт только `health` (техническая проверка источников).
- Расходные проверки и рекомендации выключены до запуска кампаний и согласования лимитов: `ORR_MARKETING_EXPENSE_CHECKS_ENABLED` по умолчанию `0`.
- Каждый запуск пишет `reports\<дата>\health.json`. Повторный запуск за тот же период не создаёт второй отчёт (SQLite `runs`).
- После включения ПК пропущенные дни в пределах `ORR_MARKETING_BACKFILL_DAYS` (по умолчанию 14) получают отметку `late: true` и перечисляются в поле `backfill.missing_days`. Их показатели не равны нулю.
- Автоматический комментарий `codex exec` включается `ORR_MARKETING_CODEX_COMMENT=1`. Если CLI/модель недоступны, отчёт сохраняется с `comment.status = skipped` и причиной. Сейчас CLI работает (вход ChatGPT) и `comment.codex_comment` проверен вживую, но флаг **выключен** — автокомментарии не расходуют лимит ChatGPT без отдельного решения.
- Отправка в бот включается только при `ORR_MARKETING_SEND_ENABLED=1` и наличии URL/токена. Событие `marketing_report`: `{id, type, occurredAt, payload:{reportType, period, summary, severity}}`. Статус отправки хранится локально: `pending → sent | failed | unknown`. При `unknown` повтор не делается до ручной сверки (`reconcile-send`). Токен Telegram-бота на ПК не хранится.

Установка/снятие задания:

```powershell
pwsh -NoProfile -File marketing\tools\launch.ps1 -Mode schedule install-task
pwsh -NoProfile -File marketing\tools\launch.ps1 -Mode schedule task-status
pwsh -NoProfile -File marketing\tools\launch.ps1 -Mode schedule uninstall-task
```

## Согласование изменений

1. Агент создаёт локальный запрос `marketing_change_propose` (объект, действие, старые/новые параметры, лимит, срок). Это не меняет кабинет.
2. Владелец отдельно запускает `marketing\tools\approve.ps1 show --id <chg>` и затем `approve.ps1 approve --id <chg> --version <hash>`. CLI показывает кабинет, объект, действие, старые и новые параметры, лимит и срок и требует ввести `APPROVE <id>`.
3. Разрешение одноразовое, привязано к хешу версии и хранится вне модели. Изменение параметров (`revise`) отменяет прежнее разрешение.
4. На первом этапе **выполнение в рабочем Директе запрещено кодом**. Тестовый транспорт используется только в тестах; применение проверяет, что нет `confirm=true` без токена, чужого кабинета, пустого id, подмены параметров и повтора.
5. При неопределённом ответе статус `uncertain`: сначала сверка состояния (`reconcile`), только потом новая попытка.

## Обновление окружения

- Конфигурации клиентов: `python marketing\tools\install.py` (идемпотентно, делает резервные копии в `backups/`). Профиль `orr-team` защищён проверкой.
- Зависимости Python: `pwsh -NoProfile -File marketing\tools\bootstrap.ps1` (отдельный venv в состоянии, глобальный Python не меняется).
- Версии и состав: `pwsh -NoProfile -File marketing\tools\launch.ps1 -Mode versions`.
- Навыки: обновление только с фиксацией полного SHA в `marketing/tools/vendor/marketingskills.lock.json`.

### Откат

- Выключить расписание: `launch.ps1 -Mode schedule uninstall-task`.
- Откат конфигураций и навыков: вернуть файлы из `backups/` (`codex.config.toml*`, `dsh.cordis.patch.yml*`); убранные глобальные навыки лежат в `backups\skills-trim-2026-12-21\` (`codex-skills`, `dsh-skills`, манифест `skills-trim-manifest.json`) — переместить нужные папки/ junctions обратно в `%USERPROFILE%\.codex\skills` / `%USERPROFILE%\.dsh\skills`; либо удалить только запись `mcp-orr-marketing` и профиль `orr-marketing` из DSH/Codex.
- Google Таблица: восстановление из `backup/google-sheet-2026-12-21.xlsx` и копии в Google Drive «ORR таблица — копия до маркетинга 2026-12-21»; новые листы можно удалить, исходные не менялись.
- История отчётов и журнал остаются в `%LOCALAPPDATA%\Rawrter\Marketing` и не удаляются при откате.

## Что осталось на стороне владельца

Задачи в общем журнале: №2 (Google Sheets токен), №3 (Wordstat API — **выполнена**: подключён с лимитом 500 ₽/мес и грантом 4000 ₽ до 19.02.2027), №4 (Rawrter-аналитика), №5 (выкладка бота — **отложена**, не выкатывать без поручения), №6 (отдельная учётная запись Windows).

1. **Google Sheets API** — сейчас токен не выдаётся (решение владельца 2026-12-21). Когда будет готово: выдать токен только на чтение книги `13SKNgGLNRFUh49GpXY8tIqnImAmug4kgghkb0P2y5ng` (OAuth или сервис-аккаунт с доступом читателя) и сохранить как `ORR_GOOGLE_SHEETS_TOKEN`. Без него API-чтение не подтверждено.
2. **Rawrter-аналитика** — подключить доверенную выгрузку `rawrter.marketing.export.v1` (сырые данные не покидают доверенную среду) и опубликовать агрегат; источник/владелец доступа уточняется.
3. **Бот** — выкладка обновлённого `tg_bot` на сервер **отложена** владельцем. После отдельного поручения: выложить, задать `ORR_MARKETING_BOT_URL`/`ORR_MARKETING_BOT_INBOUND_TOKEN` в DPAPI (не токен бота), контрольная отправка, затем `ORR_MARKETING_SEND_ENABLED=1`.
4. **Фоновая учётная запись Windows** — создать отдельную учётную запись с доступом только к необходимым ресурсам и перенести задание «ORR Marketing Daily Health». Сейчас задание работает под текущим пользователем; нужны права администратора.

**Wordstat:** действует правило 500 ₽/мес собственных денег + грант 4000 ₽ до 19.02.2027; остаток смотреть в `marketing_source_status.wordstat_budget` и сверять с Billing; лимит/грант без владельца не менять.
