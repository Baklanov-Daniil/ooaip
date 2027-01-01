# ADR-08: Synchronized Tick Loop and Parallel Dual-AI Arena

## Контекст

Для одновременной игры двух ИИ-агентов (например, один корабль меняет курс и летит, пока другой одновременно стреляет) требуется:
- параллельный приём HTTP-команд от обоих игроков без блокировки друг друга;
- атомарное одновременное обновление физики мира (движение всех кораблей, снарядов и проверка попаданий через `SpaceBattle.Lib.CollisionMath`);
- потокобезопасное чтение общего состояния арены (`GET /games/{gameId}`) обоими ИИ и браузерной 2D-панелью;
- сохранение 100% обратной совместимости с существующими тестами на `match-42`.

## Рассматривали варианты

- выполнять физику прямо в HTTP-обработчике каждого игрока с общим `lock` на `GameSession`;
- запускать отдельный поток на каждый корабль;
- модель **Intent Buffering + Tick Loop**: HTTP-команды (`Thrust`, `Rotate`, `Fire`) регистрируют намерения через партиционированную очередь, а `GameTickService` (`BackgroundService` с `PeriodicTimer`) периодически отправляет в ту же партицию системную команду `Tick`.

## Решили

Использовать модель **Intent Buffering + Tick Loop**:
1. Команды игроков (`Thrust`, `Rotate`, `Fire`) и системные команды (`Tick`, `ResetArena`, `SetAutoTick`) проходят через одну и ту же партицию `PartitionedCommandQueue` и выполняются последовательно одним worker-ом (строгий single-writer без локов в доменной логике).
2. После каждой мутации `GameSession` публикует неизменяемый `GameStateSnapshot` в `volatile`-поле `_latestSnapshot`, поэтому параллельные запросы `GET /games/{gameId}` от двух ИИ и веб-панели работают без блокировок и гонок.
3. По умолчанию `match-42` стартует с `AutoTickEnabled = false` (чтобы не нарушать детерминированные интеграционные тесты). Режим реального времени включается через `POST /games/{gameId}/reset` (`{"auto_tick": true}`), `POST /games/{gameId}/simulation/start` или при создании нового матча `POST /games`.
4. Столкновения снарядов с кораблями вычисляются с использованием `SpaceBattle.Lib.CollisionMath.CollideCircleCircle`, а перемещение кораблей и снарядов — через `SpaceBattle.Lib.MoveCommand`.

## Где смотреть реализацию

`SpaceBattle.Server/Workers/GameTickService.cs`, `SpaceBattle.Server/Games/GameSession.cs`, `SpaceBattle.Server/CommandProcessing/Handlers/FireCommandHandler.cs`, `SpaceBattle.Server/CommandProcessing/Handlers/ThrustCommandHandler.cs`, `SpaceBattle.Server/CommandProcessing/SystemHandlers/`, `SpaceBattle.Server/wwwroot/index.html`, `scripts/ai_battle_demo.py`.
