# ProductsFlow.Messaging.RabbitMq

Адаптеры RabbitMQ Client для общих контрактов `ProductsFlow.Kernel.Platform`. Сервисы транспорта создаются через DI; подключением управляет host конкретного процесса.

## Публикация outbox

```csharp
services.AddRabbitMqOutboxTransport();
```

`RabbitMqOutboxTransportFactory` открывает выделенный канал с publisher confirms и отслеживанием подтверждений. Получайте фабрику через конструктор; после `CreateAsync(connection, cancellationToken)` освобождайте транспорт через `await using`. Подключение остаётся у вызывающего. Статический `RabbitMqOutboxTransport.CreateAsync` удалён; используется DI-фабрика.

`PublishAsync` отправляет persistent JSON в `productsflow.events`, routing key равен типу события. `MessageId` сохраняет числовой ID outbox, `Type` — имя события, `Timestamp` — время возникновения. Передаются только разрешённые поля trace context. Публикация использует `mandatory`: отсутствие маршрута, отрицательное подтверждение или ошибка AMQP возвращают `false`. Отмена и таймаут управляются вызывающим издателем. `IsOpen` помогает обнаружить необходимость создания нового транспорта; закрытый канал не восстанавливается самим адаптером.

Транспорт не обновляет БД. `OutboxPublisher` сохраняет результаты в отдельной транзакции через `IOutboxTransactionFactory`; получателю необходима идемпотентность на случай повторной доставки после подтверждения брокера и до commit БД. Примеры хостов — [`Catalog.Host.OutboxWorker`](../../services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.OutboxWorker/Inject.cs) и [`Identity.Host.OutboxWorker`](../../services/Identity/src/Hosts/ProductsFlow.Identity.Host.OutboxWorker/Inject.cs).

## Потребление событий

```csharp
services.AddRabbitMqEventConsumers();
```

`RabbitMqEventConsumerFactory.DeclareAsync` объявляет обменники, durable quorum-очередь, routing keys, TTL-очереди повторов и DLQ. `StartAsync` создаёт выделенные каналы потребления и подтверждаемой публикации повторов. Подписку нужно освобождать через `await using`; её `Completion` завершается при закрытии канала или отмене подписки брокером, чтобы host мог восстановить подключение.

Обработчик получает `IncomingEvent` и завершает свою транзакцию до возврата. После успешного завершения общий конвейер отправляет ACK; после исключения сначала подтверждает публикацию повтора, затем ACK исходного сообщения. После исчерпания повторов сообщение направляется в DLQ. Отмена освобождаемой подписки оставляет незавершённую доставку для повторной отправки брокером.

Тело `IncomingEvent.Body` заимствовано у RabbitMQ и действительно только до завершения callback. Тип берётся из AMQP `Type`, при его отсутствии — из исходного routing key; нормализованный тип сохраняется в повторах. Метаданные повторов сохраняют исходные ID, correlation ID и timestamp. В прикладной trace context допускаются только ограниченные по длине `traceparent` и `tracestate`; тела и секретные заголовки не журналируются библиотекой.
