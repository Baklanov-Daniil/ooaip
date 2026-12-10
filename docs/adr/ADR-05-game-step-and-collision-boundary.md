# ADR-05: Game step and collision boundary

## Контекст

Команда из web-интерфейса не должна напрямую менять координаты корабля. Иначе UI может
обойти ограничение арены и общую физику, а остановленная simulation продолжает изменять
состояние.

## Решили

`Move` и `Thrust` являются intent-командами: они меняют только velocity/active intent.
Фактическое перемещение выполняется только в `GameSession.StepTick`. В этом же single-writer
участке сначала применяются границы арены, затем проверяются столкновения кораблей; при
столкновении оба корпуса возвращаются на последние валидные позиции и останавливаются.

Так сохраняется FIFO очереди и единая атомарная граница simulation step.

## Где смотреть реализацию

- `SpaceBattle.Server/CommandProcessing/Handlers/MoveCommandHandler.cs`;
- `SpaceBattle.Server/Games/GameSession.cs`;
- `SpaceBattle.Server/Workers/GameTickService.cs`.