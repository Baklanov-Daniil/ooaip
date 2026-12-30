# SpaceBattle (`ooaip`)

## Команда

### 5 семестр
- Бакланов Даниил Леонидович
- Белогривцев Андрей Дмитриевич
- Мартын Артём Александрович

### 4 семестр
- Бакланов Даниил Леонидович
- Белогривцев Андрей Дмитриевич
- Мартын Артём Александрович
- Киснер Анастасия Евгеньевна

---

## Архитектура решения

- `SpaceBattle.Lib` — игровая библиотека (`.NET 10`): базовые типы (`Vector`, `Angle`), команды (`MoveCommand`, `RotateCommand`, `NullCommand`, `DelegateCommand`, `FireCommand`, `MacroCommand`), коллизии, IoC-стратегии.
- `SpaceBattle.Server` — HTTP-сервер на ASP.NET Core / Kestrel (`.NET 10`), принимающий игровые команды, валидирующий их, ставящий в ограниченную партиционированную очередь и исполняющий их в фоновых worker-ах поверх `SpaceBattle.Lib`.
- `SpaceBattle.Tests` — модульные и интеграционные тесты xUnit.

### Путь обработки команды

```text
HTTP POST /command
  -> UnhandledExceptionMiddleware        (единый JSON 500/413, защита от утечки деталей)
  -> RequestStateMiddleware              (инициализация RequestState)
  -> ParsingConcurrencyMiddleware        (ограничение параллельного разбора -> 503 + Connection: close)
  -> RequestBodyMiddleware               (лимит тела -> 413, таймаут чтения -> 408)
  -> StrictJsonMiddleware                (строгая схема JSON, клонирование args -> 400)
  -> GameValidationMiddleware            (существование игры -> 404)
  -> ParticipantValidationMiddleware     (участие игрока в игре -> 403)
  -> RateLimitMiddleware                 (per-player token bucket -> 429 + Retry-After)
  -> CommandEndpointMiddleware           (генерация command_id + ack + routing_hash, постановка в очередь -> 202 / 503)
  -> PartitionedCommandQueue             (WorkerCount ограниченных Channel<QueuedCommand>)
  -> CommandWorkerService                (BackgroundService: 1 async-worker на партицию)
  -> GameCommandProcessor                (диспетчеризация в IGameCommandHandler -> SpaceBattle.Lib)
  -> InMemoryCommandStatusStore          (фиксация статуса: queued -> running -> succeeded/failed/cancelled)
```

---

## Структура сервера

Сервер разбит на слои с одной ответственностью у каждого каталога:

| Каталог | Ответственность |
| :--- | :--- |
| `Contracts` | DTO и типы HTTP/API: запросы, ответы, снимки арены, дампы, статусы команд. |
| `Configuration` | `ServerOptions`, декларативный валидатор, парсер правил игры и адаптация правил в `EffectiveGameRules`. |
| `Games` | Домен партии: `GameSession` (частичные файлы: состояние, симуляция, коллизии, персистентность), реестр игр, корабли, снаряды, дамп/восстановление. |
| `CommandProcessing` | Парсер аргументов, процессор команд, стратегия обработчиков (`IGameCommandHandler`), системные команды и журнал. |
| `Queues` | Ограниченная партиционированная очередь, политика заполнения, диагностика глубины. |
| `Workers` | Фоновые обработчики партиций и тиковая служба, диагностика загруженности. |
| `Routing` | Хэш-таблица маршрутизации `game_id -> partition` и ключи сущностей. |
| `RateLimiting` | Token-bucket лимитер на игрока. |
| `Health` | Готовность воркеров и состояние обслуживания (дамп/восстановление). |
| `Middleware` | Конвейер HTTP: лимиты тела, строгий JSON, валидация игры/игрока, rate limit, постановка команды. |
| `Hosting` | Composition Root (`ServerHost`) и прикладные службы: `GameQueryService`, `GameCommandService`, `WorkerAdminService`, `ServerLifecycleService`, `AdminProtocol`. |
| `Controllers` | Тонкие HTTP-адаптеры: только маршрутизация и преобразование `ApiOperationResult` в ответ. |

Прикладные службы разделены по сценариям (SRP): чтение состояния, выполнение игровых
команд, административные операции с воркерами и жизненный цикл сервера. Контроллеры
зависят только от нужной им службы (ISP), а сервисы — от интерфейсов домена (DIP).

---

---

## Запуск и тестирование

Требуется установленный **.NET 10 SDK**.

```bash
# Сборка решения
dotnet build Project.sln

# Запуск всех тестов
dotnet test Project.sln

# Запуск HTTP-сервера (порт по умолчанию: 5080)
dotnet run --project SpaceBattle.Server

# Пример переопределения параметров через аргументы или переменные окружения
dotnet run --project SpaceBattle.Server -- --Server:Http:Port=5090 --Server:Workers:WorkerCount=4
Server__Http__Port=5090 Server__Queue__FullPolicy=Wait dotnet run --project SpaceBattle.Server
```

---

## Конфигурация (`SpaceBattle.Server/appsettings.json`)

Все параметры считываются через стандартный Options pattern ASP.NET Core (`IOptions<ServerOptions>`) и валидируются при запуске (`ValidateOnStart`). При некорректной конфигурации сервер завершает старт с ошибкой `OptionsValidationException` / `InvalidOperationException`. Изменения конфигурации применяются после рестарта сервера.

| Параметр | По умолчанию | Ограничение | Назначение |
| :--- | :--- | :--- | :--- |
| `Server:Http:Port` | `5080` | `1..65535` | TCP-порт Kestrel |
| `Server:Http:MaxBodyBytes` | `65536` | `> 0` | Максимальный размер тела запроса в байтах |
| `Server:Http:ReadTimeoutMilliseconds` | `2000` | `> 0` | Таймаут чтения тела запроса (мс) |
| `Server:Http:MaxConcurrentParsing` | `64` | `> 0` | Максимум одновременных запросов в разборе |
| `Server:Workers:WorkerCount` | `8` | `> 0` | Количество партиций очереди и фоновых worker-ов |
| `Server:Workers:ShutdownDrainTimeoutMilliseconds` | `5000` | `> 0` | Таймаут доработки очереди при остановке сервера (мс) |
| `Server:Queue:CapacityPerWorker` | `1024` | `> 0` | Вместимость ограниченного канала на один worker |
| `Server:Queue:FullPolicy` | `Reject` | `Reject` \| `Wait` | Политика при заполнении очереди |
| `Server:Queue:EnqueueTimeoutMilliseconds` | `500` | `> 0` | Максимальное ожидание свободного слота при `FullPolicy=Wait` (мс) |
| `Server:RateLimit:RefillPerSecond` | `2.0` | `> 0` (конечное) | Скорость пополнения токенов игрока в секунду |
| `Server:RateLimit:BurstCapacity` | `5.0` | `>= 1.0` (конечное) | Максимальный burst-запас токенов игрока |
| `Server:RateLimit:MaxEntries` | `10000` | `> 0` | Максимум записей игроков в rate limiter (LRU-вытеснение) |
| `Server:RateLimit:EntryTtlSeconds` | `3600` | `> 0` | TTL неактивной записи в rate limiter (сек) |
| `Server:Routing:Algorithm` | `Hash` | `Hash` | Алгоритм маршрутизации `game_id` в партицию |
| `Server:StatusStore:MaxEntries` | `10000` | `> 0` | Максимум хранимых статусов команд в памяти (FIFO-вытеснение) |

---

## HTTP API

По умолчанию в in-memory реестре предзагружен демонстрационный матч `match-42` с участниками `player1` и `player2`.

### `POST /command`

Тело запроса (строгий JSON без лишних и дублирующихся полей):

```json
{
  "username": "player1",
  "game_id": "match-42",
  "command": {
    "type": "Move",
    "args": { "speed": 4, "angle": 315 }
  }
}
```

Поддерживаемые типы команд (`command.type`):
- `Start` — активирует корабль, опционально задавая `speed` (модуль) и `angle` (градусы, 0° — +X);
- `Move` — записывает намерение движения, опционально задавая `speed` и `angle`;
- `Thrust` — задаёт модуль скорости и её направление через `speed`/`angle`;
- `Rotate` — выполняет `SpaceBattle.Lib.RotateCommand`, опционально задавая `delta` (в восьмых долях) или `numerator`/`denominator`;
- `Stop` — останавливает корабль и обнуляет скорость;
- `NoOp` — выполняет `SpaceBattle.Lib.NullCommand`.

Для обратной совместимости `velocity: [dx, dy]` и пара `dx`/`dy` также принимаются как
старый декартов формат; для новых клиентов используйте `speed` + `angle`.

Ответ `202 Accepted` (заголовок `Location: /commands/{command_id}`) подтверждает **только приём и постановку в очередь**, а не завершение команды:

```json
{
  "command_id": "a1b2c3d4...",
  "ack": 1,
  "routing_hash": 3,
  "status": "queued",
  "status_url": "/commands/a1b2c3d4..."
}
```

Ошибки возвращаются в едином формате `{"error": "..."}` с кодами:
- `400 Bad Request` — нарушение строгой JSON-схемы;
- `403 Forbidden` — игрок не является участником указанной игры;
- `404 Not Found` — игра, команда или маршрут не найдены;
- `405 Method Not Allowed` — неверный HTTP-метод для `/command` (с заголовком `Allow: POST`);
- `408 Request Timeout` — истёк таймаут чтения тела запроса;
- `413 Payload Too Large` — превышен `MaxBodyBytes`;
- `429 Too Many Requests` — превышен rate limit игрока (с заголовком `Retry-After`);
- `503 Service Unavailable` — исчерпан лимит разбора (`Connection: close`), очередь заполнена или сервер останавливается (с `Retry-After: 1`);
- `500 Internal Server Error` — непредвиденная внутренняя ошибка без раскрытия деталей исключения.

### `GET /commands/{commandId}`

Возвращает актуальный статус команды (`queued`, `running`, `succeeded`, `failed`, `cancelled`), возможную ошибку `error` и снимок состояния корабля `result` после выполнения.

### `GET /health` и `GET /ready`

- `GET /health` — `200 OK` (`{"status":"ok"}`), подтверждает доступность HTTP-процесса.
- `GET /ready` — `200 OK` (`status: "ready"`), когда фоновые worker-ы запущены и очередь принимает команды; `503 Service Unavailable` (`status: "not_ready"`) при остановке.

---

## Политики надёжности

- **Упорядочивание и синхронизация:** `HashRoutingTable` (FNV-1a) всегда направляет команды одного `game_id` в одну партицию, которую читает один worker. Команды одной игры выполняются строго в FIFO-порядке без конкурентных мутаций состояния.
- **Ключи и маршрутизация:** игра и игроки регистрируются под 64-битным хэшем имени (ключ `g.<16 hex>` / `u.<16 hex>`, `Routing/EntityKey.cs`); снимок игры отдаёт `game_key` и `user_keys`, и клиент шлёт ключи вместо имён. Воркер, на котором работает игра, хранится в таблице маршрутизации «хэш игры → partition» (`Routing/HashRoutingTable.cs`), поэтому игру можно перенести на другого воркера без рестарта (`POST /admin/games/{gameId}/migrate`: заморозка → барьер в очереди → переключение строки; на время заморозки команды получают `503` + `Retry-After: 1`).
- **Заполнение очереди:** при `Reject` сервер сразу возвращает `503`, при `Wait` — ждёт освобождения места до `EnqueueTimeoutMilliseconds` (или отмены клиента), затем возвращает `503`. Команды не отбрасываются молча.
- **Изоляция ошибок:** ошибка доменной команды или исключение в обработчике помечает только эту команду как `failed`, пишется в структурированный лог с `CommandId` и `GameId` и не останавливает worker.
- **Отмена HTTP-запроса:** отмена до записи в канал прерывает приём команды; после успешной постановки в очередь команда гарантированно обрабатывается worker-ом независимо от статуса HTTP-соединения.
- **Остановка сервера:** `/ready` переключается в `503`, каналы закрываются для записи, worker-ы дорабатывают буфер в пределах `ShutdownDrainTimeoutMilliseconds`, а необработанные команды после таймаута помечаются как `cancelled`.
- **Остановка одного воркера:** остановить можно только пустой воркер без игр (`409`, пока на нём есть игры; `503`, пока в очереди есть команды), и только не последний работающий. Новые игры на остановленную партицию не попадают; команды для игр остановленного воркера получают `503` + `Retry-After: 1`. Остальные воркеры работают как раньше.
- **Дамп и восстановление:** на время `POST /admin/dump` или `POST /admin/restore` сервер переходит в окно обслуживания: `/command` отвечает `503` + `Retry-After: 1`, состояние окна видно в `GET /admin/state` (`maintenance`). Восстановление валидирует каждую запись и не перезаписывает существующие игры.

---

## Известные ограничения

Сервер **не является production-ready**:
- Реестр игр (`InMemoryGameRegistry`), очередь команд (`PartitionedCommandQueue`), статусы команд (`InMemoryCommandStatusStore`) и rate limiter (`TokenBucketRateLimiter`) работают **in-memory** — состояние теряется при перезапуске и не синхронизируется между несколькими инстансами. Сохранить и вернуть игры можно только вручную: `POST /admin/dump` до остановки и `POST /admin/restore` после старта (статусы команд и лимиты в дамп не входят).
- Аутентификация и авторизация ограничены проверкой поля `username` по списку участников игры (нет токенов/подписей/TLS-терминации).
- Поддерживается базовый набор команд (`Start`, `Move`, `Rotate`, `Stop`, `NoOp`); добавление новых команд выполняется через реализацию `IGameCommandHandler` и регистрацию в DI без изменения `GameCommandProcessor`.
- Изменение конфигурации требует перезапуска процесса.
- Перенос игры между воркерами работает только внутри одного процесса (общая память); миграции между серверами, постоянный журнал и откат переноса не реализованы.

### Визуальная 2D-арена и дуэль двух параллельных ИИ

После запуска `dotnet run --project SpaceBattle.Server` откройте в браузере **`http://localhost:5080/`** — сервер отдаёт интерактивную 2D-арену (`SpaceBattle.Server/wwwroot/index.html`) с:
- кнопкой **«⚔️ Запустить дуэль 2 ИИ»** (два независимых параллельных async-агента сражаются через `POST /command` и `GET /games/{gameId}`);
- кнопкой **«⚡ Параллельный залп»** (одновременные `Thrust` + `Fire` от обоих игроков; позиции идущего боя
  не трогает — сброс арены только для законченного боя или игры без расставленных кораблей);
- ручным управлением кораблями, полосками HP, анимацией торпед, взрывами при попаданиях (`CollisionMath.CollideCircleCircle`) и проверкой всех защит сервера (`400`, `403`, `404`, `405`, `429`).
ИИ-агент ведёт весь флот игрока: за шаг он обходит все живые корабли (поворот → тяга → залп).

Также в репозитории есть внешний клиент двух параллельных ИИ-агентов на Python (только стандартная библиотека, без `pip install`):

```bash
python scripts/ai_battle_demo.py
```

Новые HTTP endpoints арены:
- `GET /games` и `GET /games/{gameId}` — lock-free снимок состояния арены (корабли, HP, снаряды, события, тик, победитель);
- `POST /games` — создание нового матча (`game_id`, `participants`, `auto_tick`, `arena_spawn`);
- `POST /games/{gameId}/reset` — сброс позиций/HP и запуск/остановка авто-тиков;
- `POST /games/{gameId}/simulation/start` и `/stop` — управление `GameTickService` для матча;
- `POST /games/{gameId}/tick` — ручной шаг симуляции;
- `POST /admin/games/{gameId}/migrate` — перенос игры на другого воркера (`{"partition": n}`);
- `POST /admin/games/{gameId}/force-end` — принудительное завершение игры (`200 {"status":"finished","winner","tick"}`; `404`, `409` — уже завершена или переносится);
- `POST /admin/workers/{partition}/stop` и `/start` — остановка и запуск одного воркера (только без игр и с пустой очередью; тело остановки `{"confirm": true}`);
- `POST /admin/dump` и `POST /admin/restore` — дамп всех игр (JSON-массив) и восстановление из него (`{"restored_games": n, "skipped_existing": m}`);
- `GET /admin/state` — состояние воркеров, очереди (глубина, пик, загрузка), игры по партициям и журнал переносов (панель `/admin.html`).

В `game_id` и `username` можно передавать ключи (`game_key`, `user_keys` из снимка игры) вместо имён. Арену конкретной игры открывает адрес `/?game=<game_id>`.

Подробные архитектурные решения и соблюдение SOLID зафиксированы в `docs/adr/ADR-01` .. `ADR-11`.
