# Inventory

Сервис разделён на `ProductsFlow.Inventory.Domain`, `ProductsFlow.Inventory.Application` и `ProductsFlow.Inventory.Infrastructure`. Обработчики сгруппированы по сценариям, каждый публичный тип находится в отдельном файле. Новый код использует обычные классы, явные конструкторы, приватные readonly-поля без `_` и методы с блоками операторов.

## Целевая архитектура хранения (CQRS: PostgreSQL + MongoDB)

Для микросервиса `Inventory` зафиксировано полиглотное разделение баз данных по модели **CQRS**:

- **Write DB (основное хранилище данных / Source of Truth) — PostgreSQL:** хранит агрегаты `Inventory` и `Reservation`, `inventory_audit_log`, `outbox_messages`, `inbox_messages`, `processed_messages` и транспортную схему `inventory_inbox`. Все команды записи (`AdjustInventoryStock`, `Reserve`, `Allocate`, `Release`, TTL-очистка) и операции саги выполняются строго в PostgreSQL с ACID-транзакциями, `CHECK`-ограничениями (`reserved <= quantity`) и пессимистическими блокировками (`FOR UPDATE`, `SKIP LOCKED`).
- **Read DB (база для чтения / Read-Model) — MongoDB (документная NoSQL БД):** выделенное документное хранилище для сценариев чтения (денормализованные проекции остатков, карточек резервов со встроенными позициями `lines` и выборок HTTP API без реляционных `JOIN`). Запись бизнес-команд напрямую в MongoDB запрещена.
- **Синхронизация и согласованность:** проекции в MongoDB обновляются асинхронно из событий transactional outbox (`inventory.adjusted.v1`, `inventory.reserved.v1`, `inventory.allocated.v1`, `inventory.released.v1`) отдельным фоновым воркером. Применение событий должно быть идемпотентным (устойчивым к `at-least-once` и нарушению порядка); проекции допускают полную пересборку из PostgreSQL. На контуре чтения действует модель *eventual consistency*, тогда как проверки доступности при записи и резервировании всегда выполняются по PostgreSQL.
- **Целевое разделение модулей:** слой записи PostgreSQL (`ProductsFlow.Inventory.Persistence.Postgres` / текущий `ProductsFlow.Inventory.Infrastructure`), слой чтения MongoDB (`ProductsFlow.Inventory.ReadModel.MongoDb`) и выделенный хост проекций (`ProductsFlow.Inventory.Host.ReadModelWorker`).

## Регистрация

```csharp
services.AddInventoryInfrastructure(connectionString);
services.AddInventoryApplication(options => options.TimeToLiveMinutes = 15);
```

`IInventoryUnitOfWorkFactory` создаёт отдельную DI-область, один `InventoryDbContext` и транзакцию. Остатки и резервы используют общий контекст; репозитории не создают друг друга или дополнительные контексты. `TimeProvider` можно зарегистрировать перед инфраструктурой для воспроизводимых времени аудита и срока резерва.

```csharp
await using var unitOfWork = await factory.BeginAsync(cancellationToken);

var result = await reserveHandler.HandleAsync(command, unitOfWork, cancellationToken);

if (result.IsSuccess)
{
    await unitOfWork.CommitAsync(cancellationToken);
}
```

Освобождение без commit откатывает изменения. Обработчики reserve/allocate/release сами не завершают транзакцию: транспорт должен сохранить inbox и результат в той же физической транзакции, выполнить commit, затем ACK. Ошибка записи или нарушение согласованности счётчиков прерывает обработку; транзакцию необходимо откатить.

## Перенесённые сценарии

- `AdjustInventoryStockCommandHandler`: проверяет подтверждённого администратора и причину корректировки, открывает свою транзакцию, сохраняет остаток, аудит и `inventory.adjusted.v1`. Отсутствующий товар возвращает `inventory_not_found`, уменьшение ниже reserved — `negative_stock_adjustment`. HTTP-адаптер должен получать актуальную роль от доверенной аутентификации/Identity.
- `ReserveInventoryLinesCommandHandler`: обрабатывает строки по product ID, отмечает доступные как Confirmed, остальные как Unavailable и сохраняет один резерв на order ID. Повтор существующего заказа не меняет reserved и срок действия. Проигравшая конкурентная вставка освобождает только собственные подтверждённые количества.
- `AllocateInventoryReservationCommandHandler`: переводит Active в Allocated, не меняя reserved. Отсутствующий или уже неактивный резерв даёт успешный no-op.
- `ReleaseInventoryReservationCommandHandler`: освобождает подтверждённые строки в стабильном порядке и сохраняет Released/Expired с соответствующим фактом. Повтор не уменьшает reserved повторно. Тот же сценарий используется для ручной команды и будущего TTL-sweep.

Пустой набор строк резервирования допустим, как в исходной реализации. Некорректные идентификаторы и неположительные количества отклоняются до изменения остатков. Положительный TTL проверяется Options при получении обработчика и при старте host.

## Присоединение к транзакции сообщения

`PostgresInventoryUnitOfWorkFactory.AttachAsync` создаёт DI-область поверх уже открытого PostgreSQL-подключения и транзакции. Метаданные инициатора и trace context передаются явно. Освобождение области не закрывает подключение и не отменяет внешнюю транзакцию; commit и rollback такого unit of work запрещены, их выполняет владелец inbox.

Этот адаптер использует `ProductsFlow.Inventory.Worker`. Application получает `IInventoryUnitOfWork` и работает с ним независимо от транспорта.

## Хранение и проверки

Составные записи защищены savepoint: сбой после настоящего добавления outbox откатывает состояние и сообщения. Остатки блокируются через EF LINQ `ForUpdate`, просроченные Active-резервы выбираются через `SkipLocked`. Allocated не попадает в выборку TTL. Время аудита передаётся из TimeProvider и записывается в прежний `timestamp without time zone` как UTC без метки зоны.

Основная схема Inventory описана в `Migrations/001_initial.sql`. Новые интеграционные сценарии создают тестовую схему через EF Core. Миграция worker управляет таблицами транспорта в схеме `inventory_inbox`. Агрегаты Inventory и Reservation продолжают храниться в таблицах состояния.

Проверки используют настоящую PostgreSQL: частичная доступность, повторы, конкурирующая вставка после одновременного чтения отсутствующего резерва, откат после записи outbox, освобождение по TTL, административная корректировка и владение внешней транзакцией. Сохранены проверки совместимости со старой схемой и общей транзакцией inbox.

## Запуск MassTransit worker

Worker читает складские команды Reserve, Allocate и Release из постоянной очереди `inventory-order-saga`. Резерв, остатки, доменный outbox и ответ саге фиксируются в одной транзакции PostgreSQL. Inbox MassTransit распознаёт повторную доставку по `MessageId` в течение семи дней. При повторном запросе с новым `MessageId` действуют правила операций над резервом. Ответ на освобождение сохраняет `CompensationVersion`. Если выделяемый резерв отсутствует, истёк или освобождён, Order ждёт таймаута и запускает компенсацию.

Подключение `ConnectionStrings__Inventory` должно указывать на базу с основной схемой Inventory. Команда `--migrate` добавляет схему `inventory_inbox` и историю EF-миграций.

```bash
dotnet run --project backend/services/Inventory/src/ProductsFlow.Inventory.Worker -- --migrate
dotnet run --project backend/services/Inventory/src/ProductsFlow.Inventory.Worker
```

Для обычного запуска нужны `RabbitMq__Address`, `RabbitMq__Username` и `RabbitMq__Password`. Срок резервирования задаётся в минутах через `Inventory__Reservation__TimeToLiveMinutes`, по умолчанию 15. Order и Inventory должны использовать один RabbitMQ virtual host.

Order отправляет складские операции через новый контракт `OrderInventoryCommand`. Обновляйте воркеры согласованно. Складские сообщения старого типа `OrderSagaCommand` в незавершённых сагах или outbox следует обработать в прежнем потоке до переключения.

HTTP API Inventory, документная Read DB на MongoDB с воркером проекций, фоновое освобождение просроченных резервов и worker публикации доменных событий Inventory остаются отдельными этапами.
