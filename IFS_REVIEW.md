# Ревью условий C# в ooaip, ветка `devtest`

В коммите `fab46b0` Roslyn разобрал все 189 отслеживаемых файлов `.cs`. Подсчёт включает `else if` как вложенный оператор. Шаблонные условия в строках, `switch`, `??` и `?.` в таблицу не входят.

| Проект | Файлы `.cs` | `if` | Тернарные выражения |
|---|---:|---:|---:|
| `SpaceBattle.Lib` | 43 | 19 | 6 |
| `SpaceBattle.Server` | 98 | 396 | 81 |
| `SpaceBattle.Tests` | 48 | 23 | 3 |
| **Всего** | **189** | **438** | **90** |

## Ревью операторов `if`

Разобраны все **438** операторов C#. Рекомендация — **429 оставить**, **9 можно убрать**. Близкие по смыслу проверки собраны в одной строке таблицы, при этом каждый оператор имеет свою ссылку на исходник. Удаление оператора допускает сохранение проверки в виде прямого булева выражения или стандартной операции.

### Оставить в библиотеке

| № | Место | Что защищает условие |
|---|---|---|
| 1 | [Vector.cs:29](SpaceBattle.Lib/DataType/Vector.cs#L29) | Сложение определено для векторов одной размерности. Удаление проверки привело бы к игнорированию лишних координат справа или к выходу за границы массива вместо `ArgumentException`. |
| 2 | [Vector.cs:42](SpaceBattle.Lib/DataType/Vector.cs#L42) | У оператора равенства два `null` равны, один `null` даёт `false`. Эта проверка явно описывает контракт оператора перед сравнением координат. |
| 3 | [Angle.cs:8](SpaceBattle.Lib/DataType/Angle.cs#L8) | Нулевой знаменатель недопустим. Конструктор сразу отклоняет такое значение с `ArgumentException`. |
| 4 | [PrepareAndSaveCollision.cs:23](SpaceBattle.Lib/Collision/PrepareAndSaveCollision.cs#L23) | Отрезок нулевой длины вырождается в точку. В этом случае нужна дистанция до точки, а проекция на отрезок потребовала бы деления на ноль. |
| 5 | [PrepareAndSaveCollision.cs:48](SpaceBattle.Lib/Collision/PrepareAndSaveCollision.cs#L48) | При первом попадании в пределах радиуса можно закончить перебор положений круга. Явный ранний выход хорошо читается внутри существующего цикла. |
| 6 | [PrepareAndSaveCollision.cs:58](SpaceBattle.Lib/Collision/PrepareAndSaveCollision.cs#L58) | Прямоугольники уже пересекаются или касаются в начальный момент. Расчёт времени входа ниже может дать отрицательное время и пропустить этот случай. |
| 7 | [PrepareAndSaveCollision.cs:63](SpaceBattle.Lib/Collision/PrepareAndSaveCollision.cs#L63) | При нулевой скорости по X начальное разделение по X сохраняется. Проверка нужна до расчёта времён, где неподвижной оси присваиваются бесконечные границы. |
| 8 | [PrepareAndSaveCollision.cs:64](SpaceBattle.Lib/Collision/PrepareAndSaveCollision.cs#L64) | То же правило для Y. Отдельная строка сохраняет симметрию расчёта и позволяет прочитать условие по каждой оси. |
| 9 | [CollisionDataCheck.cs:16](SpaceBattle.Lib/Collision/CollisionDataCheck.cs#L16) | В список попадают только найденные пересечения. Проверка результата `RayIntersectsEdge` перед использованием `out`-значения соответствует контракту метода. |
| 10 | [CollisionDataCheck.cs:35](SpaceBattle.Lib/Collision/CollisionDataCheck.cs#L35) | Почти нулевой определитель означает параллельные или почти параллельные направления по принятому допуску. Ранний выход защищает следующие деления. |
| 11 | [CollisionDataCheck.cs:44](SpaceBattle.Lib/Collision/CollisionDataCheck.cs#L44) | Точка должна быть на луче и внутри отрезка, включая его концы. При промахе метод возвращает `false` и оставляет выходную точку в исходном состоянии. |
| 12 | [CollisionDataGenerator.cs:38](SpaceBattle.Lib/Collision/CollisionDataGenerator.cs#L38) | Запись создаётся только при наличии пересечения. Тогда можно безопасно взять первую точку, сохранив текущий способ выбора и не меняя число попыток генерации. |
| 13 | [CommandInjectableCommand.cs:14](SpaceBattle.Lib/Command/CommandInjectableCommand.cs#L14) | Вызов до `Inject` должен завершиться `InvalidOperationException`. Подстановка `NullCommand` скрыла бы эту ошибку настройки. |
| 14 | [SavingExample.cs:19](SpaceBattle.Lib/Strategies/SavingExample.cs#L19) | Пара нулевых скоростей исключается из перебора до увеличения `total` и вызова стратегии. Условие фиксирует состав набора данных. |
| 15 | [SavingExample.cs:21](SpaceBattle.Lib/Strategies/SavingExample.cs#L21) | Только подтверждённое столкновение увеличивает счётчик и записывается в файл. Сам алгоритм уже делегирован в `collisionFn`. |
| 16 | [RegisterIoCDependencyAuth.cs:25](SpaceBattle.Lib/Strategies/RegisterIoCDependencyAuth.cs#L25) | При отрицательном результате `Auth.ValidateToken` команда отклоняет операцию исключением. Правило валидации уже вынесено в IoC, а эта ветка определяет поведение команды при отказе. |
| 17 | [RegisterIocDependencyGameRepository.cs:16](SpaceBattle.Lib/Strategies/RegisterIocDependencyGameRepository.cs#L16) | `TryGetValue` читает значение одной операцией и позволяет сформировать исключение с ключом при промахе. Индексатор изменил бы диагностическое сообщение, а `ContainsKey` с последующим чтением создал бы окно между операциями. |

### Можно убрать в библиотеке и тестах сохранения

| № | Место | Чем заменить и что сохранить |
|---|---|---|
| 18 | [Vector.cs:47](SpaceBattle.Lib/DataType/Vector.cs#L47) | Проверку размерности в операторе `==` можно убрать вместе с ручным циклом. Сравнение координат по порядку уже реализовано через `SequenceEqual` внутри `Equals`, и последовательности разной длины дают `false`. |
| 19 | [Vector.cs:53](SpaceBattle.Lib/DataType/Vector.cs#L53) | Вместо цикла использовать существующий `Equals` после проверки на `null`. При первой несовпадающей координате результат по-прежнему `false`. Для этого изменения стоит проверить равенство пустых векторов и неравенство векторов разной длины с общим префиксом. Если требуется сохранить точный тип исключения для явного `new Vector(null!)`, проверить его отдельно. Этот аргумент технически достижим, хотя конструктор объявлен с ненулевым массивом. |
| 20 | [SavingExampleTests.cs:28](SpaceBattle.Tests/SavingExampleTests.cs#L28) | В `finally` достаточно `File.Delete(tempFile)`. Временный путь получен от `Path.GetTempFileName`, а отсутствие файла допустимо для `File.Delete`. Проверки наличия файла после генерации остаются частью теста. |
| 21 | [SavingExampleTests.cs:63](SpaceBattle.Tests/SavingExampleTests.cs#L63) | Для трёх известных путей можно вызывать `File.Delete` напрямую и удалить вспомогательный `DeleteIfExists`. Отсутствие файла допустимо, а ошибки удаления на этих путях должны проявляться в тесте. |

### Остальные операторы в сервере и тестах

В этом разделе **417** операторов — **412 оставить**, **5 можно убрать**.

#### GameCommandProcessor.cs

| Строки | Решение | Причина |
|---|---|---|
| [33](SpaceBattle.Server/CommandProcessing/GameCommandProcessor.cs#L33) | Оставить | Если игра отсутствует, команда завершается ошибкой до обращения к сессии. |
| [47](SpaceBattle.Server/CommandProcessing/GameCommandProcessor.cs#L47) | Оставить | Системные команды идут по отдельному пути до проверок игрока и корабля. |
| [52](SpaceBattle.Server/CommandProcessing/GameCommandProcessor.cs#L52), [66](SpaceBattle.Server/CommandProcessing/GameCommandProcessor.cs#L66) | Оставить | Проверки участия и разрешения корабля защищают области доступа. |
| [57](SpaceBattle.Server/CommandProcessing/GameCommandProcessor.cs#L57), [82](SpaceBattle.Server/CommandProcessing/GameCommandProcessor.cs#L82) | Оставить | Неизвестные команды игрока и системы получают свои диагностики, а фабрика обработчика вызывается только при попадании. |
| [61](SpaceBattle.Server/CommandProcessing/GameCommandProcessor.cs#L61), [70](SpaceBattle.Server/CommandProcessing/GameCommandProcessor.cs#L70), [87](SpaceBattle.Server/CommandProcessing/GameCommandProcessor.cs#L87) | Оставить | Сохраняют причину ошибки парсинга, создания или исполнения команды и не продолжают после неуспеха. |
| [107](SpaceBattle.Server/CommandProcessing/GameCommandProcessor.cs#L107), [109](SpaceBattle.Server/CommandProcessing/GameCommandProcessor.cs#L109) | Оставить | Некорректное имя и повторная регистрация обработчика дают разные ошибки при запуске. |

#### GameJournal.cs

| Строки | Решение | Причина |
|---|---|---|
| [73](SpaceBattle.Server/CommandProcessing/GameJournal.cs#L73) | Оставить | Копирование очереди журнала происходит под блокировкой только для существующей игры. |
| [78](SpaceBattle.Server/CommandProcessing/GameJournal.cs#L78) | Оставить | Явно оформляет пустой журнал. Соседняя ветка выводит записи. |
| [92](SpaceBattle.Server/CommandProcessing/GameJournal.cs#L92) | Оставить | Раздел событий появляется только при наличии событий. Сохраняет приоритет полного журнала над хвостом. |
| [136](SpaceBattle.Server/CommandProcessing/GameJournal.cs#L136) | Оставить | Останавливает форматирование сообщения при выключенном уровне логирования. |
| [139](SpaceBattle.Server/CommandProcessing/GameJournal.cs#L139) | Оставить | Добавляет сведения об исключении только когда оно передано. |

#### FireCommandHandler.cs

| Строки | Решение | Причина |
|---|---|---|
| [19](SpaceBattle.Server/CommandProcessing/Handlers/FireCommandHandler.cs#L19), [26](SpaceBattle.Server/CommandProcessing/Handlers/FireCommandHandler.cs#L26) | Оставить | Выстрел запрещён после уничтожения или завершения матча и до истечения перезарядки. |
| [34](SpaceBattle.Server/CommandProcessing/Handlers/FireCommandHandler.cs#L34), [38](SpaceBattle.Server/CommandProcessing/Handlers/FireCommandHandler.cs#L38), [42](SpaceBattle.Server/CommandProcessing/Handlers/FireCommandHandler.cs#L42) | Оставить | Отличают ошибку парсинга, отсутствие пользовательского направления и недопустимый нулевой вектор. |
| [64](SpaceBattle.Server/CommandProcessing/Handlers/FireCommandHandler.cs#L64), [78](SpaceBattle.Server/CommandProcessing/Handlers/FireCommandHandler.cs#L78) | Оставить | Округление может обнулить обе компоненты. Ветви используют разные закономерные запасные направления. |

#### MoveCommandHandler.cs

| Строки | Решение | Причина |
|---|---|---|
| [17](SpaceBattle.Server/CommandProcessing/Handlers/MoveCommandHandler.cs#L17), [24](SpaceBattle.Server/CommandProcessing/Handlers/MoveCommandHandler.cs#L24) | Оставить | Отдельно отклоняют недоступный корабль и ошибку аргументов с предусмотренной диагностикой. |
| [32](SpaceBattle.Server/CommandProcessing/Handlers/MoveCommandHandler.cs#L32) | Оставить | Необязательная скорость меняет текущее состояние только если задана. |

#### RotateCommandHandler.cs

| Строки | Решение | Причина |
|---|---|---|
| [17](SpaceBattle.Server/CommandProcessing/Handlers/RotateCommandHandler.cs#L17), [24](SpaceBattle.Server/CommandProcessing/Handlers/RotateCommandHandler.cs#L24) | Оставить | Недоступный корабль и некорректный угол представляют разные причины отказа. |

#### StartCommandHandler.cs

| Строки | Решение | Причина |
|---|---|---|
| [18](SpaceBattle.Server/CommandProcessing/Handlers/StartCommandHandler.cs#L18) | Оставить | Ошибочные аргументы отменяют создание команды. |
| [27](SpaceBattle.Server/CommandProcessing/Handlers/StartCommandHandler.cs#L27) | Оставить | Старт без переданной скорости сохраняет текущую скорость. |

#### ThrustCommandHandler.cs

| Строки | Решение | Причина |
|---|---|---|
| [17](SpaceBattle.Server/CommandProcessing/Handlers/ThrustCommandHandler.cs#L17), [24](SpaceBattle.Server/CommandProcessing/Handlers/ThrustCommandHandler.cs#L24), [29](SpaceBattle.Server/CommandProcessing/Handlers/ThrustCommandHandler.cs#L29) | Оставить | Отдельно обрабатывают недоступный корабль, неверный формат и отсутствие обязательной скорости. |

#### IGameCommandHandler.cs

| Строки | Решение | Причина |
|---|---|---|
| [21](SpaceBattle.Server/CommandProcessing/IGameCommandHandler.cs#L21) | Можно убрать | Вернуть ship.IsAlive && session.Status == GameStatus.InProgress напрямую. Сохраняется короткое замыкание и исчезает лишний выбор между true и false. |

#### InMemoryCommandStatusStore.cs

| Строки | Решение | Причина |
|---|---|---|
| [22](SpaceBattle.Server/CommandProcessing/InMemoryCommandStatusStore.cs#L22) | Оставить | Хранилищу нужна положительная ёмкость. Оставить существующий тип исключения и сообщение. |
| [67](SpaceBattle.Server/CommandProcessing/InMemoryCommandStatusStore.cs#L67), [78](SpaceBattle.Server/CommandProcessing/InMemoryCommandStatusStore.cs#L78), [95](SpaceBattle.Server/CommandProcessing/InMemoryCommandStatusStore.cs#L95), [111](SpaceBattle.Server/CommandProcessing/InMemoryCommandStatusStore.cs#L111) | Оставить | Обновляют только известную запись с сохранением соответствующих полей, конечного состояния и времени. Пропущенная запись не создаётся заново. |

#### JsonCommandArgumentParser.cs

| Строки | Решение | Причина |
|---|---|---|
| [12](SpaceBattle.Server/CommandProcessing/JsonCommandArgumentParser.cs#L12), [86](SpaceBattle.Server/CommandProcessing/JsonCommandArgumentParser.cs#L86), [99](SpaceBattle.Server/CommandProcessing/JsonCommandArgumentParser.cs#L99), [134](SpaceBattle.Server/CommandProcessing/JsonCommandArgumentParser.cs#L134) | Оставить | JsonElement должен быть объектом до TryGetProperty. Проверки сохраняют диагностический контракт каждого метода. |
| [23](SpaceBattle.Server/CommandProcessing/JsonCommandArgumentParser.cs#L23) | Оставить | Выбор полярного формата зависит от отсутствия старых форматов. Это правило приоритета. |
| [26](SpaceBattle.Server/CommandProcessing/JsonCommandArgumentParser.cs#L26) | Можно убрать | В полярной ветке сразу вернуть TryParsePolarVector(args, out velocity, out error). Выходные параметры и результат совпадают. |
| [37](SpaceBattle.Server/CommandProcessing/JsonCommandArgumentParser.cs#L37), [39](SpaceBattle.Server/CommandProcessing/JsonCommandArgumentParser.cs#L39), [42](SpaceBattle.Server/CommandProcessing/JsonCommandArgumentParser.cs#L42) | Оставить | Выбирают формат направления и проверяют конечность угла. Угол без скорости представляет самостоятельный допустимый случай. |
| [60](SpaceBattle.Server/CommandProcessing/JsonCommandArgumentParser.cs#L60), [73](SpaceBattle.Server/CommandProcessing/JsonCommandArgumentParser.cs#L73) | Оставить | Сначала проверяют наличие и числовой формат полярных параметров, затем конечность и границы результата перед преобразованием в int. |
| [91](SpaceBattle.Server/CommandProcessing/JsonCommandArgumentParser.cs#L91) | Оставить | Явный вектор имеет приоритет над совместимым форматом dx/dy. |
| [104](SpaceBattle.Server/CommandProcessing/JsonCommandArgumentParser.cs#L104), [106](SpaceBattle.Server/CommandProcessing/JsonCommandArgumentParser.cs#L106), [116](SpaceBattle.Server/CommandProcessing/JsonCommandArgumentParser.cs#L116), [118](SpaceBattle.Server/CommandProcessing/JsonCommandArgumentParser.cs#L118) | Оставить | Отличают одиночное delta от дроби. Неполные пары и недопустимые знаменатели сохраняют свою ошибку. |
| [139](SpaceBattle.Server/CommandProcessing/JsonCommandArgumentParser.cs#L139), [141](SpaceBattle.Server/CommandProcessing/JsonCommandArgumentParser.cs#L141) | Оставить | Отсутствующий ship_id допустим, а пустая строка или неверный тип отклоняются. |
| [159](SpaceBattle.Server/CommandProcessing/JsonCommandArgumentParser.cs#L159), [164](SpaceBattle.Server/CommandProcessing/JsonCommandArgumentParser.cs#L164) | Оставить | Размер и тип массива проверяются до индексирования, диапазон элементов проверяется отдельно. |
| [178](SpaceBattle.Server/CommandProcessing/JsonCommandArgumentParser.cs#L178), [180](SpaceBattle.Server/CommandProcessing/JsonCommandArgumentParser.cs#L180) | Оставить | Пара dx/dy необязательна целиком. Если присутствует хотя бы одно поле, обязательны оба корректных числа. |

#### SystemCommandDispatcher.cs

| Строки | Решение | Причина |
|---|---|---|
| [26](SpaceBattle.Server/CommandProcessing/SystemCommandDispatcher.cs#L26), [28](SpaceBattle.Server/CommandProcessing/SystemCommandDispatcher.cs#L28) | Оставить | Запрещают новую работу при остановке и обычные системные команды во время миграции. Служебной миграции нужен отдельный пропуск. |
| [48](SpaceBattle.Server/CommandProcessing/SystemCommandDispatcher.cs#L48), [54](SpaceBattle.Server/CommandProcessing/SystemCommandDispatcher.cs#L54), [69](SpaceBattle.Server/CommandProcessing/SystemCommandDispatcher.cs#L69) | Оставить | Определяют, когда создавать статус, регистрировать успешную постановку и удалять статус после неудачной постановки. |

#### MigrateGameSystemCommandHandler.cs

| Строки | Решение | Причина |
|---|---|---|
| [19](SpaceBattle.Server/CommandProcessing/SystemHandlers/MigrateGameSystemCommandHandler.cs#L19), [26](SpaceBattle.Server/CommandProcessing/SystemHandlers/MigrateGameSystemCommandHandler.cs#L26) | Оставить | Без цели миграция невозможна. Неудачное изменение маршрута откатывает начатую миграцию. |
| [43](SpaceBattle.Server/CommandProcessing/SystemHandlers/MigrateGameSystemCommandHandler.cs#L43) | Можно убрать | Вызвать logger?.Log с прежними аргументами. При null вызов и вычисление аргументов по-прежнему пропускаются. |

#### ResetArenaSystemCommandHandler.cs

| Строки | Решение | Причина |
|---|---|---|
| [16](SpaceBattle.Server/CommandProcessing/SystemHandlers/ResetArenaSystemCommandHandler.cs#L16) | Оставить | Меняет настройку автотиков только при корректном булевом параметре, иначе сохраняет принятое значение по умолчанию. |

#### SetAutoTickSystemCommandHandler.cs

| Строки | Решение | Причина |
|---|---|---|
| [16](SpaceBattle.Server/CommandProcessing/SystemHandlers/SetAutoTickSystemCommandHandler.cs#L16) | Оставить | Извлекает enabled только из булевого JSON. Отсутствие и неправильный тип сохраняют текущую трактовку. |

#### VelocityMath.cs

| Строки | Решение | Причина |
|---|---|---|
| [7](SpaceBattle.Server/CommandProcessing/VelocityMath.cs#L7), [12](SpaceBattle.Server/CommandProcessing/VelocityMath.cs#L12) | Оставить | Неположительный предел даёт нулевой вектор. Допустимый вектор возвращается без масштабирования и нового выделения. |
| [24](SpaceBattle.Server/CommandProcessing/VelocityMath.cs#L24), [32](SpaceBattle.Server/CommandProcessing/VelocityMath.cs#L32) | Оставить | Ограничивают множество целочисленных кандидатов и защищают выбор минимума при пустом списке. |
| [41](SpaceBattle.Server/CommandProcessing/VelocityMath.cs#L41) | Оставить | Явно задаёт угол неподвижного объекта. Удалять эту договорённость ради счётчика не требуется. |

#### GameRulesParser.cs

| Строки | Решение | Причина |
|---|---|---|
| [13](SpaceBattle.Server/Configuration/GameRulesParser.cs#L13), [19](SpaceBattle.Server/Configuration/GameRulesParser.cs#L19), [26](SpaceBattle.Server/Configuration/GameRulesParser.cs#L26), [31](SpaceBattle.Server/Configuration/GameRulesParser.cs#L31) | Оставить | Пустой текст, невалидный JSON, неверный корневой тип и неизвестное поле получают разные ошибки. |
| [38](SpaceBattle.Server/Configuration/GameRulesParser.cs#L38), [51](SpaceBattle.Server/Configuration/GameRulesParser.cs#L51), [64](SpaceBattle.Server/Configuration/GameRulesParser.cs#L64), [78](SpaceBattle.Server/Configuration/GameRulesParser.cs#L78), [94](SpaceBattle.Server/Configuration/GameRulesParser.cs#L94), [109](SpaceBattle.Server/Configuration/GameRulesParser.cs#L109), [120](SpaceBattle.Server/Configuration/GameRulesParser.cs#L120) | Оставить | Разрешают опустить секцию целиком, сохраняя значения по умолчанию. Валидация содержимого относится только к присутствующей секции. |
| [40](SpaceBattle.Server/Configuration/GameRulesParser.cs#L40), [53](SpaceBattle.Server/Configuration/GameRulesParser.cs#L53), [67](SpaceBattle.Server/Configuration/GameRulesParser.cs#L67), [81](SpaceBattle.Server/Configuration/GameRulesParser.cs#L81), [97](SpaceBattle.Server/Configuration/GameRulesParser.cs#L97), [112](SpaceBattle.Server/Configuration/GameRulesParser.cs#L112), [122](SpaceBattle.Server/Configuration/GameRulesParser.cs#L122) | Оставить | Проверяют разные обязательные поля, типы и диапазоны конкретной секции перед присваиванием. |
| [132](SpaceBattle.Server/Configuration/GameRulesParser.cs#L132), [140](SpaceBattle.Server/Configuration/GameRulesParser.cs#L140), [145](SpaceBattle.Server/Configuration/GameRulesParser.cs#L145), [151](SpaceBattle.Server/Configuration/GameRulesParser.cs#L151), [158](SpaceBattle.Server/Configuration/GameRulesParser.cs#L158), [164](SpaceBattle.Server/Configuration/GameRulesParser.cs#L164) | Оставить | Проверяют идентификатор корабля, структуру переопределения, допустимые поля, числа, координаты и угол. Сохраняют адрес поля в ошибках. |
| [207](SpaceBattle.Server/Configuration/GameRulesParser.cs#L207), [221](SpaceBattle.Server/Configuration/GameRulesParser.cs#L221) | Оставить | Фиксируют неизвестное поле и отклоняют поля вне схемы. Контракты вспомогательных методов различаются. |
| [237](SpaceBattle.Server/Configuration/GameRulesParser.cs#L237), [239](SpaceBattle.Server/Configuration/GameRulesParser.cs#L239), [249](SpaceBattle.Server/Configuration/GameRulesParser.cs#L249), [253](SpaceBattle.Server/Configuration/GameRulesParser.cs#L253), [269](SpaceBattle.Server/Configuration/GameRulesParser.cs#L269), [271](SpaceBattle.Server/Configuration/GameRulesParser.cs#L271) | Оставить | Различают отсутствующее значение и невалидное присутствующее. Сохраняют диапазоны, длину пары и формат дроби. |

#### ServerOptionsValidator.cs

| Строки | Решение | Причина |
|---|---|---|
| [12](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L12), [31](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L31), [44](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L44), [60](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L60), [79](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L79), [88](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L88), [97](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L97) | Оставить | Проверяют наличие самостоятельных секций. Только при наличии секции можно проверять её поля. |
| [18](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L18), [21](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L21), [24](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L24), [27](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L27) | Оставить | Независимые ограничения порта, тела, таймаута и параллельного парсинга позволяют выдать все ошибки за один проход. |
| [37](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L37), [40](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L40), [50](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L50), [53](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L53), [56](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L56) | Оставить | Проверки количества воркеров, остановки, ёмкости, политики переполнения и таймаута не должны прерывать сбор остальных ошибок. |
| [66](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L66), [69](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L69), [72](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L72), [75](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L75) | Оставить | Профиль лимитера требует конечных чисел, допустимого размера всплеска и положительных параметров хранения. |
| [83](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L83), [92](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L92) | Оставить | Отдельно проверяют поддерживаемый алгоритм и ёмкость хранилища статусов. |
| [103](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L103), [106](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L106), [109](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L109), [112](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L112), [115](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L115), [118](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L118), [121](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L121), [124](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L124) | Оставить | Параметры симуляции имеют разные единицы и ограничения. Перезарядка допускает ноль, остальные перечисленные величины должны быть положительными. |

#### AdminController.cs

| Строки | Решение | Причина |
|---|---|---|
| [21](SpaceBattle.Server/Controllers/AdminController.cs#L21) | Оставить | Возвращает 503 до выполнения действия при остановке сервера. |

#### ApiControllerBase.cs

| Строки | Решение | Причина |
|---|---|---|
| [12](SpaceBattle.Server/Controllers/ApiControllerBase.cs#L12) | Оставить | Retry-After отправляется только когда предусмотрен результатом операции. |
| [14](SpaceBattle.Server/Controllers/ApiControllerBase.cs#L14), [16](SpaceBattle.Server/Controllers/ApiControllerBase.cs#L16), [18](SpaceBattle.Server/Controllers/ApiControllerBase.cs#L18), [20](SpaceBattle.Server/Controllers/ApiControllerBase.cs#L20) | Оставить | Различают ошибку, создание, асинхронное принятие и скачивание. Важны порядок веток, заголовки и тело ответа. |

#### GamePersistence.cs

| Строки | Решение | Причина |
|---|---|---|
| [45](SpaceBattle.Server/Games/GamePersistence.cs#L45), [108](SpaceBattle.Server/Games/GamePersistence.cs#L108) | Оставить | Экспорт и восстановление входят в режим обслуживания только при получении доступа. Отказ возвращает предусмотренный результат. |
| [83](SpaceBattle.Server/Games/GamePersistence.cs#L83), [89](SpaceBattle.Server/Games/GamePersistence.cs#L89), [94](SpaceBattle.Server/Games/GamePersistence.cs#L94), [103](SpaceBattle.Server/Games/GamePersistence.cs#L103), [116](SpaceBattle.Server/Games/GamePersistence.cs#L116) | Оставить | Различают отсутствующую запись, уже существующую игру, неверный план и исход регистрации. Сохраняют отчёт об ошибках и счётчики. |
| [140](SpaceBattle.Server/Games/GamePersistence.cs#L140) | Можно убрать | Вернуть !queued.Any(p => p.Depth > 0) && workers.GetPartitionStats().All(...). Статистику воркеров по-прежнему читают только при пустых очередях. |
| [150](SpaceBattle.Server/Games/GamePersistence.cs#L150) | Оставить | При достижении лимита ожидания пишет предупреждение и прекращает ждать. Экспорт дальше использует блокировки отдельных игр. |
| [187](SpaceBattle.Server/Games/GamePersistence.cs#L187), [189](SpaceBattle.Server/Games/GamePersistence.cs#L189), [191](SpaceBattle.Server/Games/GamePersistence.cs#L191), [194](SpaceBattle.Server/Games/GamePersistence.cs#L194), [197](SpaceBattle.Server/Games/GamePersistence.cs#L197), [199](SpaceBattle.Server/Games/GamePersistence.cs#L199) | Оставить | Защищают формат идентификаторов, отсутствие конфликта с ключами, обязательность и уникальность участников и кораблей. |
| [207](SpaceBattle.Server/Games/GamePersistence.cs#L207), [210](SpaceBattle.Server/Games/GamePersistence.cs#L210), [213](SpaceBattle.Server/Games/GamePersistence.cs#L213), [215](SpaceBattle.Server/Games/GamePersistence.cs#L215) | Оставить | Участнику нужен допустимый флот и именной корабль. Перестановка сохраняет именной корабль первым, не трогая порядок при нулевом индексе. |
| [221](SpaceBattle.Server/Games/GamePersistence.cs#L221), [224](SpaceBattle.Server/Games/GamePersistence.cs#L224) | Оставить | Выбирает правила из дампа или обычные настройки. Неверные сохранённые правила отклоняются с исходной причиной. |
| [248](SpaceBattle.Server/Games/GamePersistence.cs#L248), [250](SpaceBattle.Server/Games/GamePersistence.cs#L250), [252](SpaceBattle.Server/Games/GamePersistence.cs#L252), [254](SpaceBattle.Server/Games/GamePersistence.cs#L254), [260](SpaceBattle.Server/Games/GamePersistence.cs#L260), [263](SpaceBattle.Server/Games/GamePersistence.cs#L263) | Оставить | Проверяют уникальность корабля, владельца, координаты, угол, границы здоровья, счёта и топлива при восстановлении. |
| [287](SpaceBattle.Server/Games/GamePersistence.cs#L287), [290](SpaceBattle.Server/Games/GamePersistence.cs#L290), [293](SpaceBattle.Server/Games/GamePersistence.cs#L293), [295](SpaceBattle.Server/Games/GamePersistence.cs#L295) | Оставить | Проверяют уникальность снаряда, принадлежность участнику, размер векторов и неотрицательный урон. |
| [310](SpaceBattle.Server/Games/GamePersistence.cs#L310), [314](SpaceBattle.Server/Games/GamePersistence.cs#L314), [317](SpaceBattle.Server/Games/GamePersistence.cs#L317) | Оставить | Обеспечивают допустимые счётчики, известный статус и сохранённого победителя из состава участников. |
| [330](SpaceBattle.Server/Games/GamePersistence.cs#L330), [332](SpaceBattle.Server/Games/GamePersistence.cs#L332), [347](SpaceBattle.Server/Games/GamePersistence.cs#L347), [349](SpaceBattle.Server/Games/GamePersistence.cs#L349), [351](SpaceBattle.Server/Games/GamePersistence.cs#L351), [353](SpaceBattle.Server/Games/GamePersistence.cs#L353) | Оставить | Требуют полные правила для флота, допустимые диапазоны и парные координаты появления внутри арены. |
| [390](SpaceBattle.Server/Games/GamePersistence.cs#L390), [394](SpaceBattle.Server/Games/GamePersistence.cs#L394) | Оставить | Пустой угол допустим в старом дампе. Заполненный угол должен быть разбираемой дробью без нулевого знаменателя. |

#### GameRulesAdapter.cs

| Строки | Решение | Причина |
|---|---|---|
| [39](SpaceBattle.Server/Games/GameRulesAdapter.cs#L39) | Оставить | Явная настройка размера флота выигрывает у общего значения и ограничивается допустимым диапазоном. |
| [71](SpaceBattle.Server/Games/GameRulesAdapter.cs#L71) | Оставить | Запас топлива рассчитывается только при включённой механике. Приоритет локальных и общих правил сохраняется. |
| [77](SpaceBattle.Server/Games/GameRulesAdapter.cs#L77) | Оставить | Не позволяет создать корабль на границе арены или за её пределами. Тип long защищает вычисление модуля. |

#### GameSession.cs

| Строки | Решение | Причина |
|---|---|---|
| [40](SpaceBattle.Server/Games/GameSession.cs#L40), [47](SpaceBattle.Server/Games/GameSession.cs#L47), [66](SpaceBattle.Server/Games/GameSession.cs#L66), [70](SpaceBattle.Server/Games/GameSession.cs#L70) | Оставить | Контракт создания игры требует участников и флот. Коллизии ключей и повторяющиеся корабли отклоняются до использования. |
| [75](SpaceBattle.Server/Games/GameSession.cs#L75), [84](SpaceBattle.Server/Games/GameSession.cs#L84) | Оставить | Восстановление и создание игры имеют разные пути. Стартовая расстановка зависит от арены и пользовательских координат. |
| [122](SpaceBattle.Server/Games/GameSession.cs#L122), [125](SpaceBattle.Server/Games/GameSession.cs#L125), [135](SpaceBattle.Server/Games/GameSession.cs#L135) | Оставить | Различают ключ и имя участника. Проверка вида ключа и точное сравнение имени сохраняют смысл поиска. |
| [151](SpaceBattle.Server/Games/GameSession.cs#L151), [155](SpaceBattle.Server/Games/GameSession.cs#L155), [181](SpaceBattle.Server/Games/GameSession.cs#L181) | Оставить | Не начинают миграцию в ту же секцию или повторно; событие завершения формируется только с известной целью. |
| [209](SpaceBattle.Server/Games/GameSession.cs#L209) | Оставить | При пустом или недостаточном сравнении и равенстве двух лидеров сохраняется ничья. |
| [324](SpaceBattle.Server/Games/GameSession.cs#L324), [332](SpaceBattle.Server/Games/GameSession.cs#L332), [337](SpaceBattle.Server/Games/GameSession.cs#L337), [342](SpaceBattle.Server/Games/GameSession.cs#L342) | Оставить | Сохраняют правила доступа к кораблю, выбор именного корабля и явные ошибки для неизвестного участника или чужого корабля. |
| [387](SpaceBattle.Server/Games/GameSession.cs#L387) | Оставить | Завершённая игра не выполняет очередной шаг. |
| [400](SpaceBattle.Server/Games/GameSession.cs#L400), [404](SpaceBattle.Server/Games/GameSession.cs#L404), [432](SpaceBattle.Server/Games/GameSession.cs#L432), [439](SpaceBattle.Server/Games/GameSession.cs#L439) | Оставить | Пропускают мёртвые и неактивные корабли, отсутствующие намерения, а также выстрелы на перезарядке. Ранний выход сохраняет очистку соответствующих намерений. |
| [442](SpaceBattle.Server/Games/GameSession.cs#L442), [445](SpaceBattle.Server/Games/GameSession.cs#L445), [447](SpaceBattle.Server/Games/GameSession.cs#L447), [470](SpaceBattle.Server/Games/GameSession.cs#L470) | Оставить | Расход топлива применяется только к нужным кораблям. Недостаток блокирует движение, уведомление одноразовое, неподвижный корабль не перемещается. |
| [485](SpaceBattle.Server/Games/GameSession.cs#L485), [496](SpaceBattle.Server/Games/GameSession.cs#L496), [500](SpaceBattle.Server/Games/GameSession.cs#L500), [508](SpaceBattle.Server/Games/GameSession.cs#L508) | Оставить | Отличают попадание, уничтожение цели, начисление очков и истечение срока или выход снаряда за пределы. Действия имеют разные побочные эффекты. |
| [542](SpaceBattle.Server/Games/GameSession.cs#L542), [548](SpaceBattle.Server/Games/GameSession.cs#L548) | Оставить | Одиночная игра не завершается по правилу последнего участника. При нескольких живых участниках матч продолжается. |
| [569](SpaceBattle.Server/Games/GameSession.cs#L569), [578](SpaceBattle.Server/Games/GameSession.cs#L578), [588](SpaceBattle.Server/Games/GameSession.cs#L588), [608](SpaceBattle.Server/Games/GameSession.cs#L608), [622](SpaceBattle.Server/Games/GameSession.cs#L622), [633](SpaceBattle.Server/Games/GameSession.cs#L633) | Оставить | Останавливают расчёт без живых целей и контакта, выбирают нормаль, меняют скорость только при сближении и начисляют только положительный урон свежего столкновения. |
| [638](SpaceBattle.Server/Games/GameSession.cs#L638), [643](SpaceBattle.Server/Games/GameSession.cs#L643) | Оставить | Любой из кораблей независимо может быть уничтожен одним столкновением; обе проверки обязательны. |
| [655](SpaceBattle.Server/Games/GameSession.cs#L655) | Оставить | Защищает нормализацию при совпадающих или почти совпадающих позициях. |
| [676](SpaceBattle.Server/Games/GameSession.cs#L676), [678](SpaceBattle.Server/Games/GameSession.cs#L678), [689](SpaceBattle.Server/Games/GameSession.cs#L689) | Оставить | Исключают свои и мёртвые корабли из попаданий и возвращают обнаруженную цель. |
| [703](SpaceBattle.Server/Games/GameSession.cs#L703), [710](SpaceBattle.Server/Games/GameSession.cs#L710), [718](SpaceBattle.Server/Games/GameSession.cs#L718), [726](SpaceBattle.Server/Games/GameSession.cs#L726), [734](SpaceBattle.Server/Games/GameSession.cs#L734) | Оставить | Столкновение со стенкой корректирует координату и соответствующую скорость. Итоговое состояние записывается только при отскоке. |
| [755](SpaceBattle.Server/Games/GameSession.cs#L755), [765](SpaceBattle.Server/Games/GameSession.cs#L765), [770](SpaceBattle.Server/Games/GameSession.cs#L770), [777](SpaceBattle.Server/Games/GameSession.cs#L777), [797](SpaceBattle.Server/Games/GameSession.cs#L797) | Оставить | Пользовательские координаты, активация арены, разные стороны появления и нулевое смещение первого корабля задают разные правила размещения. |

#### IGameSessionReader.cs

| Строки | Решение | Причина |
|---|---|---|
| [15](SpaceBattle.Server/Games/IGameSessionReader.cs#L15) | Оставить | Для неизвестной игры возвращается -1 и маршрутизация не вызывается. |

#### IGameStateReader.cs

| Строки | Решение | Причина |
|---|---|---|
| [19](SpaceBattle.Server/Games/IGameStateReader.cs#L19) | Оставить | Добавляет только полученные снимки, сохраняя порядок и пропуская исчезнувшие игры. |

#### InMemoryGameRegistry.cs

| Строки | Решение | Причина |
|---|---|---|
| [37](SpaceBattle.Server/Games/InMemoryGameRegistry.cs#L37), [43](SpaceBattle.Server/Games/InMemoryGameRegistry.cs#L43), [51](SpaceBattle.Server/Games/InMemoryGameRegistry.cs#L51), [66](SpaceBattle.Server/Games/InMemoryGameRegistry.cs#L66) | Оставить | Отличают пустой запрос, разобранный ключ, точное имя и отсутствующий снимок. Проверки сохраняют семантику выходного значения. |
| [100](SpaceBattle.Server/Games/InMemoryGameRegistry.cs#L100), [109](SpaceBattle.Server/Games/InMemoryGameRegistry.cs#L109), [117](SpaceBattle.Server/Games/InMemoryGameRegistry.cs#L117), [120](SpaceBattle.Server/Games/InMemoryGameRegistry.cs#L120), [129](SpaceBattle.Server/Games/InMemoryGameRegistry.cs#L129) | Оставить | Защищают имена от конфликта с ключами, синхронизируют регистрацию и выбирают простой либо настроенный флот. |
| [156](SpaceBattle.Server/Games/InMemoryGameRegistry.cs#L156), [158](SpaceBattle.Server/Games/InMemoryGameRegistry.cs#L158), [161](SpaceBattle.Server/Games/InMemoryGameRegistry.cs#L161) | Оставить | Восстановление требует совпадения идентификатора с планом, отсутствия зарезервированных имён и отсутствия уже существующей игры. |

#### PlayerShip.cs

| Строки | Решение | Причина |
|---|---|---|
| [103](SpaceBattle.Server/Games/PlayerShip.cs#L103) | Оставить | Восстановление запаса допускается только при включённом топливе. |

#### GameApiService.cs

| Строки | Решение | Причина |
|---|---|---|
| [47](SpaceBattle.Server/Hosting/GameApiService.cs#L47), [66](SpaceBattle.Server/Hosting/GameApiService.cs#L66), [68](SpaceBattle.Server/Hosting/GameApiService.cs#L68) | Оставить | Различают недоступную игру и принятую команду. URL статуса создаётся только после успешной постановки. |
| [89](SpaceBattle.Server/Hosting/GameApiService.cs#L89), [90](SpaceBattle.Server/Hosting/GameApiService.cs#L90), [93](SpaceBattle.Server/Hosting/GameApiService.cs#L93), [95](SpaceBattle.Server/Hosting/GameApiService.cs#L95), [97](SpaceBattle.Server/Hosting/GameApiService.cs#L97), [108](SpaceBattle.Server/Hosting/GameApiService.cs#L108), [113](SpaceBattle.Server/Hosting/GameApiService.cs#L113), [124](SpaceBattle.Server/Hosting/GameApiService.cs#L124) | Оставить | Валидация участников, идентификаторов, необязательных правил и объектов выполняется до регистрации. Сохраняются разные ответы для неверных данных и конфликта. |
| [169](SpaceBattle.Server/Hosting/GameApiService.cs#L169) | Оставить | Проверяет пределы массива перед подсчётом игр по загруженным маршрутам. |
| [180](SpaceBattle.Server/Hosting/GameApiService.cs#L180), [185](SpaceBattle.Server/Hosting/GameApiService.cs#L185), [186](SpaceBattle.Server/Hosting/GameApiService.cs#L186) | Оставить | Команда завершения или изменения игры требует существующую, активную и не мигрирующую сессию. Причины отказа различаются. |
| [194](SpaceBattle.Server/Hosting/GameApiService.cs#L194), [195](SpaceBattle.Server/Hosting/GameApiService.cs#L195), [196](SpaceBattle.Server/Hosting/GameApiService.cs#L196), [198](SpaceBattle.Server/Hosting/GameApiService.cs#L198), [200](SpaceBattle.Server/Hosting/GameApiService.cs#L200), [202](SpaceBattle.Server/Hosting/GameApiService.cs#L202), [208](SpaceBattle.Server/Hosting/GameApiService.cs#L208), [209](SpaceBattle.Server/Hosting/GameApiService.cs#L209) | Оставить | Подтверждение, номер воркера, идемпотентность, режим и наличие свободного воркера задают контракт остановки. Последний воркер должен использовать паузу в предусмотренных случаях. |
| [211](SpaceBattle.Server/Hosting/GameApiService.cs#L211), [214](SpaceBattle.Server/Hosting/GameApiService.cs#L214), [219](SpaceBattle.Server/Hosting/GameApiService.cs#L219), [220](SpaceBattle.Server/Hosting/GameApiService.cs#L220), [222](SpaceBattle.Server/Hosting/GameApiService.cs#L222), [225](SpaceBattle.Server/Hosting/GameApiService.cs#L225) | Оставить | Миграция требует доступных целей и успешного начала по каждой игре. Неудачная постановка откатывает её, а отсутствие успешных переносов меняет результат операции. |
| [227](SpaceBattle.Server/Hosting/GameApiService.cs#L227), [228](SpaceBattle.Server/Hosting/GameApiService.cs#L228), [229](SpaceBattle.Server/Hosting/GameApiService.cs#L229), [231](SpaceBattle.Server/Hosting/GameApiService.cs#L231), [240](SpaceBattle.Server/Hosting/GameApiService.cs#L240) | Оставить | Пауза отключает автотики живых сессий; остановка учитывает занятость очереди. Снятая команда миграции требует отката именно своей сессии. |
| [248](SpaceBattle.Server/Hosting/GameApiService.cs#L248), [249](SpaceBattle.Server/Hosting/GameApiService.cs#L249) | Оставить | Запуск проверяет диапазон и обрабатывает уже запущенный воркер идемпотентно. |
| [257](SpaceBattle.Server/Hosting/GameApiService.cs#L257), [291](SpaceBattle.Server/Hosting/GameApiService.cs#L291), [325](SpaceBattle.Server/Hosting/GameApiService.cs#L325) | Оставить | Служебные выгрузки явно обрабатывают отсутствие игры и недоступность дампа. |
| [302](SpaceBattle.Server/Hosting/GameApiService.cs#L302), [308](SpaceBattle.Server/Hosting/GameApiService.cs#L308), [309](SpaceBattle.Server/Hosting/GameApiService.cs#L309), [314](SpaceBattle.Server/Hosting/GameApiService.cs#L314), [315](SpaceBattle.Server/Hosting/GameApiService.cs#L315) | Оставить | Ограничивают тело, поддерживают обёртку games и массивы, различают занятость и отказ при восстановлении. |
| [332](SpaceBattle.Server/Hosting/GameApiService.cs#L332), [333](SpaceBattle.Server/Hosting/GameApiService.cs#L333), [334](SpaceBattle.Server/Hosting/GameApiService.cs#L334), [336](SpaceBattle.Server/Hosting/GameApiService.cs#L336), [338](SpaceBattle.Server/Hosting/GameApiService.cs#L338), [340](SpaceBattle.Server/Hosting/GameApiService.cs#L340) | Оставить | Ручная миграция проверяет игру, номер цели, готовность воркера и текущее состояние. Неудачная отправка откатывает миграцию. |
| [351](SpaceBattle.Server/Hosting/GameApiService.cs#L351), [352](SpaceBattle.Server/Hosting/GameApiService.cs#L352) | Оставить | Ожидание заканчивается при согласованной статистике или истечении времени. Порядок проверок сохраняет успех на границе срока. |
| [368](SpaceBattle.Server/Hosting/GameApiService.cs#L368), [390](SpaceBattle.Server/Hosting/GameApiService.cs#L390) | Оставить | Отсутствующее тело имеет отдельный результат. Лимит чтения применяется к фактически прочитанным данным. |

#### CommandEndpointMiddleware.cs

| Строки | Решение | Причина |
|---|---|---|
| [22](SpaceBattle.Server/Middleware/CommandEndpointMiddleware.cs#L22), [28](SpaceBattle.Server/Middleware/CommandEndpointMiddleware.cs#L28) | Оставить | Остальные пути проходят дальше. На нужном пути неподдерживаемый метод получает 405 и заголовок Allow. |
| [35](SpaceBattle.Server/Middleware/CommandEndpointMiddleware.cs#L35), [42](SpaceBattle.Server/Middleware/CommandEndpointMiddleware.cs#L42) | Оставить | Остановка и обслуживание отклоняют команды с предусмотренными ответами и причинами. |

#### GameValidationMiddleware.cs

| Строки | Решение | Причина |
|---|---|---|
| [12](SpaceBattle.Server/Middleware/GameValidationMiddleware.cs#L12), [18](SpaceBattle.Server/Middleware/GameValidationMiddleware.cs#L18), [25](SpaceBattle.Server/Middleware/GameValidationMiddleware.cs#L25) | Оставить | Фильтрует область действия middleware и отличает неизвестную игру от временной блокировки на миграции. |

#### ParsingConcurrencyMiddleware.cs

| Строки | Решение | Причина |
|---|---|---|
| [16](SpaceBattle.Server/Middleware/ParsingConcurrencyMiddleware.cs#L16), [23](SpaceBattle.Server/Middleware/ParsingConcurrencyMiddleware.cs#L23) | Оставить | Лимит применяется только к командам; при превышении счётчик возвращается назад до ответа об отказе. |

#### ParticipantValidationMiddleware.cs

| Строки | Решение | Причина |
|---|---|---|
| [11](SpaceBattle.Server/Middleware/ParticipantValidationMiddleware.cs#L11), [19](SpaceBattle.Server/Middleware/ParticipantValidationMiddleware.cs#L19) | Оставить | Проверка действует на POST команд и не выпускает дальше запрос неизвестного участника. |

#### RateLimitMiddleware.cs

| Строки | Решение | Причина |
|---|---|---|
| [12](SpaceBattle.Server/Middleware/RateLimitMiddleware.cs#L12), [20](SpaceBattle.Server/Middleware/RateLimitMiddleware.cs#L20) | Оставить | Учитывает только команды; при отказе считает Retry-After и завершает обработку запроса. |

#### RequestBodyMiddleware.cs

| Строки | Решение | Причина |
|---|---|---|
| [16](SpaceBattle.Server/Middleware/RequestBodyMiddleware.cs#L16), [22](SpaceBattle.Server/Middleware/RequestBodyMiddleware.cs#L22) | Оставить | Ограничение применяется к целевым запросам и рано отклоняет заведомо большое тело. |
| [46](SpaceBattle.Server/Middleware/RequestBodyMiddleware.cs#L46) | Можно убрать | На входе каждой итерации total не выше лимита: после обновления total превышение сразу завершает метод. При уже созданном буфере значение лимит + 1 положительно и представимо, поэтому remainingToDetectOverflow всегда не меньше 1. Сохранить EOF и фактическую проверку превышения. |
| [51](SpaceBattle.Server/Middleware/RequestBodyMiddleware.cs#L51), [55](SpaceBattle.Server/Middleware/RequestBodyMiddleware.cs#L55) | Оставить | Отличают EOF от фактического превышения лимита, включая чтение без надёжной длины в заголовке. |

#### ServerMiddlewareBase.cs

| Строки | Решение | Причина |
|---|---|---|
| [29](SpaceBattle.Server/Middleware/ServerMiddlewareBase.cs#L29), [33](SpaceBattle.Server/Middleware/ServerMiddlewareBase.cs#L33) | Оставить | Уже отправленный ответ нельзя переписать; заголовок повторной попытки допустим только при переданном значении. |

#### StrictJsonMiddleware.cs

| Строки | Решение | Причина |
|---|---|---|
| [12](SpaceBattle.Server/Middleware/StrictJsonMiddleware.cs#L12), [21](SpaceBattle.Server/Middleware/StrictJsonMiddleware.cs#L21) | Оставить | Парсер применяется на нужном маршруте и отдельно диагностирует пустое тело. |
| [31](SpaceBattle.Server/Middleware/StrictJsonMiddleware.cs#L31), [43](SpaceBattle.Server/Middleware/StrictJsonMiddleware.cs#L43), [49](SpaceBattle.Server/Middleware/StrictJsonMiddleware.cs#L49), [75](SpaceBattle.Server/Middleware/StrictJsonMiddleware.cs#L75), [86](SpaceBattle.Server/Middleware/StrictJsonMiddleware.cs#L86), [89](SpaceBattle.Server/Middleware/StrictJsonMiddleware.cs#L89) | Оставить | Схема проверяет типы, непустые строки, допустимые и уникальные имена полей и наличие всех обязательных свойств. Сохраняет порядок отчёта об ошибках. |

#### UnhandledExceptionMiddleware.cs

| Строки | Решение | Причина |
|---|---|---|
| [48](SpaceBattle.Server/Middleware/UnhandledExceptionMiddleware.cs#L48) | Оставить | Универсальная ошибка 500 отправляется только если ответ ещё не начат. |

#### PartitionedCommandQueue.cs

| Строки | Решение | Причина |
|---|---|---|
| [107](SpaceBattle.Server/Queues/PartitionedCommandQueue.cs#L107), [114](SpaceBattle.Server/Queues/PartitionedCommandQueue.cs#L114), [139](SpaceBattle.Server/Queues/PartitionedCommandQueue.cs#L139), [157](SpaceBattle.Server/Queues/PartitionedCommandQueue.cs#L157) | Оставить | Индекс проверяется на обоих краях до доступа к массивам и операциям над секцией. |
| [117](SpaceBattle.Server/Queues/PartitionedCommandQueue.cs#L117), [120](SpaceBattle.Server/Queues/PartitionedCommandQueue.cs#L120), [122](SpaceBattle.Server/Queues/PartitionedCommandQueue.cs#L122), [126](SpaceBattle.Server/Queues/PartitionedCommandQueue.cs#L126), [142](SpaceBattle.Server/Queues/PartitionedCommandQueue.cs#L142) | Оставить | Различают остановленную очередь, незавершённую работу и принудительную остановку; повторные операции используют атомарный переход. |
| [159](SpaceBattle.Server/Queues/PartitionedCommandQueue.cs#L159), [162](SpaceBattle.Server/Queues/PartitionedCommandQueue.cs#L162) | Оставить | Отмена клиента обрабатывается до отправки, а устаревший канал даёт предусмотренную повторную попытку. |
| [189](SpaceBattle.Server/Queues/PartitionedCommandQueue.cs#L189), [192](SpaceBattle.Server/Queues/PartitionedCommandQueue.cs#L192), [195](SpaceBattle.Server/Queues/PartitionedCommandQueue.cs#L195), [202](SpaceBattle.Server/Queues/PartitionedCommandQueue.cs#L202), [204](SpaceBattle.Server/Queues/PartitionedCommandQueue.cs#L204), [207](SpaceBattle.Server/Queues/PartitionedCommandQueue.cs#L207), [225](SpaceBattle.Server/Queues/PartitionedCommandQueue.cs#L225), [238](SpaceBattle.Server/Queues/PartitionedCommandQueue.cs#L238) | Оставить | Проверки разделяют жизненный цикл, успешную запись, смену канала, переполнение и остановку между попытками. Для повторных проверок важна возможность изменения состояния. |
| [249](SpaceBattle.Server/Queues/PartitionedCommandQueue.cs#L249) | Оставить | Атомарный обмен делает завершение идемпотентным для конкурирующих вызовов. |
| [297](SpaceBattle.Server/Queues/PartitionedCommandQueue.cs#L297), [299](SpaceBattle.Server/Queues/PartitionedCommandQueue.cs#L299) | Оставить | Учёт незавершённого чтения и снятой команды вызывается для разных исходов. Nullable-команда не используется без проверки. |

#### TokenBucketRateLimiter.cs

| Строки | Решение | Причина |
|---|---|---|
| [45](SpaceBattle.Server/RateLimiting/TokenBucketRateLimiter.cs#L45), [70](SpaceBattle.Server/RateLimiting/TokenBucketRateLimiter.cs#L70), [82](SpaceBattle.Server/RateLimiting/TokenBucketRateLimiter.cs#L82), [103](SpaceBattle.Server/RateLimiting/TokenBucketRateLimiter.cs#L103), [107](SpaceBattle.Server/RateLimiting/TokenBucketRateLimiter.cs#L107) | Оставить | Конечные параметры и положительные пределы нужны лимитеру. Ветви обеспечивают ленивое создание, расход токена и безопасное вытеснение записи только по необходимости. |

#### EntityKey.cs

| Строки | Решение | Причина |
|---|---|---|
| [47](SpaceBattle.Server/Routing/EntityKey.cs#L47), [61](SpaceBattle.Server/Routing/EntityKey.cs#L61) | Оставить | Разбор ключа отвергает неверную форму до индексирования, а неверную цифру до накопления значения. |

#### HashRoutingTable.cs

| Строки | Решение | Причина |
|---|---|---|
| [20](SpaceBattle.Server/Routing/HashRoutingTable.cs#L20), [34](SpaceBattle.Server/Routing/HashRoutingTable.cs#L34), [103](SpaceBattle.Server/Routing/HashRoutingTable.cs#L103) | Оставить | Положительное число секций и допустимый индекс нужны до работы с маршрутом и флагом остановки. |
| [45](SpaceBattle.Server/Routing/HashRoutingTable.cs#L45), [61](SpaceBattle.Server/Routing/HashRoutingTable.cs#L61), [65](SpaceBattle.Server/Routing/HashRoutingTable.cs#L65), [81](SpaceBattle.Server/Routing/HashRoutingTable.cs#L81), [84](SpaceBattle.Server/Routing/HashRoutingTable.cs#L84), [105](SpaceBattle.Server/Routing/HashRoutingTable.cs#L105) | Оставить | Различают ключ и имя, проверяют точное совпадение и не подменяют существующий маршрут при конфликте идентификаторов. |
| [117](SpaceBattle.Server/Routing/HashRoutingTable.cs#L117) | Оставить | Возвращает только работающую секцию, иначе продолжает поиск. |

#### InMemoryGameMigrationJournal.cs

| Строки | Решение | Причина |
|---|---|---|
| [27](SpaceBattle.Server/Routing/InMemoryGameMigrationJournal.cs#L27) | Оставить | Положительная ёмкость обязательна. Сохранять текущий контракт исключения, включая имя параметра. |

#### CommandWorkerService.cs

| Строки | Решение | Причина |
|---|---|---|
| [58](SpaceBattle.Server/Workers/CommandWorkerService.cs#L58), [65](SpaceBattle.Server/Workers/CommandWorkerService.cs#L65), [93](SpaceBattle.Server/Workers/CommandWorkerService.cs#L93), [95](SpaceBattle.Server/Workers/CommandWorkerService.cs#L95) | Оставить | Дожидаться нужно только незаконченной работы. Таймаут, отмена и штатное закрытие имеют разное поведение при остановке. |
| [136](SpaceBattle.Server/Workers/CommandWorkerService.cs#L136), [139](SpaceBattle.Server/Workers/CommandWorkerService.cs#L139), [151](SpaceBattle.Server/Workers/CommandWorkerService.cs#L151), [182](SpaceBattle.Server/Workers/CommandWorkerService.cs#L182) | Оставить | Исход команды определяет статус и отчёт, а системные и пользовательские команды пишутся в предусмотренные журналы. |
| [275](SpaceBattle.Server/Workers/CommandWorkerService.cs#L275), [292](SpaceBattle.Server/Workers/CommandWorkerService.cs#L292) | Оставить | Ветка пустого списка прекращает обработку, отмена пропускает ненужное ожидание. |

#### GameTickService.cs

| Строки | Решение | Причина |
|---|---|---|
| [37](SpaceBattle.Server/Workers/GameTickService.cs#L37), [43](SpaceBattle.Server/Workers/GameTickService.cs#L43) | Оставить | Новая игра получает начальный дедлайн. Автотик отправляется только при его достижении. |

#### WorkerDiagnosticsState.cs

| Строки | Решение | Причина |
|---|---|---|
| [81](SpaceBattle.Server/Workers/WorkerDiagnosticsState.cs#L81), [86](SpaceBattle.Server/Workers/WorkerDiagnosticsState.cs#L86), [95](SpaceBattle.Server/Workers/WorkerDiagnosticsState.cs#L95) | Оставить | Границы защищают массивы статистики. Счётчик ошибок увеличивается только при ошибке. |

#### ServerAdminOperationsTests.cs

| Строки | Решение | Причина |
|---|---|---|
| [47](SpaceBattle.Tests/ServerAdminOperationsTests.cs#L47), [746](SpaceBattle.Tests/ServerAdminOperationsTests.cs#L746) | Оставить | Ожидание заканчивается при успехе условия. Управляемый отказ имитирует сбой ровно при первой остановке. |

#### ServerArenaAndAiBattleTests.cs

| Строки | Решение | Причина |
|---|---|---|
| [143](SpaceBattle.Tests/ServerArenaAndAiBattleTests.cs#L143), [201](SpaceBattle.Tests/ServerArenaAndAiBattleTests.cs#L201) | Оставить | Тест должен дождаться нужного тика или конечного статуса. Отсутствие результата и промежуточный статус не означают успех. |

#### ServerCommandProcessingTests.cs

| Строки | Решение | Причина |
|---|---|---|
| [72](SpaceBattle.Tests/ServerCommandProcessingTests.cs#L72), [124](SpaceBattle.Tests/ServerCommandProcessingTests.cs#L124), [129](SpaceBattle.Tests/ServerCommandProcessingTests.cs#L129), [285](SpaceBattle.Tests/ServerCommandProcessingTests.cs#L285) | Оставить | Обнаружение пересечения команд, два вида намеренного отказа и ожидание финального статуса проверяют самостоятельные сценарии. |

#### ServerFixes1512Tests.cs

| Строки | Решение | Причина |
|---|---|---|
| [22](SpaceBattle.Tests/ServerFixes1512Tests.cs#L22), [120](SpaceBattle.Tests/ServerFixes1512Tests.cs#L120) | Оставить | Параметры передаются только при наличии переопределений; ожидание смены маршрута завершается после наблюдения нужной секции. |

#### ServerFixes1812Tests.cs

| Строки | Решение | Причина |
|---|---|---|
| [47](SpaceBattle.Tests/ServerFixes1812Tests.cs#L47) | Оставить | Обычный TryGetValue создаёт список только для новой секции. Переписывание через низкоуровневый доступ к словарю здесь усложнило бы тест. |
| [174](SpaceBattle.Tests/ServerFixes1812Tests.cs#L174) | Оставить | Проверка успеха выполняется при первом конечном статусе. Промежуточные состояния продолжает читать цикл. |

#### ServerFixesTests.cs

| Строки | Решение | Причина |
|---|---|---|
| [239](SpaceBattle.Tests/ServerFixesTests.cs#L239), [347](SpaceBattle.Tests/ServerFixesTests.cs#L347) | Оставить | Разные тесты ждут продвижения тиков или завершения команды. Оставить ранний выход только при требуемом результате. |

#### ServerIntegrationTests.cs

| Строки | Решение | Причина |
|---|---|---|
| [376](SpaceBattle.Tests/ServerIntegrationTests.cs#L376) | Оставить | Хост теста получает настройку DI только при переданном делегате; сигнатуру вызова и построение хоста сохраняем. |

#### ServerKeysIntegrationTests.cs

| Строки | Решение | Причина |
|---|---|---|
| [24](SpaceBattle.Tests/ServerKeysIntegrationTests.cs#L24), [69](SpaceBattle.Tests/ServerKeysIntegrationTests.cs#L69), [89](SpaceBattle.Tests/ServerKeysIntegrationTests.cs#L89), [352](SpaceBattle.Tests/ServerKeysIntegrationTests.cs#L352) | Оставить | Условное применение настроек, ожидание статуса, ожидание предиката и захват одноразовой точки синхронизации обслуживают разные сценарии. В проверке барьера важен атомарный обмен. |

#### ServerQueueAndShutdownTests.cs

| Строки | Решение | Причина |
|---|---|---|
| [367](SpaceBattle.Tests/ServerQueueAndShutdownTests.cs#L367), [381](SpaceBattle.Tests/ServerQueueAndShutdownTests.cs#L381) | Оставить | Синхронизация тестов прекращается при ожидаемом статусе или сигнале. Преждевременный выход сделал бы тест нестабильным. |

При последующем рефакторинге для кандидатов проверить невалидные полярные параметры и выходные аргументы парсера, условия доступа к кораблю, вызов логирования с обычным и отсутствующим логгером, статистику занятых воркеров, а также тело запроса ровно на лимите и на один байт больше. Изменения условий в исходники не вносились.

## Ревью тернарных выражений

Разобраны все **90** выражений. Предлагаю **73 оставить**, **3 убрать**, **10 пересмотреть при объединении повторяющейся логики** и **4 раскрыть для читаемости**. Последние две группы сохраняют условное поведение. Вложенные выражения посчитаны отдельно.

### Кандидаты на изменение

| Файл и строки | Решение | Как сохранить поведение |
|---|---|---|
| `PrepareAndSaveCollision.cs` [71](SpaceBattle.Lib/Collision/PrepareAndSaveCollision.cs#L71), [72](SpaceBattle.Lib/Collision/PrepareAndSaveCollision.cs#L72), [73](SpaceBattle.Lib/Collision/PrepareAndSaveCollision.cs#L73), [74](SpaceBattle.Lib/Collision/PrepareAndSaveCollision.cs#L74) | Объединить | Вычислять пару времён входа и выхода для одной оси общей операцией. Для неподвижной оси сохранить пару −∞ и +∞, а для отрицательной скорости сохранить действующий порядок нормализации интервала. |
| `GameRules.cs` [41](SpaceBattle.Server/Configuration/GameRules.cs#L41) | Убрать | Использовать GetValueOrDefault с EffectiveShipRules.Default. Значение по ключу, включая возможный null, должно сохраниться. |
| `GameDumpContracts.cs` [64](SpaceBattle.Server/Contracts/GameDumpContracts.cs#L64), [66](SpaceBattle.Server/Contracts/GameDumpContracts.cs#L66) | Раскрыть | Вынести линейный разбор в тело метода или геттера. Сначала полная дробь с положительным знаменателем, затем старые шаги с делителем 8, затем null. |
| `AdminController.cs` [24](SpaceBattle.Server/Controllers/AdminController.cs#L24) | Раскрыть | Вернуть BadRequest до await. Вызов StopWorkerAsync должен оставаться только на пути успешной проверки. |
| `GameSession.cs` [266](SpaceBattle.Server/Games/GameSession.cs#L266), [819](SpaceBattle.Server/Games/GameSession.cs#L819) | Объединить | Одно преобразование статуса в строку для обеих проекций. Сохранить точные значения in_progress и finished. |
| `PlayerShip.cs` [119](SpaceBattle.Server/Games/PlayerShip.cs#L119), [121](SpaceBattle.Server/Games/PlayerShip.cs#L121), [135](SpaceBattle.Server/Games/PlayerShip.cs#L135), [136](SpaceBattle.Server/Games/PlayerShip.cs#L136) | Объединить | Переиспользовать проекцию показателей топлива в снимках корабля. При отключённом топливе оба поля остаются null, при включённом значение 0 допустимо. |
| `GameApiService.cs` [133](SpaceBattle.Server/Hosting/GameApiService.cs#L133) | Раскрыть | Отделить пропуск отсутствующего снимка от построения строки и не менять сортировку. Вложенное получение глубины рассмотрено отдельно. |
| `GameApiService.cs` [134](SpaceBattle.Server/Hosting/GameApiService.cs#L134) | Убрать | Заменить внутренний выбор глубины на GetValueOrDefault(id). Отсутствующий int и сейчас даёт 0. |
| `ServerAdminOperationsUnitTests.cs` [268](SpaceBattle.Tests/ServerAdminOperationsUnitTests.cs#L268) | Убрать | Подставить массив участников через ?? до общего Select. Проверить, что пустой массив по-прежнему даёт пустой результат и что поля двух участников по умолчанию совпадают. |

### Оставить

| Файл и строки | Почему |
|---|---|
| `CollisionGeometry.cs` [51](SpaceBattle.Lib/Collision/CollisionGeometry.cs#L51) | После проверки длины допустимо деление. Для почти нулевого вектора сохраняется исходная точка. |
| `Angle.cs` [27](SpaceBattle.Lib/DataType/Angle.cs#L27) | Базовый случай алгоритма Евклида предотвращает вычисление остатка от деления на ноль. |
| `GameJournal.cs` [82](SpaceBattle.Server/CommandProcessing/GameJournal.cs#L82), [83](SpaceBattle.Server/CommandProcessing/GameJournal.cs#L83), [86](SpaceBattle.Server/CommandProcessing/GameJournal.cs#L86), [87](SpaceBattle.Server/CommandProcessing/GameJournal.cs#L87), [88](SpaceBattle.Server/CommandProcessing/GameJournal.cs#L88) | Короткие правила формирования журнала определяют пустые поля, системного автора и метаданные записи. |
| `SystemCommandDispatcher.cs` [34](SpaceBattle.Server/CommandProcessing/SystemCommandDispatcher.cs#L34), [47](SpaceBattle.Server/CommandProcessing/SystemCommandDispatcher.cs#L47), [73](SpaceBattle.Server/CommandProcessing/SystemCommandDispatcher.cs#L73) | По результату поиска и постановки в очередь выбираются фактический идентификатор, JSON-аргументы и вид результата без лишних вызовов. |
| `MigrateGameSystemCommandHandler.cs` [46](SpaceBattle.Server/CommandProcessing/SystemHandlers/MigrateGameSystemCommandHandler.cs#L46) | Один порог явно задаёт уровень записи о миграции. |
| `VelocityMath.cs` [44](SpaceBattle.Server/CommandProcessing/VelocityMath.cs#L44) | Поправка нормализует отрицательный остаток без изменения результата для уже нормализованного угла. |
| `GameRules.cs` [54](SpaceBattle.Server/Configuration/GameRules.cs#L54) | Запасной угол является правилом конфигурации, явно задан числитель и знаменатель. |
| `ServerOptionsValidator.cs` [128](SpaceBattle.Server/Configuration/ServerOptionsValidator.cs#L128) | Список ошибок непосредственно определяет итог валидации. |
| `AdminContracts.cs` [24](SpaceBattle.Server/Contracts/AdminContracts.cs#L24) | Флаг задаёт одно из двух значений внешнего контракта. |
| `CommandsController.cs` [12](SpaceBattle.Server/Controllers/CommandsController.cs#L12) | Короткий выбор HTTP-ответа сохраняет существующее тело ошибки. |
| `GamesController.cs` [14](SpaceBattle.Server/Controllers/GamesController.cs#L14), [20](SpaceBattle.Server/Controllers/GamesController.cs#L20) | Короткий выбор HTTP-ответа сохраняет существующее тело ошибки. |
| `SystemController.cs` [20](SpaceBattle.Server/Controllers/SystemController.cs#L20) | Готовность прямо определяет код ответа. |
| `GamePersistence.cs` [237](SpaceBattle.Server/Games/GamePersistence.cs#L237), [258](SpaceBattle.Server/Games/GamePersistence.cs#L258), [316](SpaceBattle.Server/Games/GamePersistence.cs#L316), [362](SpaceBattle.Server/Games/GamePersistence.cs#L362), [386](SpaceBattle.Server/Games/GamePersistence.cs#L386) | Значения по умолчанию нужны при сохранении и чтении дампа. Условия отличают отсутствующие данные от имеющихся, сохраняют имя первого слота и защищают доступ к координатам. |
| `GameRulesAdapter.cs` [65](SpaceBattle.Server/Games/GameRulesAdapter.cs#L65), [74](SpaceBattle.Server/Games/GameRulesAdapter.cs#L74), [101](SpaceBattle.Server/Games/GameRulesAdapter.cs#L101) | Ветви описывают необязательные правила корабля, топлива и снаряда, включая принятую трактовку неположительного запаса. |
| `GameSession.cs` [83](SpaceBattle.Server/Games/GameSession.cs#L83), [148](SpaceBattle.Server/Games/GameSession.cs#L148), [205](SpaceBattle.Server/Games/GameSession.cs#L205), [227](SpaceBattle.Server/Games/GameSession.cs#L227), [251](SpaceBattle.Server/Games/GameSession.cs#L251), [252](SpaceBattle.Server/Games/GameSession.cs#L252), [312](SpaceBattle.Server/Games/GameSession.cs#L312), [317](SpaceBattle.Server/Games/GameSession.cs#L317), [319](SpaceBattle.Server/Games/GameSession.cs#L319), [358](SpaceBattle.Server/Games/GameSession.cs#L358), [371](SpaceBattle.Server/Games/GameSession.cs#L371), [551](SpaceBattle.Server/Games/GameSession.cs#L551), [553](SpaceBattle.Server/Games/GameSession.cs#L553), [785](SpaceBattle.Server/Games/GameSession.cs#L785), [802](SpaceBattle.Server/Games/GameSession.cs#L802) | Короткие выражения задают значения снимка, сообщения, начальное состояние, целочисленные флаги, выбор победителя, знаки координат или защиту деления. Чтение цели миграции зависит от признака миграции. |
| `InMemoryGameRegistry.cs` [79](SpaceBattle.Server/Games/InMemoryGameRegistry.cs#L79) | Дата существует только при успешном разборе ключа и поиске записи. |
| `PlayerShip.cs` [139](SpaceBattle.Server/Games/PlayerShip.cs#L139) | Нулевая скорость означает отсутствие направления; для движения угол вычисляется по вектору. |
| `ServerMaintenanceState.cs` [7](SpaceBattle.Server/Health/ServerMaintenanceState.cs#L7) | Причина читается только при активной приостановке. Существующее volatile-чтение остаётся на этой ветке. |
| `GameApiService.cs` [39](SpaceBattle.Server/Hosting/GameApiService.cs#L39), [43](SpaceBattle.Server/Hosting/GameApiService.cs#L43), [52](SpaceBattle.Server/Hosting/GameApiService.cs#L52), [85](SpaceBattle.Server/Hosting/GameApiService.cs#L85), [86](SpaceBattle.Server/Hosting/GameApiService.cs#L86), [102](SpaceBattle.Server/Hosting/GameApiService.cs#L102), [148](SpaceBattle.Server/Hosting/GameApiService.cs#L148), [160](SpaceBattle.Server/Hosting/GameApiService.cs#L160), [161](SpaceBattle.Server/Hosting/GameApiService.cs#L161), [172](SpaceBattle.Server/Hosting/GameApiService.cs#L172), [175](SpaceBattle.Server/Hosting/GameApiService.cs#L175), [200](SpaceBattle.Server/Hosting/GameApiService.cs#L200), [285](SpaceBattle.Server/Hosting/GameApiService.cs#L285) | Значения и действия по умолчанию зависят от состояния API. Проверки защищают доступ к событиям, деление на ёмкость, обработку неполного запроса и вывод параметров миграции. |
| `CommandEndpointMiddleware.cs` [58](SpaceBattle.Server/Middleware/CommandEndpointMiddleware.cs#L58), [75](SpaceBattle.Server/Middleware/CommandEndpointMiddleware.cs#L75) | Существующая сессия определяет способ маршрутизации, а значение ship_id используется только если поле JSON существует. |
| `ServerMiddlewareBase.cs` [19](SpaceBattle.Server/Middleware/ServerMiddlewareBase.cs#L19) | Отсутствующее или неверно типизированное состояние запроса приводит к явному исключению. |
| `PartitionedCommandQueue.cs` [211](SpaceBattle.Server/Queues/PartitionedCommandQueue.cs#L211), [228](SpaceBattle.Server/Queues/PartitionedCommandQueue.cs#L228) | Текущая готовность очереди определяет точную причину отказа. Она важна для поведения вызвавшего кода. |
| `HashRoutingTable.cs` [37](SpaceBattle.Server/Routing/HashRoutingTable.cs#L37), [48](SpaceBattle.Server/Routing/HashRoutingTable.cs#L48), [56](SpaceBattle.Server/Routing/HashRoutingTable.cs#L56) | Флаг хранилища и маршруты по умолчанию читаются прямо из выражения. Маршрут по умолчанию вычисляется только при промахе. |
| `CommandWorkerService.cs` [287](SpaceBattle.Server/Workers/CommandWorkerService.cs#L287) | Поле ship_id читается только у подходящего JSON-объекта; запасное значение берётся из имени пользователя. |
| `GameTickService.cs` [56](SpaceBattle.Server/Workers/GameTickService.cs#L56), [58](SpaceBattle.Server/Workers/GameTickService.cs#L58) | Отсутствие ближайшего срока задаёт другие действия при накоплении и расчёте задержки. |
| `WorkerDiagnosticsState.cs` [123](SpaceBattle.Server/Workers/WorkerDiagnosticsState.cs#L123), [128](SpaceBattle.Server/Workers/WorkerDiagnosticsState.cs#L128) | Проверки отделяют окно по умолчанию от реально прошедшего времени и защищают индексирование массива. |
| `ServerKeysIntegrationTests.cs` [103](SpaceBattle.Tests/ServerKeysIntegrationTests.cs#L103) | Ожидаемая строка определяется тестовым сценарием в одном месте, независимо от реализации сервера. |
| `ServerKeysUnitTests.cs` [271](SpaceBattle.Tests/ServerKeysUnitTests.cs#L271) | Пустой список участников включает значения по умолчанию. Подстановка только по null изменила бы смысл. |

Перед будущими изменениями стоит проверить случаи отсутствующих данных, ноль и точные границы порогов, совместимость старых дампов, значения в снимках и прежние HTTP-ответы. Этот раздел описывает решения без правок C#.
