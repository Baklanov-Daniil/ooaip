# ADR-04: Structured Options pattern and startup validation

## Контекст

Ранее настройки регистрировались двойным способом (`Configure<ServerOptions>` и ручной снимок `AddSingleton(options)`), значения не валидировались при старте, а невалидные параметры могли приводить к сбоям уже во время обработки запросов.

## Рассматривали варианты

- плоский класс настроек без валидации;
- `IOptionsMonitor<T>` с обещанием горячей перезагрузки;
- структурированные `IOptions<ServerOptions>` с `IValidateOptions<ServerOptions>` и `.ValidateOnStart()`.

## Решили

Выбрать единый способ — стандартный Options pattern ASP.NET Core (`AddOptions<ServerOptions>().BindConfiguration("Server").ValidateOnStart()` + `ServerOptionsValidator`). Параметры сгруппированы по смыслу (`Http`, `Workers`, `Queue`, `RateLimit`, `Routing`, `StatusStore`) и поддерживают переопределение через `appsettings.json`, переменные окружения (`Server__Http__Port`), аргументы командной строки и тестовую конфигурацию.

Горячая перезагрузка (`IOptionsMonitor`) осознанно не заявляется, поскольку число партиций очереди, пул worker-ов, Kestrel listener и параметры token bucket фиксируются при старте. Изменение конфигурации применяется после рестарта сервера.

## Где смотреть реализацию

`SpaceBattle.Server/Configuration/`, `SpaceBattle.Server/Program.cs`.
