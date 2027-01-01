# ADR-06: Asynchronous command status contract and graceful shutdown

## Контекст

Ответ `202 Accepted` подтверждает постановку команды в очередь, а не завершение игровой логики. Возвращать фиктивный `game_snapshot: {}` в момент приёма некорректно. Также нужно чётко определить поведение при остановке сервера и отмене HTTP-запроса клиентом.

## Рассматривали варианты

- блокировать HTTP-запрос до выполнения команды и возвращать `200 OK`;
- возвращать `202 Accepted` с `command_id` и предоставлять endpoint чтения статуса `GET /commands/{commandId}`.

## Решили

Сохранить асинхронную семантику `202 Accepted`. В ответе возвращаются `command_id`, `ack`, `routing_hash`, `status: "queued"`, `status_url` и заголовок `Location`. Актуальный статус (`queued`, `running`, `succeeded`, `failed`, `cancelled`) и снимок состояния корабля после выполнения доступны через `GET /commands/{commandId}` из ограниченного in-memory `InMemoryCommandStatusStore` (FIFO-вытеснение по `StatusStore:MaxEntries`).

Политики отмены и остановки:
- **Отмена HTTP до постановки в очередь:** запрос прерывается, команда не попадает в канал и удаляется из хранилища статусов.
- **Отмена HTTP после постановки в очередь:** команда уже принята сервером и дорабатывается фоновым worker-ом независимо от HTTP-соединения.
- **Остановка сервера (`StopAsync`):** `/ready` переводится в `503`, запись в очередь закрывается (`Complete()`), worker-ы дорабатывают накопленные команды в пределах `ShutdownDrainTimeoutMilliseconds`; по истечении таймаута выполняется отмена через `CancellationToken`, а оставшиеся необработанные команды помечаются как `cancelled`.

## Где смотреть реализацию

`SpaceBattle.Server/Contracts/`, `SpaceBattle.Server/CommandProcessing/InMemoryCommandStatusStore.cs`, `SpaceBattle.Server/Workers/CommandWorkerService.cs`, `SpaceBattle.Server/Middleware/CommandEndpointMiddleware.cs`.
