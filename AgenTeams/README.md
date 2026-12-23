# orr-team в DSH AgentTeams

| Роль | Ответственность |
| --- | --- |
| [`omniroute-sync`](omniroute-sync.md) | Синхронизация релизной ветки форка с апстримом, проверка и публикация коммита |
| [`omniroute-deploy`](omniroute-deploy.md) | Локальная сборка из заданного SHA, выкладка OmniRoute на ноду и проверка или откат |
| [`omniroute-node`](omniroute-node.md) | Комбо, маршруты к поставщикам, reasoning и проверка доступности моделей на нодах |
| [`orr-site`](orr-site.md) | Каталог сайта, карточки, справочные цены OpenRouter, согласованные цены продажи, флагманы и проверка публичного API |
| [`orr-site-deploy`](orr-site-deploy.md) | Выкладка сайта OpenRussiaRouter по запросу владельца и проверка публичной работы |
| [`orr-site-dev`](orr-site-dev.md) | Разработка сайта и связанных сервисов в репозитории OpenRussiaRouter |
| [`orr-qa`](orr-qa.md) | Независимая приёмка, регрессионные тесты и локальные исправления в пределах доработки |
| [`orr-docs`](orr-docs.md) | Обновление действующей внутренней документации по проверенному коду |
| [`orr-tg-bot-dev`](orr-tg-bot-dev.md) | Разработка служебного бота оповещений и ежедневных сводок Rawrter |
| [`orr-telegram`](orr-telegram.md) | Черновики новостей для Telegram-канала Rawrter и публикация после утверждения владельцем |

[Капитан](captain.md) — текущая сессия DSH. Сайт OpenRussiaRouter находится в этом репозитории, ноды работают на OmniRoute. При добавлении модели капитан сначала получает проверенное комбо с ноды, затем поручает настройку сайта. Для выкладки нового образа он передаёт опубликованные `release_ref` и `commit_sha`.

Все роли профиля `orr-team` закреплены за провайдером `deepseek-official` (Rawrter, `https://api.rawrter.com/v1`), моделью `deepseek-v4.1-flash` и `reasoning_effort: high`. Маршрут задан у каждой роли в [orr-team.profile.yml](orr-team.profile.yml) и в записи профиля активного DSH, поэтому новые агенты и новые запуски команды получают его автоматически.

Задача разработки сайта идёт по цепочке `orr-site-dev → orr-qa → orr-docs`. AgentTeams передаёт результаты между зависимыми задачами. Редактор обновляет действующие разделы по итоговой версии, которую принял тестировщик.

Разработчик загружает [`orr-dotnet-development`](../.agents/skills/orr-dotnet-development/SKILL.md), тестировщик — [`orr-dotnet-testing`](../.agents/skills/orr-dotnet-testing/SKILL.md). Навыки лежат в `.agents/skills/` и входят в каталог DSH при работе из этого репозитория.

## Запуск

Запускай `orr-team` из корня текущего репозитория OpenRussiaRouter, открытого как рабочая папка DSH. Отправь одно из поручений и проверь план AgentTeams перед запуском.

Короткая команда `/agent-teams-orr-team <задача>` выбирает тот же профиль, что `/agent-teams --profile orr-team <задача>`. DSH регистрирует её при загрузке плагина AgentTeams.

```text
/agent-teams --profile orr-team Проверь отставание текущей релизной ветки форка OmniRoute от апстрима
/agent-teams --profile orr-team Синхронизируй форк OmniRoute с последним стабильным релизом апстрима
/agent-teams --profile orr-team Выложи OmniRoute из коммита <полный SHA> ветки <release/vX.Y.Z>
/agent-teams --profile orr-team Синхронизируй форк OmniRoute с последним стабильным релизом и выложи проверенный коммит
/agent-teams --profile orr-team Подготовь комбо для <модель> на OmniRoute и карточку на сайте. Принеси цены OpenRouter на согласование нашей цены
/agent-teams --profile orr-team Проверь доступность всех моделей на сайте и их маршрутов на нодах OmniRoute
/agent-teams --profile orr-team Доработай <функцию сайта>, проверь её и обнови внутреннюю документацию
/agent-teams --profile orr-team Выложи сайт OpenRussiaRouter по CLAUDE.md и проверь его работу после выкладки
/agent-teams --profile orr-team Подготовь черновик поста для Telegram-канала Rawrter о <новость или изменение>
/agent-teams --profile orr-team Доработай <уведомление или ежедневную сводку> служебного Telegram-бота Rawrter
```

Если для сайта или ноды нужен ещё не выданный доступ, агент запрашивает его у капитана. Владелец выдаёт доступ капитану вне DSH, а капитан сообщает агенту способ подключения, например готовую браузерную сессию или SSH-алиас `omniroute-deploy` для выкладки.

Для Telegram капитан показывает точную версию поста, а затем получает от владельца согласие на неё и время выхода. Публикация назначается отдельной задачей после согласования. Доступ выдаёт владелец, реквизиты передаются вне DSH.

Разовые скрипты и временные рабочие файлы команды хранятся в `./temp/` текущего репозитория. Папка исключена из Git.

После отправки `Отчёт:` капитану и окончания хода DSH запускает штатное сжатие контекста отправителя. Результат задачи, SHA, проверки и блокеры сохраняются в отчёте AgentTeams для передачи работы. [Сжатие контекста в DSH](https://github.com/deepseek-ai/deepseek-harness/blob/master/packages/compaction/compaction/README.md)

## Подключение профиля на другой машине

Включи плагин `@nanmicoder/dsh-agent-teams`. Вставь содержимое [orr-team.profile.yml](orr-team.profile.yml) в секцию `config.profiles` существующей записи `id: agent-teams` файла `cordis.patch.yml` активного профиля DSH. В той же записи задай `config.maxMembers` не меньше `10`. Для Desktop на Windows файл обычно находится в `%USERPROFILE%\.dsh\profiles\desktop`. При изменении YAML обнови эту запись. Каждая роль читает своё описание из текущего репозитория. [Документация AgentTeams](https://github.com/NanmiCoder/dsh-agent-teams/blob/main/docs/usage.md)

В тот же `cordis.patch.yml` добавь запись обработчика. В поле `name` подставь `file:` URL файла [AgenTeams/compact-after-report.mjs](compact-after-report.mjs) из своего клона. Перезапусти DSH, чтобы загрузить профиль и обработчик. Обработчик срабатывает на любой отчёт участника команды капитану, начинающийся с «Отчёт:», и не объявляет `inject`: сервис сжатия ищется при срабатывании через `agent.ctx.get('compaction')`, `ctx.get('compaction')` и для изолированного preset — через `ctx.get('agentPresets').serviceFor(agent, 'compaction')`. Так он остается активным, а не висит в `pending`. Запись в профиле сохраняется для следующих запусков команды.

```yaml
- insert:
    - id: orr-team-compact-after-report
      name: <file URL обработчика в твоём клоне OpenRussiaRouter>
```

## Профиль `orr-marketing`

В профиле [orr-marketing](orr-marketing.profile.yml) есть капитан и семь специалистов (`market-research`, `direct-specialist`, `marketing-analyst`, `b2b-marketer`, `lifecycle-marketer`, `creative`, `marketing-auditor`). Исходные инструкции ролей находятся в [marketing/](marketing/), команды и ограничения — в [marketing/README.md](../marketing/README.md), методики — в [marketing/playbooks/](../marketing/playbooks/). DSH проверяет лимит участников отдельно для каждого профиля.

Первый этап — только чтение и подготовка без рекламных расходов: рабочий Директ доступен адаптеру лишь для чтения, изменения согласует владелец через `marketing/tools/approve.ps1`. Общее состояние Codex и DSH — в `%LOCALAPPDATA%\Rawrter\Marketing` (вне Git). Пример запуска:

```text
/agent-teams-orr-marketing Проверь подключения маркетинга без расходов и запиши результат в общую карточку
```

В Codex вход — навык `$orr-marketing`; роли зарегистрированы в `.codex/agents/*.toml`. Подробности и статус приёмки: [marketing/STATUS.md](../marketing/STATUS.md).
