# ADR-05: Partitioned bounded channels and background workers

## Контекст

Сервер должен не только принимать команды, но и реально исполнять их над игровыми сессиями. Для одной игры команды обязаны выполняться последовательно и без конкурентной мутации состояния, при этом разные игры должны обрабатываться параллельно, а потребление памяти очередью должно быть ограничено.

## Рассматривали варианты

- одна неограниченная `Channel<T>` с пулом конкурирующих worker-ов и блокировками `lock`/`SemaphoreSlim` на каждую игру;
- ручное создание потоков (`Thread`) на каждую игру;
- партиционированная ограниченная очередь (`WorkerCount` штук `Channel.CreateBounded<QueuedCommand>`) + `BackgroundService` с одним async-потребителем на партицию.

## Решили

Использовать `PartitionedCommandQueue` (`WorkerCount` ограниченных каналов с `SingleReader = true`, `CapacityPerWorker`) и `HashRoutingTable` (детерминированный FNV-1a хэш `gameId -> partition`). `CommandWorkerService` (`BackgroundService`) запускает по одной асинхронной задаче чтения на партицию.

Это гарантирует:
- строгий FIFO-порядок и отсутствие гонок для всех команд одного `gameId` без ручных локов в доменной логике;
- параллельную обработку разных игр;
- предсказуемый backpressure через `Queue:FullPolicy` (`Reject` -> немедленный `503`, `Wait` -> ожидание до `EnqueueTimeoutMilliseconds`, затем `503`);
- изоляцию ошибок: сбой одной команды логируется, фиксируется как `failed` и не останавливает worker.

## Где смотреть реализацию

`SpaceBattle.Server/Queues/`, `SpaceBattle.Server/Workers/CommandWorkerService.cs`, `SpaceBattle.Server/Routing/HashRoutingTable.cs`.
