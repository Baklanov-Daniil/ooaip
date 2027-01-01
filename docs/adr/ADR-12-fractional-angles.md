# ADR-12: Угол как точная дробь a/b

Дата: 15.12.2026 | Статус: Принято

## Контекст

`SpaceBattle.Lib.Angle` уже хранил угол как числитель/знаменатель, но конструктор не
нормализовал дробь (2/4 и 1/2 — разные значения для `Equals`/hash), а потребитель огня
`FireCommandHandler.VelocityFromAngle` получал числа через `ToString().Split('/')` —
парсинг собственного строкового представления. Правила принимали только 8 дискретных
направлений "0/8".."7/8". Требование правок 15.12 §1.1: хранить a/b, не вычислять
double для хранения, нормализовать GCD.

## Рассматривали варианты

1. **Хранить double/float** — прямо запрещено ТЗ: накопление ошибок округления при
   суммировании поворотов.
2. **Нормализовать при чтении (лениво)** — дробь в памяти остаётся неупрощённой,
   `Equals`/`GetHashCode` несимметричны, дампы пухнут.
3. **Нормализовать при записи (в конструкторе)** — любое место, создающее угол
   (парсер, дамп, сумма), автоматически получает каноническую форму.

## Решили

Нормализация GCD в конструкторе `Angle(int, int)` (рекомендация §5 Риска 1: «нормализовывать
при записи, не хранить неупрощённые дроби»). `operator+` уже редуцировал сумму — теперь
редукция идёт раньше, и слагаемые тоже канонические. Публичные `Numerator`/`Denominator`
открывают точные значения без строк; `ToRadians()` — единственное место приближения
(только для тригонометрии выстрела). Снапшот корабля несёт `angle_num`/`angle_den`
(legacy-строка `angle` сохранена для старых клиентов — код не удаляется). Парсер правил
принимает любые дроби "a/b" (a ≥ 0, b > 0), dump пишет `spawn_angle_num`/`spawn_angle_den`
и читает legacy `spawn_angle_steps` как n/8.

## Где смотреть реализацию

* `SpaceBattle.Lib/DataType/Angle.cs` — конструктор с GCD, `Numerator`, `Denominator`, `ToRadians`.
* `SpaceBattle.Server/CommandProcessing/Handlers/FireCommandHandler.cs` — `VelocityFromAngle`.
* `SpaceBattle.Server/Contracts/GameArenaContracts.cs` — `angle_num`/`angle_den` снапшота.
* `SpaceBattle.Server/Configuration/GameRulesParser.cs` — `TryGetOptionalAngle`.
* `SpaceBattle.Server/Contracts/GameDumpContracts.cs` — `spawn_angle_num`/`spawn_angle_den` + legacy-поле.
