# ADR-07: Strict SOLID architecture in SpaceBattle.Server

## Контекст

Сервер должен быть расширяемым, легко тестируемым и строго следовать принципам SOLID без создания искусственных абстракций ради демонстрации паттернов.

## Применённые решения

### S — Single Responsibility Principle
- Каждый этап HTTP-валидации вынесен в отдельный middleware (`SpaceBattle.Server/Middleware/`).
- Конфигурация разделена на смысловые секции (`Http`, `Workers`, `Queue`, `RateLimit`, `Routing`, `StatusStore`), валидация вынесена в `ServerOptionsValidator`, настройка Kestrel — в `KestrelServerOptionsSetup`.
- Парсинг типизированных аргументов команд вынесен в `JsonCommandArgumentParser` (`ICommandArgumentParser`), обработка каждого типа игровой команды — в отдельный класс-обработчик (`StartCommandHandler`, `StopCommandHandler`, `MoveCommandHandler`, `RotateCommandHandler`, `NoOpCommandHandler`), а диспетчеризация и обновление версии игры — в `GameCommandProcessor`.

### O — Open/Closed Principle
- `GameCommandProcessor` не содержит цепочки `if/switch` по типам команд. Он получает `IEnumerable<IGameCommandHandler>` через DI и строит реестр по `CommandType`.
- Добавление новой игровой команды (например, `Fire` или `Boost`) выполняется созданием нового класса `IGameCommandHandler` и его регистрацией в `Program.cs` без изменения `GameCommandProcessor`.

### L — Liskov Substitution Principle
- Иерархии наследования сведены к минимуму: прикладные классы объявлены `sealed`, используется композиция.
- `PlayerShip` корректно реализует контракты `SpaceBattle.Lib.IMoving` и `IRotating`; `CommandWorkerService` соблюдает контракт `BackgroundService`; все реализации ролевых интерфейсов взаимозаменяемы без `NotImplementedException` или усиления предусловий.

### I — Interface Segregation Principle
Широкие инфраструктурные хранилища разделены на узкие ролевые интерфейсы, которые регистрируются в DI как проекции на единый singleton-экземпляр:
- Очередь (`PartitionedCommandQueue`): `ICommandQueueState` (для `/ready`), `ICommandEnqueuer` (для `CommandEndpointMiddleware`), `ICommandQueueConsumer` (для `CommandWorkerService`).
- Статусы команд (`InMemoryCommandStatusStore`): `ICommandStatusReader` (для `GET /commands/{id}`), `ICommandStatusWriter` (для приёма и worker-ов).
- Реестр игр (`InMemoryGameRegistry`): `IGameAccessValidator` (для validation middleware), `IGameSessionReader` (для `GameCommandProcessor`), `IGameRegistry` (для регистрации матчей).
- Готовность сервера (`ServerReadinessState`): `IReadinessReader` (для `/ready`), `IReadinessReporter` (для `CommandWorkerService`).

### D — Dependency Inversion Principle
- Все middleware, фоновые worker-ы, обработчики команд и эндпоинты зависят только от абстракций (`IGameAccessValidator`, `IGameSessionReader`, `ICommandEnqueuer`, `ICommandQueueConsumer`, `ICommandQueueState`, `ICommandStatusReader`, `ICommandStatusWriter`, `IReadinessReader`, `IReadinessReporter`, `IRateLimiter`, `IRoutingTable`, `ISequenceGenerator`, `ICommandProcessor`, `ICommandArgumentParser`, `IEnumerable<IGameCommandHandler>`, `IOptions<ServerOptions>`, `TimeProvider`, `ILogger<T>`).
- Конкретные реализации связываются исключительно в Composition Root (`Program.cs`).

## Где смотреть реализацию

`SpaceBattle.Server/Program.cs`, `SpaceBattle.Server/CommandProcessing/`, `SpaceBattle.Server/Queues/`, `SpaceBattle.Server/Games/`, `SpaceBattle.Server/Health/`.
