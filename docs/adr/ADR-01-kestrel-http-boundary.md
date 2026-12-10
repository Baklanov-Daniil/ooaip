# ADR-01: Kestrel HTTP boundary

## Контекст

Серверу нужна REST/JSON граница на .NET 10. CoreWCF не соответствует целевому протоколу и не нужен для HTTP-команд.

## Рассматривали варианты

- CoreWCF;
- `HttpListener`;
- ASP.NET Core Kestrel с minimal hosting и Options pattern.

## Решили

Использовать Kestrel через `WebApplication.CreateBuilder` и конфигурацию через `IConfigureOptions<KestrelServerOptions>` (`KestrelServerOptionsSetup`), которая берёт порт (`Server:Http:Port`, по умолчанию `5080`) и лимит тела (`Server:Http:MaxBodyBytes`) из валидированного `IOptions<ServerOptions>`.

Публичные endpoints:
- `POST /command` — приём команды (`202 Accepted`);
- `GET /commands/{commandId}` — получение статуса и результата выполнения команды;
- `GET /health` — liveness-проверка процесса;
- `GET /ready` — readiness-проверка (активность worker-ов и открытость очереди).
- `GET /admin/queues` — read-only проекция очередей, worker-ов и игр для локальной административной панели. Endpoint не изменяет игровое состояние; production authentication/control-plane separation остаются отдельной задачей.

## Где смотреть реализацию

`SpaceBattle.Server/Program.cs`, `SpaceBattle.Server/Configuration/KestrelServerOptionsSetup.cs`, `SpaceBattle.Server/appsettings.json`.
