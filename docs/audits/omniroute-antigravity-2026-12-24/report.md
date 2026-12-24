# OmniRoute — полный сбор данных по инциденту 23–24.12.2026

**Срез данных:** 2026-12-24 10:11:58–10:15:22 UTC (13:11–13:15 по Саратову).  
**Узел:** `31.76.49.2` / `1798389.xorek.cloud`.  
**Репозиторий:** `/opt/omniroute/repo`, commit `a593d7c0c6891a16b96d620907cdca8c2a698bd6`.  
**Контейнер:** `omniroute`, образ `cheaperinference/omniroute:latest`, image id `sha256:947f8419b31a5028b1f25201bcc05914f4a14b320deb496087cb144d62b2df6b`, запущен 2026-12-19 15:58:42 UTC, healthy.

Сбор выполнен только чтением. Конфигурация OmniRoute в ходе сбора не изменялась.

## 1. Состав собранных данных

Полная санитизированная выгрузка (`exports/`, 30 файлов, ~34 МБ) в публичный репозиторий не включена: в ней есть email-адреса, имена API-ключей и пользовательские фрагменты. Она лежит на рабочей машине в `temp/omniroute-audit-20261224/exports/`. В репозитории оставлены только этот отчёт и README; ниже перечислено, что находится в полной выгрузке. Полный перечень и SHA-256 — в `exports/manifest.json`, исходные счётчики — в `exports/export_summary.json`, схема БД — в `exports/schema.sql`.

Основные файлы:

| Файл | Что внутри |
|---|---|
| `exports/call_logs.csv` | Все 9 142 строки `call_logs`: дата, статус, модель, комбо, провайдер, connection id, API-key id/name, длительность, токены, ошибки, путь к артефакту, стоимость. 2026-12-17 10:43:06 → 2026-12-24 10:15:22 UTC. |
| `exports/proxy_logs.csv` | Все 8 976 строк прокси-логов: статус, upstream status, proxy name, egress IP, connection id, ошибка, задержки. |
| `exports/audit_log.csv` | Все 1 143 строки `audit_log`. Значения `details`/`metadata` распарсены и очищены от секретов. |
| `exports/connections.json` | 7 соединений без OAuth-токенов и API-ключей; `provider_specific_data` сохранены. |
| `exports/combos.json` | Все 10 комбо в состоянии на срез. |
| `exports/combos-before-20261223.json` | Состояние комбо до исправления 23.12. |
| `exports/incident_antigravity_call_logs.csv` | 950 строк по Antigravity/Gemini-комбо (подмножество `call_logs`). |
| `exports/incident_antigravity_proxy_logs.csv` | 760 строк прокси-логов Antigravity. |
| `exports/incident_antigravity_audit_log.csv` | 14 событий аудита, связанных с Antigravity/Gemini/комбо. |
| `exports/incident_antigravity_quota_snapshots.csv` | 10 394 снапшота квот обоих Antigravity-соединений. |
| `exports/quota_snapshots.csv` | Все 12 761 снапшот квот в БД. |
| `exports/usage_history.csv` | 16 069 строк истории использования. |
| `exports/request_cost_ledger.csv` | 6 871 строка расхода. |
| `exports/session_model_history.csv` | 1 552 строки истории моделей сессий. |
| `exports/api_keys.csv` | 865 API-ключей без `key`/`key_hash`. |
| `exports/key_value_keys.csv` | 2 314 имён настроек с длиной и SHA-256 значения, без значений. |
| `exports/selected_settings.json` | Безопасные выбранные настройки: `lkgp`, `providerLimitsCache`, `discoveryState`, `proxyConfig`, `requireLogin`, `setupComplete`, `quotaVisibility`, `cliCompatProviders`, `cliproxyapi_fallback_enabled`, лимиты. |
| `exports/proxy_registry.csv`, `exports/proxy_assignments.csv` | Прокси-пул без логинов/паролей и привязки прокси. |
| `exports/jobs.csv`, `exports/job_runs.csv` | 4 задания и 48 251 запуск заданий. |
| `exports/table_counts.csv` | Счётчики всех таблиц БД. |

Полный сырой архив лежит **на сервере**, в `/root/omniroute-full-audit-20261224T1010Z/` (права 700, файлы 600):

| Файл | Размер | Содержимое |
|---|---:|---|
| `storage.sqlite` | 111 МБ | Консистентный backup всей БД: OAuth-токены, хеши ключей, пароль, все таблицы. |
| `call_logs.tar.gz` | 227 МБ | 8 321 исходный JSON-артефакт запросов/ответов из `data/call_logs` (832 МБ распакованных). |
| `app_logs.tar.gz` | 3,1 МБ | `data/logs` (41 МБ распакованных). |
| `docker-omniroute.log.gz` | 2,3 МБ | Лог контейнера на момент сбора (19,5 МБ распакованных). |
| `combos-before-20261223.json` | 8,1 КБ | Комбо до исправления. |
| `capture-info.txt`, `SHA256SUMS`, `env-names.txt` | — | Метаданные, контрольные суммы, имена env без значений. |

Сырой архив содержит **секреты и полные тексты запросов/ответов**, поэтому он намеренно не копировался в локальный каталог и не включён в этот отчёт. Копировать его можно только в защищённое место, например:

```text
scp -r root@31.76.49.2:/root/omniroute-full-audit-20261224T1010Z D:\secure\omniroute-raw
```

В локальной выгрузке удалены: OAuth access/refresh/id токены соединений, API-ключи и их хеши, пароль и хеш пароля дашборда, логины/пароли прокси, сырые тела запросов/ответов. Проверка по маскам Google API key, `sk-*`, JWT, Bearer, bcrypt и OAuth-токенов не нашла совпадений в локальных файлах.

## 2. Текущее состояние (10:15 UTC 24.12.2026)

### Соединения

| ID (8) | Провайдер | Тип | Активно | Статус | Важное |
|---|---|---|---|---:|---|
| `0c6683cf` | antigravity | oauth | 0 | `banned` | 403 ToS, 23.12 18:29:51 UTC, `error_code=403.0`; `max_concurrent=2` |
| `2ce1deb6` | antigravity | oauth | 1 | `active` | создан 20.12 20:11:30; `max_concurrent=null`; последняя проверка 24.12 10:04:57 — 200 |
| `f83f56c5` | codex | oauth | 1 | `active` | — |
| `7ba588c2` | command-code | apikey | 1 | `active` | — |
| `f6934940` | minimax | apikey | 1 | `active` | — |
| `4ad614de` | minimax-code | oauth | 1 | `active` | connection-test отвечает 401 «Provider test not supported» (не бан) |
| `1a088862` | opencode-go | apikey | 1 | `active` | — |

Оба Antigravity-соединения имеют `proxy_enabled=1`, `per_key_proxy_enabled=1`, `clientProfile="ide"`, `oauthClient="builtin"`, `projectId="aicode-consumers"`, `tier="g1-pro-tier"`, `subscriptionTier="Google AI Pro"`, `plan="Pro"`, `hasArgon=false`, `excludedModels=["*argon*"]`.

### Комбо

| Комбо | Таргеты по порядку | Примечание |
|---|---|---|
| `gemini-4-neon` | `2ce1deb6` (активный) → `0c6683cf` (banned) | изменено 23.12 18:56:59 |
| `gemini-4-carbon` | `2ce1deb6` → `0c6683cf` | изменено 23.12 18:56:59 |
| `gemini-4-hydrogen` | `2ce1deb6` → `0c6683cf` | изменено 23.12 18:56:59 |
| `gemini-helium` | `2ce1deb6` → `0c6683cf` | изменено 23.12 18:56:59 |
| `gemini-4-argon` | `0c6683cf` (banned) | не исправлялось: активный аккаунт исключает `*argon*`; модель отключена на сайте |
| `deepseek-v4-flash`, `deepseek-v4-pro`, `deepseek-v4.1-flash` | по два своих таргета | не затронуты |
| `gpt-5.6-luna`, `gpt-5.6-terra` | по одному `f83f56c5` | активны, но без резерва |

### Остаточный дефект конфигурации

В `lkgp` всё ещё лежат указатели на забаненное `0c6683cf`:

- `gemini-4-carbon` (два ключа: по combo id и по старому step id);
- `gemini-4-hydrogen` (два ключа);
- `gemini-helium` (два ключа).

Для `gemini-4-neon` таких ключей уже нет. При реальном запросе persisted-cooldown gate должен очистить LKGP при первом пропуске старого таргета, но на момент среза эти записи ещё не удалены. Это не причина бана, а остаточный риск: до первой очистки часть логики может тянуть запрос к забаненному соединению и делать лишний skip.

### Задания и наблюдаемость

В `jobs` четыре задания:

- `budget_reset` — каждые 10 минут, включено;
- `token_health_check` — каждые 60 секунд, включено (именно оно делает hourly connection-test по соединениям);
- `log_export` — каждый час, включено;
- `warmup` — cron 07:00, выключено.

Автоматического мониторинга/алерта по здоровью комбо, бану соединения или всплеску 403/503 в заданиях нет. `config_audit_log` пуст; в `audit_log` нет записи о 403/бане 23.12 — событие видно только в `call_logs` и `provider_connections`.

## 3. Хронология

| Время (UTC) | Событие |
|---|---|
| 10.12 09:40:56 | Создано соединение `0c6683cf` (Antigravity OAuth). Прокси `ID-HTTP` (`74.0.19.9`) добавлен в 09:40:15. |
| 17–18.12 | Первые запросы через `0c6683cf`: 13 и 26, все 200. Малый объём. |
| 19.12 16:01:54 | Созданы комбо `gemini-4-neon`, `gemini-4-carbon`, `gemini-4-hydrogen` — по одному таргету `0c6683cf`. |
| 20.12 10:39:06 | В пул добавлен прокси `pxs0000243` (`149.18.109.55`). |
| 20.12 11:13:11 | `pxs0000243` назначен соединению `0c6683cf` и провайдеру `antigravity`; первые запросы через него — 11:13:28–11:13:44. `ID-HTTP` больше не используется. |
| 20.12 12:00 | Создано комбо `gemini-helium` (один таргет `0c6683cf`). |
| 20.12 20:11:30 | Создано второе Antigravity-соединение `2ce1deb6`; в 20:11:40 ему включён `perKeyProxyEnabled`. В 20:11:33 система отметила stale-ссылки только для `gemini-4-argon`. |
| 20.12 20:15:10 | Первый запрос второго аккаунта; он сразу пошёл через тот же `pxs0000243` (`149.18.109.55`). Ни в одно Gemini-комбо второй аккаунт не добавлен. |
| 20.12 | Пик тестовой нагрузки: `0c6683cf` — 250 вызовов (244×200, 6×429), 30 791 164 input-токенов; `2ce1deb6` — 107 вызовов (96×200), 24 341 948 input-токенов. 429 — это квоты, не бан. |
| 21.12 00:10:52 | Снапшот окна `claude_gpt_session` у `0c6683cf` с `remaining_percentage=0`, `raw_data={"fractionReported":false}`. Это заглушка, не подтверждённое исчерпание. |
| 23.12 17:00–18:30 | Резкий рост трафика `0c6683cf`: 108 вызовов за день, 105×200, 11 952 437 input-токенов. |
| 23.12 18:20:39 | Первый `503` на `gemini-4-neon`: `Skipping antigravity/gemini-4-neon-medium — connection 0c6683cf… is at max concurrency cap (2)`. До бана — 132 ответа 503. |
| 23.12 ~18:27:32 | Старт последнего тяжёлого запроса (по длительности 129 454 мс). |
| 23.12 18:29:42.075 | Успешное завершение: `gemini-4-neon-medium`, 175 710 input, 17 999 output, 168 708 cache-read, 129 454 мс. |
| 23.12 18:29:47.964 / 18:29:50.147 / 18:29:51.078 / 18:29:51.129 | Четыре `403` по `gemini-4-neon` (три с `connection_id=0c6683cf`, один combo-level). В 18:29:51.078 — явный текст: «This service has been disabled in this account for violation of Terms of Service. Please submit an appeal…». |
| 23.12 18:29:51.093 | `provider_connections`: `0c6683cf` переведён в `test_status=banned`, `is_active=0`, `error_code=403.0`. |
| 23.12 18:29:55–18:50:43 | Ещё 36 ответов `503` на `gemini-4-neon` уже из-за пропуска `status=banned`. В 18:30:09 зафиксирован ещё один `200` (вероятно, запрос уже был в полёте до бана). |
| 23.12 18:53:40–18:54:10 | В `gemini-4-neon`, `gemini-4-carbon`, `gemini-4-hydrogen`, `gemini-helium` добавлен таргет `2ce1deb6`. |
| 23.12 18:53:56–18:54:27 | Combo-test: все четыре активных таргета `2ce1deb6` прошли с `ok`; `0c6683cf` — ошибка бана. |
| 23.12 18:56:59 | Активный таргет `2ce1deb6` переставлен первым в четырёх Gemini-комбо. |
| 23.12 18:56 – 24.12 10:15 | Новых `403`/`503` по Gemini-комбо в `call_logs` нет. Активный Antigravity-таргет отвечает на hourly connection-test: 24.12 10:04:57 — 200. |

## 4. Запросы: цифры

Всего в `call_logs` 9 142 строки (включая connection-test, model-sync и combo-level отказы):

| Статус | Кол-во |
|---:|---:|
| 200 | 8 643 |
| 401 | 88 |
| 403 | 101 |
| 503 | 172 |
| 429 | 36 |
| 499 | 49 |
| 400 | 14 |
| 502 | 24 |
| 504 | 2 |
| 0 | 13 |

Пояснения:

- 101 ответ `403` — это в основном не ToS: 97 из них — `MODEL_NOT_IN_PLAN` у `command-code`, ещё 4 — инцидент `gemini-4-neon` (23.12 18:29:47–51).
- `503` распределены так: `gemini-4-neon` — 168, `gemini-4-argon` — 4; у остальных Gemini-комбо 503 нет.
- `gemini-4-neon` за день 23.12: 102×200, 168×503, 4×403. До бана (до 18:29:51) — 101×200, 132×503, 3×403; после — 1×200 (in-flight 18:30:09), 36×503, 1×403.
- `gemini-4-carbon`: 22×200, `gemini-4-hydrogen`: 16×200, `gemini-helium`: 9×200 — в дни инцидента ими не пользовались; они были точно так же привязаны к одному `0c6683cf`.
- `gemini-4-argon`: 4×503 (19–20.12), отдельная проблема (нет доступа к Argon).

### По соединениям Antigravity

| Соединение | Строк | 200 | 429 | 403/499/0 | Input-токены | Output-токены | Cache-read | Период |
|---|---:|---:|---:|---:|---:|---:|---:|---|
| `0c6683cf` (banned) | 569 | 560 | 6 | 3×403 | 42 755 725 | 421 346 | 39 282 621 | 17.12 11:03 → 23.12 18:30 |
| `2ce1deb6` (active) | 194 | 183 | 3 | 4×499, 4×0 | 24 342 424 | 94 619 | 22 984 321 | 20.12 20:11 → 24.12 10:04 |

По дням для `0c6683cf`:

| Дата | Вызовов | 200 | Input-токены | Output-токены |
|---|---:|---:|---:|---:|
| 17.12 | 13 | 13 | 0 | 0 |
| 18.12 | 26 | 26 | 0 | 0 |
| 19.12 | 120 | 120 | 11 660 | 2 831 |
| 20.12 | 250 | 244 | 30 791 164 | 191 633 |
| 21.12 | 24 | 24 | 0 | 0 |
| 22.12 | 28 | 28 | 464 | 36 |
| 23.12 | 108 | 105 | 11 952 437 | 226 846 |

По дням для `2ce1deb6`:

| Дата | Вызовов | 200 | Input-токены | Output-токены |
|---|---:|---:|---:|---:|
| 20.12 | 107 | 96 | 24 341 948 | 94 586 |
| 21.12 | 24 | 24 | 0 | 0 |
| 22.12 | 24 | 24 | 0 | 0 |
| 23.12 | 28 | 28 | 476 | 33 |
| 24.12 | 11 | 11 | 0 | 0 |

API-ключи (имена из `call_logs`):

- `0c6683cf`: `2` — 214, без имени — 196, `deepseek_4.1` — 65, `Internal self-loop` — 33, `test-key-01` — 31, `opencode` — 21, `live3-rawrter-20261221` — 4, `PC` — 4, `t20-verify-tmp` — 1.
- `2ce1deb6`: без имени — 87, `2` — 77, `deepseek_4.1` — 26, `opencode` — 4.

В БД 865 записей `api_keys`; в выгрузке они без секретов. Среди имён встречаются `opencode`, `loadtest-*`, числовые и тестовые — то есть это не обязательно 865 независимых внешних клиентов; часть ключей явно тестовые.

## 5. Прокси и сеть

- Прокси-пул: 9 записей в `proxy_registry`; фактически для Antigravity использовались два:
  - `ID-HTTP` — `74.0.19.9:7433`, создан 10.12 09:40:15; запросы `0c6683cf` через него: 19.12 10:20 → 20.12 11:13:11;
  - `pxs0000243` — `149.18.109.55:64240`, создан 20.12 10:39:06, привязан 20.12 11:13:11.
- По `ipinfo.io`: `74.0.19.9` — Amsterdam (AS43641), `149.18.109.55` — Hong Kong (AS4637 Telstra Global). Это внешние геоданные, не из БД OmniRoute.
- После 20.12 11:13 **оба** Antigravity-аккаунта выходят через один и тот же `149.18.109.55`. Второй аккаунт создан через 9 часов после переключения и сразу унаследовал этот прокси.
- В `proxy_logs`: 571 строка по `0c6683cf` (562 success, 9 error), 189 по `2ce1deb6` (182 success, 7 error). Ошибки Antigravity: 6×429 и 3×403 у первого, 3×429 и 4 «Request aborted» у второго.
- Среди 429 у первого: 20.12 19:06–19:48 — «Individual quota reached» / «5-hour third-party usage limit reached». Это квота, а не бан.
- У остальных провайдеров в логах основной egress — `31.76.49.2`; Antigravity — только через прокси.

## 6. Квоты и ложный след `claude_gpt_session 100%`

- Окно `claude_gpt_session` у `0c6683cf` в `quota_snapshots`: последний снапшот 21.12 00:10:52, `remaining_percentage=0`, `raw_data={"fractionReported":false}`, `next_reset_at=null`. У `2ce1deb6` аналогичные заглушки встречаются 21.12 и 24.12 07:54.
- В `providerLimitsCache` активного `2ce1deb6` (свежий кэш) `claude_gpt_session` показывает `remainingPercentage=100`, а Gemini-окна — 100%, `gemini_weekly` — ~77,4%, `claude_gpt_weekly` — ~52,1% (на момент среза).
- В текст ошибки `all targets were skipped by pre-dispatch filters (claude_gpt_session 100% …)` попадает именно нулевая заглушка из `quota_snapshots`, а не фактическое исчерпание. К Gemini-запросам окно `claude_gpt_session` не относится. Это дефект диагностики OmniRoute, а не причина 403.
- Настоящие 429-квоты были 20.12 и не привели к бану; на 23.12 до 403 квота не была причиной.

## 7. Оценка причины блокировки

В 403-ответе Google нет детализации: только HTTP 403, `providerStatus=PERMISSION_DENIED` и текст:

> [403]: Antigravity upstream error (403): This service has been disabled in this account for violation of Terms of Service. Please submit an appeal to continue using this product.

Формального «маркера» в ответе нет. Однако политика Google описана в [Antigravity FAQ](https://antigravity.google/docs/faq/#can-i-use-third-party-software-such-as-claude-code-openclaw-or-opencode-with-my-antigravity-account):

> Under our Terms of Service, you may not use Antigravity entitlements or credentials (such as OAuth tokens) directly inside third-party software, tools, or services outside the official Antigravity runtime. You also may not modify or bypass the Antigravity runtime, repurpose the Antigravity harness as a raw model proxy for an external agent loop or inference backend, or share, pool, or resell individual entitlements across multiple users.

По данным узла OmniRoute как раз использует OAuth-токен Antigravity в стороннем HTTP-роутере (`antigravity` executor), с прокси и несколькими ключами. Публичные сообщения [OmniRoute #19223](https://github.com/cheaper-inference/OmniRoute/issues/19223) и [#19266](https://github.com/cheaper-inference/OmniRoute/issues/19266) описывают тот же текст 403 и тот же класс нарушений.

Дополнительные факты, которые могли усиливать внимание к аккаунту (не доказанные «маркеры»):

- очень большой объём: 30,79 млн input-токенов за 20.12 и 11,95 млн за 23.12; 217 успешных запросов с контекстом ≥100k токенов; один запрос — 276 419 input-токенов;
- несколько API-ключей и несколько моделей на одном OAuth-аккаунте;
- оба Antigravity-аккаунта с 20.12 сидят на одном egress IP;
- переключение прокси 20.12 (NL → HK);
- бан проявился сразу после тяжёлого 129-секундного запроса; это корреляция, а не доказанная причина.

Что не подтверждается как причина:

- `ANTIGRAVITY_CREDITS`: переменной в контейнере нет, `antigravityCreditsMode` в настройках нет → режим по умолчанию `off`. Документированный риск `=always` исключён.
- Исчерпание квоты: 429 были на 2–3 дня раньше; 403 — отдельный сигнал ToS.
- `max_concurrent=2` и 503 в 18:20 — локальный pre-dispatch отказ до бана; он объясняет недоступность за ~9 минут до 403, но не бан.
- Массовые 403 у `command-code` — `MODEL_NOT_IN_PLAN`, к Antigravity не относятся.

Вывод: наиболее достоверная причина — политика Google против стороннего OAuth-роутинга Antigravity, а не один запрос или квота. Внутренний сигнал их классификатора по логам установить нельзя; Google его не раскрывает.

## 8. Остаточные риски и наблюдения

1. У Gemini-комбо сейчас один живой аккаунт `2ce1deb6`; `0c6683cf` забанен. Второй аккаунт использует ту же схему, тот же прокси и тот же `projectId`; risk повторения сохраняется.
2. В `lkgp` остались указатели на забаненный `0c6683cf` для `gemini-4-carbon`, `gemini-4-hydrogen`, `gemini-helium`.
3. Нет задания/алерта на здоровье комбо, баны соединений или всплеск 403/503. Есть только `token_health_check` и `log_export`.
4. `gemini-4-argon` до сих пор имеет единственный таргет `0c6683cf`; активный аккаунт Argon не поддерживает, модель отключена на сайте.
5. `gpt-5.6-luna`/`gpt-5.6-terra` тоже имеют по одному таргету `f83f56c5` (без резерва).
6. `minimax-code` на каждом connection-test отвечает 401 «Provider test not supported» — не связано с инцидентом, но создаёт шум в логах.
7. В `audit_log` нет записи о 403/бане 23.12; факт зафиксирован только в `call_logs` и `provider_connections`. `config_audit_log` пуст.
8. Общий объём БД 111 МБ, 278 миграций, 9 142 call-log-строки, 8 976 proxy-log-строк, 1 143 audit-log-строки, 12 761 снапшот квот, 48 251 job-run.

## 9. Файлы и контроль целостности

- Локально: `temp/omniroute-audit-20261224/exports/` (30 файлов). Контрольные суммы — `exports/manifest.json`; там же перечислены все файлы. После копирования проверено: 30 из 30 перечисленных файлов совпадают с manifest; `manifest.json` пересчитан после правки `export_summary.json`.
- На сервере: `/root/omniroute-full-audit-20261224T1010Z/SHA256SUMS`:

```text
2e7f6be0e5657c696719a4975a9dd35cec693fe6a36e340138522f37b180a4a2  storage.sqlite
99fbb2d3456ede907fcb45cb5b92e687887c775a5bac8dbe91d108d8e801f2e1  call_logs.tar.gz
2bf0df83b4766066d571d920e59ba4a1b21d8fccaf16e020cf11832c551f5c0f  app_logs.tar.gz
3faac4f29407b7e71809b9b23a69f39641565c9bf00de487559fc5501fbb6c31  docker-omniroute.log.gz
394be15a0b46a19f1766c9041ad02c91bff5d4d1cc7dc3e479efadc719878166  combos-before-20261223.json
c7c7678b137d1a47b54671a237ecf2e64a8e289fd5a97baada1362056d318ce8  capture-info.txt
```

- Сырой архив — единственное место, где есть OAuth-токены, ключи, пароль и полные тексты запросов/ответов. Локальные CSV/JSON специально санитизированы.

## 10. Примечание по соответствию

Данный отчёт — фактическая выгрузка и разбор происшествия. Он не содержит и не предлагает способов обхода Google ToS или маскировки OAuth-роутинга. Для стабильного публичного доступа к Gemini нужны официальные интерфейсы (Google AI Studio API / Vertex AI); Antigravity OAuth через сторонний роутер Google прямо запрещает.
