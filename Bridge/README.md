# WideS 1С-мост — агент (этап 1)

Портативный агент для сервера клиента. Не входит в установщик WideS.

- `WideS.BridgeAgent` — окно с кнопкой «Подключиться» (WPF, .NET 8, один exe).
- `WideS.BridgeAgent.Core` — строка `wides-bridge://<host>#<key>`, ключ сессии, разбор вывода cloudflared, мини-HTTP-сервер.
- `WideS.BridgeAgent.ComHelper` — помощник COM на .NET Framework 4.8, собирается в x64 и x86 (разрядность = разрядность comcntr.dll) и встраивается в агент.
- `WideS.BridgeAgent.Tests` — тесты Core (`dotnet test Bridge\WideS.Bridge.sln`).

Сборка exe: `powershell -File Bridge\publish-agent.ps1` → `Bridge\publish\WideS.BridgeAgent.exe`.
Рядом можно положить `cloudflared.exe`, иначе агент скачает его с GitHub при первом подключении.

API (все запросы с заголовком `X-WideS-Key: <key>`):
- `GET /status` — платформы, состояние COM-коннектора, версия агента.
- `POST /extensions/list` — `{"file":"C:\\Base"}` или `{"server":"srv","ref":"base"}` + `"user"`, `"password"`;
  ответ: `{"ok":true,"extensions":[{"name","synonym","version","prefix","active","safeMode","unsafeActionProtection","purpose","scope","uuid"}]}`.
