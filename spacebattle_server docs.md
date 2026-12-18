# Документация сервера `SpaceBattle.Server`

## 1. Назначение и технологический стек

`SpaceBattle.Server` — HTTP-сервер многопользовательской игры SpaceBattle. Сервер принимает игровые команды по REST/JSON (в том числе параллельно от нескольких ИИ-агентов), выполняет многоступенчатую проверку входящих запросов, ограничивает нагрузку и асинхронно исполняет доменную логику из библиотеки `SpaceBattle.Lib` в фоновых worker-ах с поддержкой синхронизированного игрового цикла (Tick Loop).

* **Язык и платформа:** C#, `.NET 10` (`net10.0`, `Nullable=enable`, `ImplicitUsings=enable`)
* **HTTP-сервер:** ASP.NET Core / Kestrel (`Microsoft.NET.Sdk.Web`, minimal hosting + статическая 2D-панель мониторинга)
* **Асинхронность и очереди:** `System.Threading.Channels` (`Channel<T>`), `BackgroundService`, `PeriodicTimer`, `CancellationToken`, `TimeProvider`
* **Конфигурация и DI:** `Microsoft.Extensions.Options` (`IOptions<T>`, `IValidateOptions<T>`, `ValidateOnStart`), встроенный DI-контейнер ASP.NET Core
* **Игровая библиотека:** `<ProjectReference>` на `SpaceBattle.Lib` (`MoveCommand`, `RotateCommand`, `NullCommand`, `DelegateCommand`, `CollisionMath`, `Vector`, `Angle`, `IMoving`, `IRotating`) без сторонних NuGet-пакетов
* **Тестирование:** `xUnit`, `Moq`, `Microsoft.AspNetCore.Mvc.Testing` (`WebApplicationFactory<Program>`)
* **Внешний ИИ-клиент:** Python 3 (`scripts/ai_battle_demo.py`, только стандартная библиотека)

---

## 2. Архитектура и структура проекта

Код разделён по областям ответственности. HTTP-слой полностью изолирован от игровой бизнес-логики и взаимодействует с очередью, реестром игр и хранилищем статусов исключительно через узкие ролевые интерфейсы. `Program.cs` выступает в роли **Composition Root** — в нём сосредоточены связывание конфигурации, регистрация зависимостей в DI, сборка конвейера middleware и декларация HTTP endpoints.

```text
SpaceBattle.Server/
├── Configuration/               # Секции настроек (включая SimulationOptions), валидатор, Kestrel
├── Contracts/                   # HTTP DTO, конверты команд, статусы, снимки арены (GameArenaContracts)
├── Middleware/                  # Конвейер обработки и валидации HTTP-запросов
├── Queues/                      # Партиционированная ограниченная очередь, генератор ack и диагностика очередей
├── Workers/                     # CommandWorkerService, GameTickService (per-game интервалы) и WorkerDiagnosticsState
├── Games/                       # Игровые сессии, флот (PlayerShip по ship_id), правила (GameRulesAdapter/GameSessionSpec), реестр
├── CommandProcessing/           # Диспетчер команд, парсер аргументов, хранилище статусов
│   ├── Handlers/                # Пользовательские команды (Start, Stop, Move, Rotate, NoOp, Thrust, Fire)
│   └── SystemHandlers/          # Системные команды (Tick, ResetArena, SetAutoTick, MigrateGame)
├── Games/                       # Игровые сессии, корабли (IMoving, IRotating), снаряды (Projectile), реестр
├── RateLimiting/                # Per-player Token Bucket с TTL и LRU-вытеснением
├── Routing/                     # Ключи-хэши (EntityKey), таблица «хэш игры -> partition», журнал миграций
├── Health/                      # Состояние готовности worker-ов для /ready
├── wwwroot/index.html           # 2D-арена, создание игры с файлом правил и селектор корабля флота
├── wwwroot/admin.html           # Админ-панель воркеров (очереди, загруженность, игры)
├── appsettings.json             # Конфигурация по умолчанию
└── Program.cs                   # Composition Root (DI + HTTP pipeline + endpoints)
```

### Ответственность подсистем

| Подсистема | Ключевые типы | Ответственность |
| :--- | :--- | :--- |
| **Configuration** | `ServerOptions`, `SimulationOptions`, `ServerOptionsValidator`, `KestrelServerOptionsSetup` | Загрузка структурированных параметров, проверка граничных условий при запуске, передача порта и `MaxRequestBodySize` в Kestrel |
| **Contracts** | `CommandEnvelope`, `QueuedCommand`, `CommandAcceptedResponse`, `CommandStatusResponse`, `GameArenaContracts`, `ErrorResponse` | Контракты транспортного уровня, отделённые от доменных типов `SpaceBattle.Lib` |
| **Middleware** | `UnhandledExceptionMiddleware` ... `CommandEndpointMiddleware` | Последовательная защита, чтение тела, строгая валидация JSON, проверка доступа, rate limiting и постановка в очередь |
| **Routing** | `IRoutingTable`, `HashRoutingTable` | Детерминированное отображение `game_id` в номер партиции $[0, \text{WorkerCount} - 1]$ (64-битный FNV-1a, `EntityKey.HashOf`); строка таблицы «хэш игры → partition» хранится явно и переназначается при переносе игры (`TryReassign`) |
| **Queues** | `ICommandEnqueuer`, `ICommandQueueConsumer`, `ICommandQueueState`, `PartitionedCommandQueue`, `MonotonicSequenceGenerator` | Ограниченная буферизация команд по партициям, backpressure (`Reject` / `Wait`), монотонная нумерация `ack` |
| **Workers** | `CommandWorkerService`, `GameTickService` | Потребление партиций (1 async-loop на 1 партицию), периодическая отправка системных тиков (`PeriodicTimer`), изоляция ошибок, корректный drain при остановке |
| **CommandProcessing** | `ICommandProcessor`, `GameCommandProcessor`, `IGameCommandHandler`, `ISystemCommandDispatcher`, `ISystemCommandHandler`, `JsonCommandArgumentParser`, `InMemoryCommandStatusStore` | Разбор аргументов, создание и запуск команд `SpaceBattle.Lib`, обработка системных команд арены, фиксация жизненного цикла команд |
| **Games** | `IGameRegistry`, `IGameAccessValidator`, `IGameSessionReader`, `IGameStateReader`, `IAutoTickGameProvider`, `InMemoryGameRegistry`, `GameSession`, `PlayerShip`, `Projectile` | Хранение активных матчей, участников, кораблей (HP, позиция, скорость, угол, перезарядка), снарядов, событий тика и lock-free публикация `GameStateSnapshot` |
| **RateLimiting** | `IRateLimiter`, `TokenBucketRateLimiter` | Ограничение частоты команд на каждого игрока по монотонным часам с очисткой по TTL и LRU |
| **Health** | `IReadinessReader`, `IReadinessReporter`, `ServerReadinessState` | Потокобезопасный индикатор активности фоновых worker-ов |

---

## 3. Жизненный цикл команды и порядок Middleware

Полный путь обработки игровой команды через сервер:

```text
HTTP POST /command (в т.ч. параллельно от нескольких ИИ-клиентов)
  |
  v
[0] UseDefaultFiles / UseStaticFiles --> отдача 2D-панели wwwroot/index.html на GET /
[1] UnhandledExceptionMiddleware     --> 500 JSON (без stack trace) / 413 от Kestrel / лог отмены
[2] RequestStateMiddleware           --> инициализация RequestState в HttpContext.Items
[3] ParsingConcurrencyMiddleware     --> лимит параллельного разбора (503 + Retry-After: 1 + Connection: close)
[4] RequestBodyMiddleware            --> лимит размера (413) + таймаут чтения (408)
[5] StrictJsonMiddleware             --> строгая схема JSON + args.Clone() (400)
[6] GameValidationMiddleware         --> существование game_id (404)
[7] ParticipantValidationMiddleware  --> принадлежность username к игре (403)
[8] RateLimitMiddleware              --> per-player token bucket (429 + Retry-After)
[9] CommandEndpointMiddleware        --> проверка метода (405), генерация command_id + ack + partition,
  |                                      регистрация статуса Queued, запись в PartitionedCommandQueue
  v
HTTP 202 Accepted (command_id, ack, routing_hash, status: "queued", status_url, Location)
  |
  v (асинхронно в фоне)
CommandWorkerService (partition N)  <--- также получает системные команды Tick / ResetArena / SetAutoTick
  +-> status: Running
  +-> GameCommandProcessor -> IGameCommandHandler / ISystemCommandDispatcher -> SpaceBattle.Lib
  +-> GameSession.AdvanceVersion(sequence) + публикация неизменяемого GameStateSnapshot
  +-> status: Succeeded (с ShipStateSnapshot) | Failed (с безопасным error) | Cancelled
```

### Обоснование порядка Middleware

1. **`UseDefaultFiles` и `UseStaticFiles` стоят в начале**, чтобы запросы к статической 2D-панели (`GET /`, `GET /index.html`) обслуживались напрямую без попадания в `MapFallback`.
2. **`UnhandledExceptionMiddleware` стоит первым в API-цепочке**, чтобы перехватить любое исключение в последующих слоях (включая `BadHttpRequestException` от Kestrel при превышении лимита тела) и вернуть стабильный JSON `{"error": "..."}` без раскрытия внутренних сообщений и трассировок стека.
3. **`ParsingConcurrencyMiddleware` стоит до `RequestBodyMiddleware`**, чтобы отсекать перегрузку *до* выделения буферов и чтения сетевого потока.
4. **`RequestBodyMiddleware` стоит до `StrictJsonMiddleware`**, гарантируя, что JSON-парсер никогда не получит неограниченный по размеру или бесконечно зависший поток.
5. **`StrictJsonMiddleware` клонирует `args` (`argsElement.Clone()`)** перед освобождением `JsonDocument`, чтобы фоновый worker мог безопасно читать аргументы после завершения HTTP-запроса.
6. **`GameValidationMiddleware` и `ParticipantValidationMiddleware` стоят до `RateLimitMiddleware`**: неизвестные пользователи и запросы в несуществующие игры отклоняются до обращения к `TokenBucketRateLimiter` и не могут заполнить таблицу бакетов.
7. **`RateLimitMiddleware` стоит до `CommandEndpointMiddleware`**: отклонённые по лимиту запросы не расходуют монотонные номера `ack`, не создают записи в хранилище статусов и не занимают слоты очереди.
8. **Фильтрация маршрута:** этапы 3–8 применяются только к `POST /command`, поэтому `GET /health`, `GET /ready`, `GET /commands/{commandId}` и `GET /games/{gameId}` работают без накладных расходов и не блокируются проверками тела.

---

## 4. Соответствие принципам SOLID

Архитектура `SpaceBattle.Server` построена со строгим соблюдением всех пяти принципов SOLID (подробно зафиксировано в `docs/adr/ADR-07-solid-architecture-and-extensibility.md` и `ADR-08-realtime-tick-loop-and-parallel-ai.md`):

### S — Single Responsibility Principle (Единственная ответственность)
* Каждый этап HTTP-валидации выделен в отдельный класс middleware.
* Конфигурация разбита на 7 тематических классов опций (включая `SimulationOptions`); проверка ограничений вынесена в `ServerOptionsValidator`, настройка Kestrel — в `KestrelServerOptionsSetup`.
* Парсинг JSON-аргументов выделен в `JsonCommandArgumentParser`, создание каждой игровой команды — в свой класс в `CommandProcessing/Handlers/`, системные команды арены — в `CommandProcessing/SystemHandlers/`, генерация тиков — в `GameTickService`.

### O — Open/Closed Principle (Открытость/закрытость)
* `GameCommandProcessor` не содержит цепочек `if`/`switch` по типам команд. Он получает `IEnumerable<IGameCommandHandler>` из DI и индексирует обработчики по `CommandType` (с проверкой уникальности при старте).
* Аналогично `SystemCommandDispatcher` расширяется через `IEnumerable<ISystemCommandHandler>` (`Tick`, `ResetArena`, `SetAutoTick`).
* Новые игровые команды (`Thrust`, `Fire` и любые будущие) добавляются отдельным классом и одной строкой регистрации в `Program.cs` без правки существующего кода.

### L — Liskov Substitution Principle (Подстановка Лисков)
* Прикладные классы объявлены `sealed`, используется композиция вместо глубокого наследования.
* `PlayerShip` и `Projectile` полноценно реализуют доменные контракты `SpaceBattle.Lib.IMoving` (и `IRotating` для корабля); `CommandWorkerService` и `GameTickService` соблюдают жизненный цикл `BackgroundService`.

### I — Interface Segregation Principle (Разделение интерфейсов)
Крупные подсистемы разделены на узкие ролевые интерфейсы:
* **Очередь (`PartitionedCommandQueue`):** `ICommandQueueState` (`/ready`), `ICommandEnqueuer` (`CommandEndpointMiddleware`, `GameTickService`, endpoints управления ареной), `ICommandQueueConsumer` (`CommandWorkerService`).
* **Статусы команд (`InMemoryCommandStatusStore`):** `ICommandStatusReader` (`GET /commands/{commandId}`), `ICommandStatusWriter` (middleware и worker).
* **Реестр игр (`InMemoryGameRegistry`):** `IGameAccessValidator` (middleware), `IGameSessionReader` (`GameCommandProcessor`), `IGameStateReader` (`GET /games`, `GET /games/{gameId}`), `IAutoTickGameProvider` (`GameTickService`), `IGameRegistry` (`POST /games`).
* **Готовность сервера (`ServerReadinessState`):** `IReadinessReader` (`/ready`), `IReadinessReporter` (`CommandWorkerService`).

В `Program.cs` каждый конкретный сервис регистрируется один раз как `Singleton`, а его ролевые интерфейсы проецируются на тот же экземпляр.

### D — Dependency Inversion Principle (Инверсия зависимостей)
* Все middleware, `CommandWorkerService`, `GameTickService`, `GameCommandProcessor`, обработчики команд и endpoints зависят исключительно от интерфейсов. Конкретные реализации связываются только в `Program.cs`.

---

## 5. Конфигурация и валидация при запуске

Все параметры загружаются единым способом через `AddOptions<ServerOptions>().BindConfiguration("Server").ValidateOnStart()` с валидатором `ServerOptionsValidator`. Поддерживаются `appsettings.json`, переменные окружения (`Server__Http__Port=5090`), аргументы командной строки (`--Server:Http:Port=5090`) и тестовая конфигурация.

**Политика обновления:** динамическая перезагрузка конфигурации без рестарта не поддерживается. Изменения вступают в силу после перезапуска сервера. При невалидной конфигурации сервер завершает запуск с `OptionsValidationException` (или `InvalidOperationException` при некорректном значении перечисления).

### Справочник параметров (`SpaceBattle.Server/appsettings.json`)

| Параметр | По умолчанию | Допустимые значения | Назначение |
| :--- | :--- | :--- | :--- |
| `Server:Http:Port` | `5080` | $1 \le p \le 65535$ | TCP-порт, на котором слушает Kestrel (`ListenAnyIP`) |
| `Server:Http:MaxBodyBytes` | `65536` | $> 0$ | Лимит размера тела HTTP-запроса (Kestrel и `RequestBodyMiddleware`) |
| `Server:Http:ReadTimeoutMilliseconds` | `2000` | $> 0$ | Таймаут чтения тела запроса (мс) |
| `Server:Http:MaxConcurrentParsing` | `64` | $> 0$ | Максимум одновременно разбираемых запросов `POST /command` |
| `Server:Workers:WorkerCount` | `8` | $> 0$ | Число партиций очереди и параллельных async worker-ов |
| `Server:Workers:ShutdownDrainTimeoutMilliseconds` | `5000` | $> 0$ | Максимальное время доработки буфера команд при остановке (мс) |
| `Server:Queue:CapacityPerWorker` | `1024` | $> 0$ | Ёмкость ограниченного канала `Channel<QueuedCommand>` на одного worker-а |
| `Server:Queue:FullPolicy` | `"Reject"` | `"Reject"` \| `"Wait"` | Политика при заполнении партиции очереди |
| `Server:Queue:EnqueueTimeoutMilliseconds` | `500` | $> 0$ | Таймаут ожидания свободного слота при `FullPolicy="Wait"` (мс) |
| `Server:RateLimit:RefillPerSecond` | `2.0` | $> 0$, конечное | Скорость пополнения токенов на игрока (токенов/сек) |
| `Server:RateLimit:BurstCapacity` | `5.0` | $\ge 1.0$, конечное | Максимальный burst-запас токенов на игрока |
| `Server:RateLimit:MaxEntries` | `10000` | $> 0$ | Максимум записей игроков в rate limiter (LRU-вытеснение) |
| `Server:RateLimit:EntryTtlSeconds` | `3600` | $> 0$ | Время жизни неактивной записи в rate limiter (сек) |
| `Server:Routing:Algorithm` | `"Hash"` | `"Hash"` | Алгоритм распределения игр по партициям |
| `Server:StatusStore:MaxEntries` | `10000` | $> 0$ | Максимум записей в хранилище статусов команд (FIFO-вытеснение) |
| `Server:Simulation:TickIntervalMilliseconds` | `120` | $> 0$ | Интервал автоматического тика `GameTickService` (мс) |
| `Server:Simulation:ArenaHalfWidth` | `> 0` | $> 0$ | Половина ширины игровой арены по оси X |
| `Server:Simulation:ArenaHalfHeight` | `> 0` | $> 0$ | Половина высоты игровой арены по оси Y |
| `Server:Simulation:*` (боевые параметры) | валидные $> 0$ | $> 0$ | Начальное HP корабля, перезарядка `FireCooldownTicks`, скорость, урон и TTL снарядов |
| `Server:Simulation:ShipCollisionDamage` | `10` | $\ge 0$ | Урон каждому кораблю при столкновении корабль-корабль (0 = без урона; переопределяется в файле правил) |

---

## 6. Спецификация HTTP API

По умолчанию при старте в `InMemoryGameRegistry` зарегистрирован матч **`match-42`** с участниками **`player1`** и **`player2`** (`AutoTick = false`, чтобы интеграционные тесты оставались детерминированными).

### `POST /command` — отправка игровой команды

Тело должно строго соответствовать схеме JSON: корневой объект обязан содержать ровно поля `username`, `game_id` и `command` (`type` + `args`). Лишние и дублирующиеся ключи запрещены. Возвращает `202 Accepted` с заголовком `Location: /commands/{command_id}`.

В `game_id` и `username` можно передать не имя, а **ключ** — 64-битный хэш имени в форме
`g.<16 hex>` для игры и `u.<16 hex>` для игрока. Ключи приходят в снимке игры (`game_key`,
`user_keys`); по ключу сервер находит игру, участника и партицию одним обращением к
хэш-таблице, не вычисляя хэш на каждом запросе. Ключ идентифицирует, но не аутентифицирует:
хэш имени может посчитать любой. Ключ «не того вида» (`u.…` в `game_id`) или неизвестный
хэш даёт `404`/`403` так же, как неизвестное имя.

#### Поддерживаемые игровые команды (`command.type`, регистронезависимо)

| Тип | Допустимые поля `args` | Доменное действие (`SpaceBattle.Lib` / `GameSession`) |
| :--- | :--- | :--- |
| `Start` | `{}` или `{"speed":number,"angle":degrees}`; legacy `velocity:[dx,dy]` / `dx,dy` | Активирует корабль; `speed` — модуль (clamp к `MAX_VEL`), `angle` — направление в градусах, 0° = +X |
| `Move` | `{}` или `{"speed":number,"angle":degrees}`; legacy `velocity:[dx,dy]` / `dx,dy` | Записывает намерение движения и активирует корабль; позиция меняется на следующем тике |
| `Thrust` | `{"speed":number,"angle":degrees}`; legacy `velocity:[dx,dy]` / `dx,dy` | Задаёт модуль и направление скорости и активирует корабль для следующего тика |
| `Rotate` | `{}` или `{"delta":int}` или `{"numerator":int,"denominator":int>0}` | Записывает намерение поворота (накапливается до тика); угол меняется на следующем тике |
| `Fire` | `{}` или `{"angle":degrees}`; legacy `direction:[dx,dy]` | Записывает направление выстрела; снаряд создаётся на следующем тике с учётом перезарядки `FireCooldownTicks` |

Любая команда дополнительно принимает необязательное поле `"ship_id"` — адресует конкретный
корабль флота игрока (без него команда идёт основному кораблю, чей `ship_id == username`).
Движение/поворот/выстрел применяются **только на тике** (`StepTick`): границы арены, коллизии
корабль-корабль и снаряд-корабль проверяются внутри тика. При остановленных тиках команды
ждут в очереди игры как намерения (см. `ADR-09`).
| `Stop` | `{}` | Деактивирует корабль (`IsActive = false`), сбрасывает `Velocity` и `AngleSpeed` |
| `NoOp` | `{}` | Выполняет `NullCommand` |

### `GET /commands/{commandId}` — статус и результат команды

Возвращает `200 OK` с записью состояния (`queued` -> `running` -> `succeeded` | `failed` | `cancelled`) и снимком корабля `ShipStateSnapshot`, либо `404 Not Found`.

### Endpoints управления ареной и симуляцией

| Метод и путь | Назначение |
| :--- | :--- |
| `GET /games` | Список всех зарегистрированных матчей и их текущих снимков (по именам; с ключами `game_key`/`user_keys`) |
| `GET /games/{gameId}` | По имени или по ключу `g.<16 hex>`: lock-free снимок арены (`GameStateSnapshot`): все корабли (позиция, скорость, угол, HP, очки), снаряды, события тика, номер тика, статус матча и победитель; ключи `game_key` и `user_keys` (имя → ключ) |
| `POST /games` | Создание нового матча (`game_id`, `participants`, `auto_tick`, `arena_spawn`, `fleet`/`fleet_size`, `rules`) |
| `GET /admin/state` | Состояние для админ-панели: `partitions` (воркеры: очередь, статистика обработки, загрузка, `worker_state` — `running`/`stopped`), `queues` (очередь каждого воркера: `queue_depth`, `peak_queue_depth`, `queue_fill`, `utilization`, число игр), `games` по партициям с `migration_state`, журнал переносов `migrations` и `maintenance` (`null` вне дампа/восстановления, иначе `dump` или `restore`) |
| `POST /admin/games/{gameId}/migrate` | Перенос игры на другого воркера: тело `{"partition": n}`; игра замораживается, барьер `MigrateGame` переключает строку таблицы маршрутизации. Цель — любой работающий воркер; остановленный → `400`, тот же воркер → `200 unchanged` |
| `POST /admin/games/{gameId}/force-end` | Принудительное завершение игры (тело `{}`): `200 {"status":"finished","winner","tick"}` (`winner` — лидер по живым кораблям, затем по здоровью; `null` при ничьей); `404` — игры нет; `409` — уже завершена либо переносится на другого воркера |
| `POST /admin/workers/{partition}/stop` | Остановка одного воркера: тело `{"confirm": true}` (без подтверждения — `400`); `409` — на воркере есть игры либо он последний работающий; `503` + `Retry-After: 1` — очередь не пуста или команда ещё выполняется (принудительно: `{"confirm": true, "force": true}` — ожидающие команды помечаются `cancelled`). Успех: `200 {"status":"stopped","partition":n}` |
| `POST /admin/workers/{partition}/start` | Обратный запуск остановленного воркера: `200 {"status":"running","partition":n}`; номер вне диапазона — `400` |
| `POST /admin/dump` | Дамп всех игр: `200`, JSON-массив записей (`gameId`, `participants`, `ships`, `projectiles`, `tick`, `version`, `status`, `winner_username`, `auto_tick`, `rules`), размер — в заголовке `X-Dump-Size-Bytes`; `409` + `Retry-After: 2`, если уже идёт дамп или восстановление |
| `POST /admin/restore` | Восстановление из дампа: тело — массив записей (или `{"games": [...]}`); `200 {"restored_games":n,"skipped_existing":m}`; `400` — не массив, битый JSON, невалидная запись (`errors`: `index`, `error`) ; `413` — тело больше 8 МиБ; `409` — идёт дамп или восстановление |

#### Административное окно обслуживания

Во время `POST /admin/dump` и `POST /admin/restore` новые игровые команды (`POST /command`) не
принимаются: ответ `503` + `Retry-After: 1` «Server is in maintenance (dump|restore)».
Административные запросы и чтение состояния работают; дамп снимается только когда все очереди
простаивают. Дамп не включает статусы команд и rate limiter — после восстановления они пустые.

#### Файл правил (`rules`) и флотилия

`rules` — текст загруженного `.txt` файла (JSON; пример — `docs/rules/example-rules.txt`):

```json
{
  "tick":       { "interval_ms": 120 },
  "arena":      { "half_width": 22, "half_height": 14 },
  "ship":       { "initial_hp": 100, "fire_cooldown_ticks": 3 },
  "projectile": { "speed": 3, "damage": 20, "ttl_ticks": 20 },
  "fuel":       { "enabled": true, "initial": 30, "burn_per_move": 2 },
  "ship_collision_damage": 10,
  "objects": { "player1": { "initial_hp": 120, "spawn": [-12, 4] }, "player2-2": { "fuel": 40, "spawn": [12, -4] } }
}
```

Все секции необязательны (недостающее берётся из `Server:Simulation`); неизвестные свойства
и значения вне диапазона → `400 Bad Request`. `objects` переопределяет правила **по каждому
объекту** (ключ — `ship_id`). При включённом топливе движение на тике выполняется как
`MacroCommand([MoveCommand, сжигание топлива])`, пустой бак останавливает корабль
(событие `out_of_fuel`).

С 13.12.2026 в `objects` можно задать точку и курс появления корабля: `"spawn": [x, y]`
(`|x| < half_width`, `|y| < half_height`, иначе `400`) и `"angle": "n/8"` (`n` = 0..7,
`0/8` — вверх). Явные координаты побеждают стандартную расстановку по сторонам арены и
работают даже без `arena_spawn`; сброс арены возвращает корабль в его точку.

Флотилия: `fleet` (`{"player1": 2, "player2": 3}`) или `fleet_size` (всем участникам,
1..8). `ship_id` кораблей: `player1` (основной), `player1-2`, `player1-3`, ... Победа
считается по участникам (игрок в матче, пока жив хотя бы один его корабль).

| Метод и путь | Назначение |
| :--- | :--- |
| `POST /games/{gameId}/reset` | Сброс позиций/HP кораблей на противоположные стороны арены, очистка снарядов и настройка `auto_tick` |
| `POST /games/{gameId}/simulation/start` | Включение автоматических тиков (`AutoTick = true`) через системную команду в партиции матча |
| `POST /games/{gameId}/simulation/stop` | Остановка автоматических тиков (`AutoTick = false`) |
| `POST /games/{gameId}/tick` | Постановка одного ручного системного тика (`Tick`) в очередь матча |

### `GET /health` и `GET /ready`

* **`GET /health`** — liveness-проба процесса (`200 OK`: `{"status":"ok"}`).
* **`GET /ready`** — readiness-проба компонентов (`200 OK`, если worker-ы активны и очередь открыта; иначе `503 Service Unavailable`).

### Сводка кодов ответов и формат ошибок

Все ошибки возвращаются в едином JSON-формате `{"error": "<сообщение>"}`:

| HTTP-код | Заголовки | Причина |
| :--- | :--- | :--- |
| `200 OK` | — | Успешный ответ `/commands/{id}`, `/games*`, `/health`, `/ready`, `/admin/state`; остановка/запуск воркера, `force-end`, миграция и дамп |
| `201 Created` | — | Игра создана (`POST /games`) |
| `202 Accepted` | `Location` | Команда (или системная операция арены) принята и поставлена в очередь; запрошен перенос игры (`/admin/games/{id}/migrate`) |
| `400 Bad Request` | — | Невалидный JSON, пустое тело, лишние/дублирующиеся поля, неверные параметры; остановка воркера без `{"confirm": true}`; миграция в остановленный воркер; невалидный дамп |
| `403 Forbidden` | — | Пользователь `username` не является участником `game_id` |
| `404 Not Found` | — | Игра `game_id`, команда `commandId` или HTTP-маршрут не найдены |
| `409 Conflict` | — | Перенос игры уже идёт: игра заморожена другой миграцией; `force-end` завершённой или переносимой игры; остановка воркера с играми или последнего работающего; дамп/восстановление уже идёт |
| `405 Method Not Allowed` | `Allow: POST` | Вызов `/command` методом, отличным от `POST` |
| `408 Request Timeout` | — | Превышен `ReadTimeoutMilliseconds` при чтении тела запроса |
| `413 Payload Too Large` | — | Превышен `MaxBodyBytes` (по `Content-Length` или при потоковом чтении); тело `/admin/restore` больше 8 МиБ |
| `429 Too Many Requests` | `Retry-After` | Превышен per-player Token Bucket |
| `500 Internal Server Error` | — | Непредвиденная ошибка сервера (без утечки внутренних деталей и stack trace) |
| `503 Service Unavailable` | `Retry-After: 1` (и `Connection: close` при переполнении парсинга) | Исчерпан `MaxConcurrentParsing`, заполнена очередь, сервер останавливается или не готов (`/ready`); игра заморожена на время переноса на другого воркера либо барьер переноса не удалось поставить в очередь; воркер игры остановлен администратором; очередь воркера не пуста в момент остановки; идёт дамп или восстановление |

---

## 7. Синхронизированный игровой цикл, очередь и отказоустойчивость

### Intent Buffering + Tick Loop (параллельные ИИ без гонок)
1. Несколько ИИ-ботов отправляют `POST /command` (`Thrust`, `Rotate`, `Fire`) по HTTP **абсолютно параллельно**. Kestrel принимает запросы одновременно, `TokenBucketRateLimiter` проверяет каждого игрока независимо, а `HashRoutingTable` направляет команды одного `game_id` в одну партицию `PartitionedCommandQueue`.
2. `GameTickService` (`BackgroundService` на `PeriodicTimer`) каждые `Simulation:TickIntervalMilliseconds` ставит системную команду `Tick` в ту же партицию для каждого матча с `AutoTick = true`.
3. `CommandWorkerService` (один consumer на партицию, `SingleReader = true`) атомарно выполняет шаг симуляции в `GameSession`:
   * применяет намерения (спавн снарядов, повороты), двигает активные корабли и снаряды через `SpaceBattle.Lib.MoveCommand` (с топливом — как `MacroCommand` с сожжением топлива);
   * проверяет столкновения корабль-корабль (`CollisionMath.CollideCircleCircle`): разделение, упругий отскок и настраиваемый урон (`ShipCollisionDamage`, событие `collision`);
   * проверяет попадания через `SpaceBattle.Lib.CollisionMath.CollideCircleCircle`;
   * снимает HP, начисляет очки, фиксирует события (`fire`, `hit`, `destroyed`, `victory`) и определяет победителя;
   * публикует новый неизменяемый `GameStateSnapshot` в `volatile`-поле для lock-free чтения из `GET /games/{gameId}`.

### Backpressure, ошибки, отмена и Graceful Shutdown
* **Переполнение очереди:** `Reject` (сразу `503` + `Retry-After: 1`) или `Wait` (ожидание до `EnqueueTimeoutMilliseconds` или `RequestAborted`, затем `503`). Команды никогда не теряются молча.
* **Изоляция ошибок:** исключения в обработчике одной команды фиксируются в `ICommandStatusWriter` как `failed` с безопасным сообщением и структурированным логом; worker продолжает работу.
* **Отмена HTTP-запроса:** до записи в канал — обработка прерывается и команда не попадает в очередь; после записи — команда доводится worker-ом до конца независимо от HTTP-соединения.
* **Graceful Shutdown (`CommandWorkerService.StopAsync`):** `/ready` переводится в `503`, запись в каналы закрывается (`Complete()`), worker-ы дорабатывают буфер в пределах `ShutdownDrainTimeoutMilliseconds`, а оставшиеся команды извлекаются и помечаются как `cancelled`.
* **Ограничение памяти:** все in-memory структуры ограничены (`WorkerCount × CapacityPerWorker`, `RateLimit:MaxEntries`, `StatusStore:MaxEntries`).

---

## 8. 2D-визуализация и запуск дуэли двух ИИ

### Встроенная 2D-арена (`http://localhost:5080/`)
После запуска сервера откройте `http://localhost:5080/` в браузере. Панель отображает:
* статус `/health` и `/ready`, число worker-ов и пинг;
* 2D-арену на `<canvas>` (60 FPS с плавной интерполяцией между серверными тиками), корабли `player1` и `player2`, шлейфы, полоски HP, летящие торпеды и ударные волны взрывов;
* кнопку **«⚔️ Запустить дуэль 2 ИИ»** — запускает двух независимых параллельных async-ботов (`Alpha` и `Omega`), которые обмениваются `Thrust`, `Rotate` и `Fire`;
* кнопку **«⚡ Параллельный залп»** — отправляет одновременные `Thrust` и `Fire` от обоих игроков в одном такте;
* карточку **«Создание игры с файлом правил (txt → JSON)»** — выбор `.txt` файла правил
  (клиентская валидация JSON, шаблон кнопкой), участники, размер флота и автотики;
  созданная игра сразу выбирается активной (арена и селектор корабля переключаются на неё);
* селектор **«Корабль (ship_id)»** для ручного управления конкретным кораблём флота;
* отображение топлива (HUD и мини-полоски над кораблями), события `collision` /
  `out_of_fuel` / `cooldown` в журнале и взрывы столкновений на арене;
* кнопки проверки защит сервера (`429 Rate Limit`, `400`, `403`, `404`, `405`) и JSON-инспектор.

### Админ-панель (`http://localhost:5080/admin.html`)

Отображает данные `GET /admin/state` (автообновление 1 с). Вся навигация открывает новую
вкладку: кнопка **«На арену»** в шапке — `/`, кнопка **«Открыть бой»** в строке игры —
`/?game=<id>` (арена конкретной игры, текущее состояние боя).

* **Воркеры и очереди команд**: для каждого воркера — глубина очереди и заполненность,
  поступило/обработано/отклонено/ошибок, загруженность (busy time / uptime), время последней
  команды, состояние («работает» / «остановлен») и колонка **«Управление»**: красная кнопка
  **«Стоп»** (`POST /admin/workers/{partition}/stop`, тело `{"confirm": true}`, с
  подтверждением) или **«Запустить»** (`POST /admin/workers/{partition}/start`). «Стоп» недоступна
  с подсказкой, если воркер не пуст, на нём есть игры или он последний работающий.
* **Очередь игр**: строка на очередь каждого воркера — число игр, глубина, **пик глубины**
  (`peak_queue_depth`: текущая глубина между опросами успевает вернуться к нулю, поэтому
  «0/1024» в колонке заполнения — ещё не простой), заполненность, загрузка и состояние.
* **Игры по воркерам**: для каждой игры — воркер, статус, тик, auto-tick, топливо, участники и
  число кораблей, глубина очереди её воркера и миграция. В строке: **«Открыть бой»**, список
  воркеров с кнопкой **«Перенести»** (`POST /admin/games/{gameId}/migrate` на выбранного
  воркера; остановленные в списке недоступны) и красная кнопка **«Завершить игру»**
  (`POST /admin/games/{gameId}/force-end`, только у идущих игр, с подтверждением «Завершить игру
  <id>? Это действие необратимо.»). В заголовке — **«⬇ Скачать дамп»** (`POST /admin/dump` —
  массив игр сохраняется в файл `spacebattle-dump-<дата>.json`) и **«⬆ Восстановить из файла»**
  (`POST /admin/restore`, существующие игры не перезаписываются).
* **Журнал миграций** (`migrations`: откуда, куда, когда и за сколько миллисекунд).

### Внешний Python-клиент параллельных ИИ (`scripts/ai_battle_demo.py`)
Для демонстрации подключения двух внешних процессов к серверу оставьте открытой 2D-арену на `http://localhost:5080/` и выполните в отдельном терминале:

```bash
python scripts/ai_battle_demo.py
```

Скрипт запускает два параллельных потока (`ThreadPoolExecutor`), каждый из которых читает `GET /games/match-42`, вычисляет манёвр/упреждение и отправляет `POST /command`.

---

## 9. Сборка, запуск и тестирование

Требуется установленный **.NET 10 SDK**.

```bash
# Сборка всего решения
dotnet build Project.sln

# Запуск всех 423 модульных и интеграционных тестов (около 3 минут)
dotnet test Project.sln

# Запуск сервера (порт по умолчанию 5080)
dotnet run --project SpaceBattle.Server

# Переопределение параметров через CLI или переменные окружения
dotnet run --project SpaceBattle.Server -- --Server:Http:Port=5090 --Server:Workers:WorkerCount=4
Server__Http__Port=5090 Server__Queue__FullPolicy=Wait dotnet run --project SpaceBattle.Server
```

### Покрытие тестами (`SpaceBattle.Tests`)

| Тестовый файл | Проверяемые сценарии |
| :--- | :--- |
| `ServerIntegrationTests.cs` | `/health`, `/ready`, монотонные `ack` и `Location`, валидация JSON/игры/участника (`400`/`403`/`404`), `405`, `404`, лимит тела (`413`), таймаут чтения (`408`), per-player rate limit (`429`), лимит параллельного разбора (`503` + `Connection: close`), изоляция `500` |
| `ServerConfigurationTests.cs` | Применение пользовательских настроек ко всем компонентам (`KestrelServerOptionsSetup`, `MaxBodyBytes`, `WorkerCount`, `Queue`, `Simulation`), отказ запуска сервера на невалидных граничных значениях |
| `ServerCommandProcessingTests.cs` | Сквозное исполнение `Start`/`Move`/`Rotate`/`Stop` через `SpaceBattle.Lib`, строгий FIFO без перекрытий, выживаемость worker-а после ошибок, регистрация кастомного `IGameCommandHandler` (OCP), защита от дублей |
| `ServerQueueAndShutdownTests.cs` | Переполнение очереди при `Reject` и `Wait`, отмена HTTP до и после постановки в очередь, graceful drain при остановке и маркировка `cancelled` при истечении таймаута |
| `ServerArenaAndAiBattleTests.cs` | Параллельные команды `Thrust` и `Fire` от двух игроков + `Tick`, движение снарядов, попадание через `CollisionMath` и победа, авто-тики `GameTickService`, `POST /games` и `GET /games/{gameId}` |
| `TokenBucketRateLimiterTests.cs` | Burst-лимит, пополнение токенов, независимость игроков, вытеснение по TTL |
| `ServerKeysUnitTests.cs` | Ключи (`EntityKey`), таблица маршрутизации по хэшу, реестр и сессия по ключам, журнал миграций, обработчик и диспетчер переноса, правила спавна, лог latency миграции |
| `ServerKeysIntegrationTests.cs` | Ключи в `/command` и admin-эндпоинтах, зарезервированные имена, `/admin/state` с массивом `queues` (пик глубины — в нём, в `partitions` его нет) и миграциями, перенос туда и обратно, заморозка игры, отмена миграции, спавн-правила и их отказы |
| `ServerCommandProcessorTests.cs` | Собственные проверки `GameCommandProcessor` (неизвестная игра, чужой корабль, системные команды, карта обработчиков) |
| `ServerAdminOperationsUnitTests.cs` | Остановка/запуск партиции очереди (включая `force` и отмену команд), таблица маршрутизации с остановленными партициями, определение лидера и `ForceEnd`, чтение и валидация дампа (13 невалидных записей) |
| `ServerAdminOperationsTests.cs` | `force-end` (`404`, `200`, два `409`), остановка воркера (подтверждение, игры, `503` и `force`), миграция в остановленный воркер, дамп с блокировкой команд (`503`) и восстановление (пропуск существующих, отказы), страницы `/` и `/admin.html` |

---

## 10. Ограничения реализации и ADR

Сервер **не является production-ready** и предназначен для работы в рамках одного процесса:
* Реестр игр, очередь команд, хранилище статусов и rate limiter работают **in-memory** — данные теряются при перезапуске и не синхронизируются между несколькими экземплярами сервиса. Сохранить и вернуть игры можно вручную (`POST /admin/dump` до остановки, `POST /admin/restore` после старта); автоматического восстановления после сбоя и WAL нет.
* Аутентификация ограничена проверкой `username` по списку участников игры (без JWT/подписей и настройки HTTPS/TLS); административные эндпоинты (`/admin/*`) никак не защищены.
* Изменение параметров конфигурации требует перезапуска сервера.
* Перенос игры между воркерами (`POST /admin/games/{gameId}/migrate`) работает только внутри одного процесса; между серверами миграции нет.
* Остановленный администратором воркер остаётся остановленным до `POST /admin/workers/{partition}/start` или перезапуска сервера (состояние воркеров в памяти).

Архитектурные решения подробно зафиксированы в `docs/adr/`:
* `ADR-01-kestrel-http-boundary.md` — выбор Kestrel и HTTP-граница;
* `ADR-02-validation-chain.md` — порядок middleware и ранняя фильтрация;
* `ADR-03-token-bucket-parameters.md` — per-player token bucket с TTL и LRU;
* `ADR-04-configuration-and-startup-validation.md` — Options pattern и валидация при старте;
* `ADR-05-partitioned-bounded-queue-and-workers.md` — партиционированные ограниченные каналы и worker-ы;
* `ADR-06-command-status-contract-and-shutdown.md` — контракт `202 Accepted`, статусы команд и graceful shutdown;
* `ADR-07-solid-architecture-and-extensibility.md` — строгое соблюдение SOLID и ролевые интерфейсы;
* `ADR-08-realtime-tick-loop-and-parallel-ai.md` — синхронизированный игровой цикл (Tick Loop), боевая симуляция и параллельные ИИ;
* `ADR-09-fleets-rules-and-admin.md` — файлы правил, флотилия, физика только на тике, админ-панель;
* `ADR-10-keys-routing-table-and-migration.md` — ключи-хэши, таблица маршрутизации и перенос игр между воркерами;
* `ADR-11-worker-lifecycle-force-end-dump-restore.md` — остановка/запуск воркера, принудительное завершение игры, дамп и восстановление.