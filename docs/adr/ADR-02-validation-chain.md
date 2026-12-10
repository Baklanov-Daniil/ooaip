# ADR-02: Explicit validation chain

## Контекст

Входное сообщение должно проходить проверки в фиксированном порядке, ранние ошибки не должны создавать записи в rate limiter, а вспомогательные маршруты (`/health`, `/ready`, `/commands/{id}`) не должны попадать под проверки тела и JSON-схемы `POST /command`.

## Рассматривали варианты

- один обработчик с последовательностью `if`;
- ASP.NET Core middleware для каждого независимого этапа с фильтрацией по маршруту;
- внешний pipeline framework.

## Решили

Каждый этап реализован отдельным middleware в папке `SpaceBattle.Server/Middleware/`. Порядок в `Program.cs`:
1. `UnhandledExceptionMiddleware` — защита от утечки внутренних исключений и единый JSON-формат `500`/`413`;
2. `RequestStateMiddleware` — инициализация `RequestState`;
3. `ParsingConcurrencyMiddleware` — лимит параллельного разбора до чтения тела (`503`, `Retry-After: 1`, `Connection: close`);
4. `RequestBodyMiddleware` — ограничение размера тела (`413`) и таймаута чтения (`408`) с потоковым чтением;
5. `StrictJsonMiddleware` — строгая схема JSON с запретом лишних/дублирующихся полей и клонированием `args` (`400`);
6. `GameValidationMiddleware` — проверка существования игры (`404`);
7. `ParticipantValidationMiddleware` — проверка членства игрока до rate limiter (`403`);
8. `RateLimitMiddleware` — per-player token bucket (`429`, `Retry-After`);
9. `CommandEndpointMiddleware` — проверка метода (`405`), постановка в bounded queue (`202` / `503`).

## Где смотреть реализацию

`SpaceBattle.Server/Middleware/`, `SpaceBattle.Server/Program.cs`.

Игровые команды, принятые HTTP-границей, только добавляются в bounded queue. Изменение
позиции и разрешение столкновений выполняются worker-ом внутри `GameSession.StepTick`,
поэтому остановка auto-tick не позволяет HTTP-запросу обойти simulation step.
