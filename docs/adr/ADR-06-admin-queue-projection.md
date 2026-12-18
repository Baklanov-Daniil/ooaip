# ADR-06: Read-only admin queue projection

## Контекст

Операторам требуется видеть загрузку worker-ов, pending-команды по игре и текущее состояние
игры, не вмешиваясь в command processing.

## Решили

`PartitionedCommandQueue` публикует in-memory диагностическую проекцию, а `GET /admin/queues`
собирает её с immutable game snapshots. Панель `/admin.html` обновляет данные периодически
и открывает выбранную игру через обычный public snapshot endpoint.

Проекция read-only и не является control plane: authentication, RBAC и отдельный listener
должны быть добавлены до production-развёртывания.