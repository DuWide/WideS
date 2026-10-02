# WideS 1С-мост — агент и MCP для Cursor (этапы 1–3)

Портативный агент для сервера клиента. Не входит в установщик WideS.

- `WideS.BridgeAgent` — окно с кнопкой «Подключиться» (WPF, .NET 8, один exe).
- `WideS.BridgeAgent.Core` — строка `wides-bridge://<host>#<key>`, ключ сессии, разбор вывода cloudflared, мини-HTTP-сервер.
- `WideS.BridgeAgent.ComHelper` — помощник COM на .NET Framework 4.8, собирается в x64 и x86 (разрядность = разрядность comcntr.dll) и встраивается в агент.
- `WideS.BridgeAgent.Tests` — тесты Core (`dotnet test Bridge\WideS.Bridge.sln`).

Сборка exe: `powershell -File Bridge\publish-agent.ps1` → `Bridge\Agent\WideS.BridgeAgent.exe` (рядом — `cloudflared.exe`; папка не в git).
Рядом можно положить `cloudflared.exe`, иначе агент скачает его с GitHub при первом подключении.

API (все запросы с заголовком `X-WideS-Key: <key>`):
- `GET /status` — платформы, состояние COM-коннектора, версия агента.
- `POST /extensions/list` — `{"file":"C:\\Base"}` или `{"server":"srv","ref":"base"}` + `"user"`, `"password"`;
  ответ: `{"ok":true,"extensions":[{"name","synonym","version","prefix","active","safeMode","unsafeActionProtection","purpose","scope","uuid"}]}`.
- `GET /jobs/result` + `{"jobId"}` — результат долгой операции (все `/extension/*` выполняются как задания).
- `POST /extension/dump` — выгрузка расширения в файлы (иерархический формат) → `zipBase64`.
- `POST /extension/backup` — `.cfe` расширения → `cfeBase64`.
- `POST /extension/load` — `zipBase64` + `files` + `deleted` (+ `apply`): частичная загрузка (`-partial -listFile`), при ошибке — полная; затем `/UpdateDBCfg -Extension`.
- `POST /extension/apply` — только `/UpdateDBCfg -Extension`.
- `POST /extension/restore` — `cfeBase64` (+ `apply`): `/LoadCfg -Extension` и применение.
  Если база занята, ответ `locked=true` и текст ошибки конфигуратора. Пользователей агент не отключает.
- Логин и пароль администратора 1С приходят из WideS в каждом запросе. На сервере они не сохраняются.
- `POST /config/info` — имя, синоним, версия, поставщик основной конфигурации (COM).
- `POST /config/dump` — задание: `/DumpConfigToFiles` основной конфигурации (без расширений) → zip на сервере; прогресс — число выгруженных файлов; `/jobs/cancel` останавливает конфигуратор.
- `POST /files/chunk` `{fileId, offset, length}` — кусок zip (до 16 МБ, двоичный ответ); `POST /files/delete` — удалить архив.
- `WideS.BridgeAgent.exe --headless <port> <key> [<log>]` — без окна и туннеля, для тестов. Остановка: удалить `<log>.run`.

## Как пользоваться (WideS)

1. На сервере клиента запустите `WideS.BridgeAgent.exe` и нажмите «Подключиться».
   WideS сам подхватит строку из буфера и подключится к выбранному клиенту (раздел «1С-мост»).
2. В разделе «1С-мост» нажмите **«Подключить Cursor»**. WideS сам допишет сервер `wides-1c-bridge` в `%USERPROFILE%\.cursor\mcp.json`:
   - старый файл сохраняется копией `mcp.json.wides-backup-…`;
   - остальные серверы остаются как были.
   Перезапустите Cursor один раз. При смене порта MCP запись обновится сама.
3. Инструменты в Cursor:
   - `bridge_status` — клиент, расширение, папки (выгрузка конфигурации — только чтение), бэкапы, очередь;
   - `list_extensions`;
   - `pull_extension` — расширение → локальная папка;
   - `push_extension` — бэкап `.cfe` → загрузка → применение;
   - `rollback_extension`, `list_backups`, `deferred_status`.
   Работают только с расширением, привязанным к клиенту.
4. Метаданные основной конфигурации — выбор в карточке клиента:
   - «Моя выгрузка» — своя папка на этом компьютере;
   - «Выгрузить из базы» — WideS читает имя и версию конфигурации через COM; кэш той же версии берётся без скачивания, иначе агент выгружает конфигурацию и WideS скачивает её кусками в `Документы\WideS-1C\_configs\<клиент>\<конфигурация>_<версия>`.
   Прогресс и «Отмена» видны в разделе. Повторная выгрузка — кнопка «Обновить выгрузку» или `dump_base_config` с `force=true`.
   `bridge_status` возвращает действующую папку метаданных в `metadataFolder`.
5. Бэкапы `.cfe` лежат на этом компьютере, в `%APPDATA%\WideS\bridge\<id клиента>\backups` (последние 10).
   Если база занята, push, применение или откат попадают в очередь WideS и повторяются каждые 10 минут, пока подключён агент.
   Очередь видна в разделе, там же кнопки «Повторить сейчас» и «Удалить».

Живой тест (по умолчанию пропускается):
задайте `WIDES_AGENT_EXE`, `WIDES_TEST_IB`, `WIDES_TEST_EXT` (и при желании `WIDES_CLOUDFLARED`, `WIDES_1CV8`), затем
`dotnet test Bridge\WideS.BridgeAgent.Tests --filter ExtensionLive`.

Режим агента конфигуратора (`DESIGNER /AgentMode`, SSH) на 8.3.26 запускается, но пускает только пользователя ИБ с паролем.
Поэтому сейчас используется пакетный конфигуратор: каждая операция — отдельный запуск, около 4–7 с.
