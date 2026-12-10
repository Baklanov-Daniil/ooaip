# CHANGELOG — правки по `правки.md`

Все четыре пункта из `правки.md` реализованы и закрыты интеграционными тестами
(`SpaceBattle.Tests/ServerFixesTests.cs`; итог: 187 тестов, статус см. в ревью).

## 0) Стабилизация CI: два нестабильных теста на .NET 10

Оба флаки воспроизводились локально (до правок ~70% полных прогонов красные) и имели
общую природу — **изменения семантики фреймворка в .NET 10**, на которые опиралась
тестовая логика. Подтверждено декомпиляцией `Microsoft.AspNetCore.Mvc.Testing` и
`Microsoft.Extensions.Hosting` (runtime 10.0.15).

1. `ServerConfigurationTests.InvalidConfigurationPreventsServerStartup` падал с
   `ObjectDisposedException` вместо `OptionsValidationException`. Корень: в deferred-host
   механизме `WebApplicationFactory` тестовый поток читает `host.Services` внутри
   `DeferredHost.StartAsync` в гонке с entry-point потоком, который при упавшем старте
   выполняет `finally { host.Dispose(); }` (из `HostingAbstractionsHostExtensions.RunAsync`).
   Фреймворковый дефект, не исправлен вплоть до Mvc.Testing 10.0.15.
2. `ServerQueueAndShutdownTests.GracefulShutdownDrains...` падал на
   `Assert.True(readiness.WorkersRunning)` сразу после `StartAsync`. Корень: в .NET 10
   `BackgroundService.StartAsync` запускает `ExecuteAsync` через `Task.Run` —
   синхронная часть (включая `MarkWorkersRunning`) больше не выполняется до возврата
   из `StartAsync`, как было в .NET 8/9.

Исправления (без изменения продукта, только тестовая инфраструктура):

* Новый `CapturingLoggerProvider` (SpaceBattle.Tests): хост логирует реальную причину
  упавшего старта («Hosting failed to start» + исключение) **до** dispose, поэтому
  стартовые тесты теперь детерминированно проверяют причину провала по захваченным
  логам в обоих исходах гонки (включая ODE-исход). Регистрируется через уже
  существующую точку расширения `CustomConfigServerFactory(configureTestServices)` —
  фабрика не менялась (OCP).
* Тесты «invalid config prevents startup» принимают оба внешних исхода гонки
  (`OptionsValidationException`/`InvalidOperationException` либо `ObjectDisposedException`),
  но обязательный ассерт по логам гарантирует, что старт был отказан именно валидацией —
  семантика теста не ослаблена.
* Drain-тест ждёт сигнал готовности (`WaitUntilTrueAsync`, по стилю соседнего
  `WaitForStoreStatusAsync`) вместо предположения о синхронном старте воркеров.
* CI-workflow: `actions/setup-dotnet` закреплён на `10.0.x` (был `9.0.x` — сборка
  net10.0 работала только на предустановленном SDK образа).

Верификация: 30 стресс-прогонов (10 полных, 6+6 одиночных по бывшим флаки, 8 полных
под CPU-нагрузкой) — все зелёные, 187/187.


## 1) Файл правил при создании игры (txt → JSON → правила объектов)

* `POST /games` принимает необязательное поле `rules` — текст загруженного `.txt` файла
  (браузер читает файл и отправляет его содержимое).
* Схема правил: `tick.interval_ms`, `arena.half_width/half_height`,
  `ship.initial_hp/fire_cooldown_ticks`, `projectile.speed/damage/ttl_ticks`,
  `fuel.enabled/initial/burn_per_move`, `ship_collision_damage` и переопределения
  **по каждому объекту** в `objects: { "<ship_id>": { initial_hp, fuel } }`.
* Парсер: `Configuration/GameRulesParser.cs` — строгая валидация (неизвестные свойства и
  неверные значения → HTTP 400).
* Адаптер правил: `Games/GameRulesAdapter.cs` — превращает разобранный файл +
  глобальные `Server:Simulation`-дефолты в `GameSessionSpec` с эффективными правилами
  для каждого корабля (объектная секция > общая секция > дефолт). Пример файла:
  `docs/rules/example-rules.txt`.
* Топливо: при `fuel.enabled = true` движение на тике выполняется как
  `MacroCommand([MoveCommand, сжигание топлива])` — корабль не может двигаться, не заплатив
  топливо; пустой бак = событие `out_of_fuel` и остановка движения (это режим «игра с
  топливом / без»).
* Интервал тиков берётся из правил игры (per-game), `GameTickService` тикает каждую игру
  по своему расписанию.
* В веб-интерфейсе: карточка «Создание игры с файлом правил» — выбор `.txt` файла,
  предпросмотр/правка текста, клиентская валидация JSON.

## 2) Админ-панель

* Новый эндпоинт `GET /admin/state`: воркеры (партиции), глубина очереди и её ёмкость,
  поступило/обработано/отклонено/ошибок, загруженность (busy time / uptime), время
  последней команды; список всех игр с их партицией (FNV-1a), статусом, тиком, auto-tick,
  топливом, участниками и числом кораблей.
* Новая страница `http://localhost:5080/admin.html` (автообновление 1 с) с таблицами
  воркеров и игр; кнопка «Открыть бой» ведёт на `/index.html?game=<id>` — арену,
  привязанную к конкретной игре (текущее состояние боя).
* Диагностика: `Queues/ICommandQueueDiagnostics` (реализована `PartitionedCommandQueue`)
  и `Workers/WorkerDiagnosticsState` (отчёты из `CommandWorkerService`).

## 3) Веб-интерфейс и физика

* **3.1 Ручные команды больше не выполняются «мимо» игрового цикла.** `Move`/`Rotate`/`Fire`
  теперь записывают *намерения* на корабле; единственное место изменения физики —
  `GameSession.StepTick` (как и для `Thrust`): выстрелы спавнятся на позиции корабля,
  затем поворот, затем движение, затем коллизии. Границы арены соблюдаются при любой
  скорости (плюс команды ограничены `CollisionMath.MAX_VEL`), улететь за край площадки
  невозможно — покрыто тестом `ManualMoveWaitsForTickAndCannotLeaveArena`.
* **3.2 Заморозка.** При остановленных тиках (`simulation/stop` или ручной режим без
  `tick`) поступающие команды ставятся в очередь игры и лежат там как намерения до
  «разморозки» (следующий тик применяет всё атомарно) — тест
  `CommandsAreBufferedWhileSimulationIsStopped`.
* **3.3 Коллизия корабль-корабль.** На каждом тике для всех пар живых кораблей
  проверяется столкновение (`CollisionMath.CollideCircleCircle`, swept-проверка):
  разделение (нельзя накладывать корабли друг на друга), упругий отскок
  (обмен нормальными компонентами скоростей) и настраиваемый урон
  (`Server:Simulation:ShipCollisionDamage` / `ship_collision_damage`, 0 = без урона) —
  тест `ShipToShipCollisionBouncesAndDamagesBothShips`, событие `collision` в ленте.

## 4) Флотилия

* `POST /games` принимает `fleet` (`{"player1": 2, "player2": 3}`) или `fleet_size`
  (всем участникам; максимум 8). Корабли: `player1` (основной), `player1-2`,
  `player1-3`, ...
* Команды принимают необязательный аргумент `ship_id`: команда адресуется конкретному
  кораблю; без него — основному кораблю игрока (обратная совместимость: все старые
  клиенты работают). Чужой корабль адресовать нельзя (понятная ошибка).
* Победа считается по участникам: игрок в матче, пока жив хотя бы один его корабль.
* Снапшоты содержат `ship_id` у каждого корабля; UI рисует флот (цвет по участнику,
  подпись `ship_id`), есть селектор корабля для ручного управления.

## Прочее

* `Move` семантически изменён (осознанно): теперь это намерение движения, применяемое на
  тике (фактически `Thrust` + активация), а не мгновенный «телепорт» мимо игрового цикла.
* Тесты: обновлены `ServerCommandProcessingTests` (тиковая семантика), добавлен
  `ServerFixesTests.cs` (7 новых сценариев: границы арены, заморозка, коллизия, флот,
  правила+топливо, невалидные правила, админ-стейт), обновлены конструкторы в
  `ServerQueueAndShutdownTests`.
* Архитектурное решение зафиксировано в `docs/adr/ADR-09-fleets-rules-and-admin.md`.

## 5) Порог покрытия 90% и баг строгих парсеров (CI `Coverage comment`)

Шаг `bibipkins/dotnet-test-reporter` в CI падал с `Error: Coverage Failed`: суммарное
покрытие было **88.53%** при пороге **90%** (`.github/workflows/ci.yml`,
`coverage-threshold: 90`). Раньше этот шаг не выполнялся, потому что пайплайн умирал
раньше — на нестабильных тестах из раздела 0.

Исправление — честное, без занижения порога: покрытие поднято до **94.04%**
(branch coverage 84.3%) за счёт новых детерминированных юнит-тестов
(`SpaceBattle.Tests/ServerRulesAndParsingTests.cs`, 79 тестов, без хоста и HTTP):

* `GameRulesParser` — полный happy-path по всем секциям и все ветки отказов
  (пустой файл, невалидный JSON, не-объект, неизвестные свойства, плохие значения
  каждой секции, невалидные objects-оверрайды);
* `JsonCommandArgumentParser` — все четыре метода по всем веткам
  (velocity/direction из массива и dx/dy, delta и numerator/denominator, ship_id);
* `ServerOptionsValidator` — дефолты проходят, отсутствующие секции и все
  невалидные значения конфигурации отбиваются;
* обработчики `Fire`/`Thrust`/`Move`/`Rotate` — ветки отказа (уничтоженный корабль,
  кулдаун, нулевое направление, кривые аргументы) и clamp скорости к `MAX_VEL`.

Попутно новые тесты вскрыли **реальный баг**: `JsonElement.TryGetInt32` бросает
`InvalidOperationException` (а не возвращает `false`), если в JSON пришла строка
вместо числа. То есть rules-файл `{"tick": {"interval_ms": "fast"}}` или команда
`{"dx": 1, "dy": "two"}` роняли запрос необработанным исключением (500) вместо
валидационной ошибки (400). Исправлено безопасной обёрткой
`TryGetInt32Value` (проверка `ValueKind == Number` перед `TryGetInt32`) в
`GameRulesParser` и `JsonCommandArgumentParser` — юзерский ввод теперь всегда
получает осмысленную 400-ю ошибку с текстом проблемы.

