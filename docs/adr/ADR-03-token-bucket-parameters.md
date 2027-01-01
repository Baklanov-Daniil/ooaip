# ADR-03: Per-player token bucket

## Контекст

Ограничение должно быть независимым для каждого игрока, работать по монотонным часам и не допускать бесконечного роста таблицы в памяти.

## Рассматривали варианты

- глобальное ограничение на весь сервер;
- фиксированные окна;
- token bucket на `username` с TTL и LRU-вытеснением.

## Решили

Использовать `TokenBucketRateLimiter` (интерфейс `IRateLimiter`) с параметрами секции `Server:RateLimit`: `RefillPerSecond`, `BurstCapacity`, `MaxEntries`, `EntryTtlSeconds`. Время берётся из `limiter.TimeProvider.GetTimestamp()`, пополнение вычисляется непрерывно, устаревшие записи удаляются по TTL, а при переполнении вытесняется наименее недавно использованная запись.

## Где смотреть реализацию

`SpaceBattle.Server/RateLimiting/TokenBucketRateLimiter.cs`, `SpaceBattle.Server/Configuration/RateLimitOptions.cs`, `SpaceBattle.Server/appsettings.json`.
