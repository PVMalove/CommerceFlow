# Паттерны: CQRS, Event Sourcing, Polyglot Persistence и Projections

> Подробный разбор того, как устроены запись, чтение, версионирование событий и полиглотное хранение в ProductsFlow (прежде всего на эталонном сервисе `Catalog`).

---

## 1. CQRS (Command Query Responsibility Segregation)

### Теория и 3 уровня зрелости CQRS

Идея CQRS (Бертран Мейер → Грег Янг) — **разделить модель, изменяющую состояние (Write / Command), и модель, читающую состояние (Read / Query)**, потому что у них принципиально разные профили нагрузки, требования к согласованности и структуры данных:

| Уровень CQRS | Как устроен | Когда нужен | Где в ProductsFlow |
| --- | --- | --- | --- |
| **Уровень 1 (Код)** | Одна БД, но разные классы-обработчики команд и запросов (`ICommandHandler` / `IQueryHandler`), разные DTO | Всегда полезен в нетривиальных сервисах — убирает «толстые» сервисы | `Identity`, `Order`, `Support`, `Inventory` |
| **Уровень 2 (Две модели в одной БД)** | Write через EF Core/агрегаты, Read через `AsNoTracking` / Dapper / SQL Views / `EF.CompileAsyncQuery` | Высокий read/write ratio, сложные списки и фильтры | `Catalog` (синхронная проекция + Event Store в SQL Server) |
| **Уровень 3 (Разные БД — Polyglot CQRS)** | Write DB (SQL Server / Postgres) публикует события → асинхронные проекторы строят денормализованные Read-модели в других движках (Postgres Read-Model, OpenSearch, Redis) | Высоконагруженный каталог, полнотекстовый поиск, агрегация данных из 4 сервисов | **`Catalog` (эталон платформы)** |

### Почему в ProductsFlow CQRS реализован БЕЗ MediatR

В `libs/ProductsFlow.Kernel.Platform/Cqrs/` определены всего 3 минимальных интерфейса:
- `ICommand` / `ICommand<TResponse>` + `ICommandHandler<in TCommand>` / `ICommandHandler<in TCommand, TResponse>`
- `IQuery<TResponse>` + `IQueryHandler<in TQuery, TResponse>`

**Сравнение с MediatR:**
- **MediatR** прячет зависимости за единым `ISender.Send(command)`: в конструкторе не видно, что вызывает endpoint, присутствует runtime-диспетчеризация через reflection/wrapper-объекты, а стек вызовов длиннее.
- **Прямые обработчики + Scrutor Decorators** (`Catalog.Application/Inject.cs`):
  - Endpoint получает конкретный `ICommandHandler<CreateProductCommand, ProductView>` — явная зависимость, проверяется на старте DI.
  - Сквозные задачи (Cross-Cutting Concerns) подключаются open-generic декораторами через `services.Decorate(...)`:

```mermaid
flowchart LR
    HTTP["Minimal API<br/>IEndpoint (REPR)"] --> D1["LoggingDecorator<br/>([LoggerMessage] zero-alloc)"]
    D1 --> D2["MetricsDecorator<br/>(OpenTelemetry Meter)"]
    D2 --> D3["ValidationDecorator<br/>(Singleton FluentValidation)"]
    D3 --> H["Command/Query Handler"]
    H --> UOW["Unit of Work / ReadModel"]
```

**Важная деталь Scrutor:** вызовы `services.Decorate` наматываются **изнутри наружу**:
```csharp
services.Decorate(typeof(ICommandHandler<,>), typeof(ValidationCommandHandlerDecorator<,>)); // ближе к Handler
services.Decorate(typeof(ICommandHandler<,>), typeof(MetricsCommandHandlerDecorator<,>));    // средний слой
services.Decorate(typeof(ICommandHandler<,>), typeof(LoggingCommandHandlerDecorator<,>));    // внешний слой
```
Поэтому запрос входит в порядке `Logging → Metrics → Validation → Handler`: даже отклонённые валидацией команды логируются и попадают в метрики, но не открывают транзакцию БД.

---

## 2. Event Sourcing (ES) на примере агрегата `Product`

### Суть Event Sourcing
В классическом CRUD в таблице хранится только **последнее состояние** (при `UPDATE` старое значение стирается).
В **Event Sourcing** источником истины является **неизменяемый append-only журнал доменных событий (Event Stream)** для каждого агрегата (`Product-{id}`):
1. `ProductCreatedEvent` (v1)
2. `ProductUpdatedEvent` (v2)
3. `ProductDeactivatedEvent` (v3)
4. `ProductActivatedEvent` (v4)
5. `ProductDeletedEvent` (v5)

Текущее состояние агрегата — это **результат левой свёртки (fold)** всех его событий через чистую детерминированную функцию `ProductStateEvolver`:
$$\text{State}_n = \text{Evolve}(\text{State}_{n-1}, \text{Event}_n)$$

### Как устроен `Product` в `ProductsFlow.Catalog.Domain`
- Наследует базовый `EventSourcedAggregate<ProductId, ProductDomainEvent>`.
- Состояние хранится одной значимой структурой `private ProductStateData state;` inline (без десятков мутируемых `private set`-свойств).
- Любая команда (`Create`, `Update`, `Activate`, `Deactivate`, `MarkDeleted`) **не мутирует поля напрямую** — она:
  1. Проверяет инварианты (возвращая `Result<T, DomainError>` при нарушении).
  2. Создаёт доменное событие с явным `occurredAtUtc` (полученным из `TimeProvider` в слое Application — домен не вызывает `DateTime.UtcNow`!).
  3. Вызывает `Apply(event)` → `state = ProductStateEvolver.Apply(state, event)` и добавляет событие в буфер незафиксированных событий `Events`.
- При сохранении `SqlServerEventStore` записывает новые события в поток с проверкой **`ExpectedVersion`** (оптимистичная блокировка) под строчной блокировкой `WITH (UPDLOCK, ROWLOCK)`. Если два процесса одновременно загрузили версию 3 и оба пытаются дописать версию 4 — второй получает конфликт конкурентности и откатывается.

### Snapshots (Снимки) и почему в `Catalog` они лёгкие
Если у агрегата накопились тысячи событий, перечитывать весь поток с версии 1 дорого.
- **Snapshot** сохраняет свёрнутый `ProductStateData` на версии $N$; загрузка читает последний снимок + события с версии $N+1$.
- В `Catalog` при сохранении событий в ту же транзакцию обновляется **синхронная проекция** (таблица `products`), поэтому обычные запросы на чтение и проверка существования/tenant-видимости не переигрывают поток событий вообще.

### Версионирование событий и Upcasting
События в Event Store **неизменяемы** — нельзя задним числом отредактировать старые записи.
- При эволюции схемы применяются:
  1. **Новые версии событий** (`product.created.v2` с `tenant_id`, в отличие от legacy v1).
  2. **Обратная совместимость десериализации** (optional-поля с дефолтами).
  3. **Upcasters** — адаптеры, преобразующие событие v1 в структуру v2 при чтении из Event Store.

---

## 3. Polyglot Persistence и Projections в `Catalog`

```mermaid
flowchart TB
    API["Catalog Host.Api<br/>(HTTP Minimal API + gRPC)"]
    API -->|"Write: ES + Sync Projection + Outbox"| SQL["MS SQL Server<br/>(Write DB)"]
    API -->|"Read Cards (агрегация 4 сервисов)"| PG["PostgreSQL<br/>(Read-Model DB)"]
    API -->|"Full-text Search + Facets"| OS["OpenSearch"]
    API -->|"1st page cache (с tenant в ключе)"| REDIS["Redis"]
    API -->|"Binary uploads / Presigned URLs"| S3["MinIO / S3"]

    SQL -->|"WITH (UPDLOCK, READPAST, ROWLOCK)"| OUTBOX["Catalog.Host.OutboxWorker"]
    OUTBOX -->|"productsflow.events"| MQ["RabbitMQ"]

    MQ -->|"product.*.v2, user.*, inventory.*, order.*"| RMW["Catalog.Host.ReadModelWorker"]
    RMW --> PG

    MQ -->|"product.*.v2, user.*"| SW["Catalog.Host.SearchWorker"]
    SW --> OS

    MQ -->|"catalog.user-events"| OW["Catalog.Host.OwnerWorker"]
    OW --> SQL
```

### Зачем 5 хранилищ в одном сервисе и какие задачи решает каждое

1. **MS SQL Server (Write DB):** ACID-транзакции для Event Store, синхронной проекции товаров, `owner_read_model`, `catalog_tenant_memberships`, `processed_identity_events` и `outbox_messages`.
2. **PostgreSQL (Cross-Service Read-Model DB):** хранит денормализованную карточку товара (`catalog_product_cards`), объединяя данные сразу из **четырёх** сервисов (`Catalog` + `Identity` + `Inventory` остатки + `Order` статистика продаж) — без единого синхронного HTTP/gRPC-запроса при открытии витрины!
3. **OpenSearch:** полнотекстовый поиск, морфология, фильтрация, сортировка и глубокая пагинация через `search_after`.
4. **Redis:** кэш первой страницы поиска и карточек с обязательным включением `tenant_id` в ключ кэша (иначе возможна утечка чужого tenant!).
5. **MinIO / S3:** хранение бинарных изображений вне БД; загрузка идёт под закрытым ключом, указатель меняется только после прохождения транзакционного барьера записи.

### Защита проекций от рассогласования (Eventual Consistency)
В распределённой системе события из RabbitMQ могут прийти **не по порядку (out-of-order)** или **повторно (duplicates)**:
- **Revision-aware indexing (`SearchRevision`):** каждое изменение товара увеличивает `SearchRevision`. `SearchWorker` и `ReadModelWorker` применяют обновление только если `incoming.Revision > stored.Revision` (или через `external` version в OpenSearch).
- **Deny-by-Default в `SearchWorker`:** если пришло `product.created.v2`, а событие от `Identity` по владельцу ещё не дошло, `owner_search_state` считает `ownerIsActive = false` — товар индексируется скрытым и мгновенно открывается при приходе `user.registered.v1` / `user.activated.v1` (без синхронных HTTP-вызовов в Identity!).
- **Tenant-изоляция проекций:** обновления и tombstone чужого `tenant_id` не могут перезаписать уже привязанную карточку.

---

## 4. Пагинация: почему Offset (`SKIP/TAKE`) ломается на больших объёмах и как работает Keyset/Cursor

| Критерий | Offset Pagination (`OFFSET 100000 LIMIT 20`) | Keyset / Cursor Pagination (`WHERE (sort_col, id) > (@last, @lastId) LIMIT 20`) |
| --- | --- | --- |
| Сложность SQL | $O(N + K)$ — СУБД читает и выбрасывает первые 100 000 строк | **$O(\log N + K)$** — мгновенный переход по B-Tree индексу |
| Консистентность при вставках | Дубли и пропуски строк, если в начало добавился новый товар | Стабильная выборка без сдвига окна |
| OpenSearch | `from + size` жёстко ограничен (`max_result_window = 10 000`) | `search_after` + tie-breaker работает на любой глубине |
| В ProductsFlow | Не используется на больших списках | `CatalogCursorCodec`, `SearchCursorCodec`, `CatalogListCursor` (Base64Url-кодированный курсор с валидацией sort-полей и tie-breaker `id`) |

---

## 5. Vertical Slice REPR в Minimal API

В `Catalog.Host.Api` и `Order.Host.Api` вместо MVC-контроллеров используется **REPR (Request → Endpoint → Response)**:
- Один бизнес-сценарий = один небольшой `sealed class ...Endpoint : IEndpoint`.
- Автоматическая регистрация через Scrutor (`AssignableTo<IEndpoint>()`).
- В `Program.cs` / `Inject.cs` каждый `IEndpoint.MapEndpoint(app)` регистрирует маршрут Minimal API с `static`-лямбдой (zero closure allocation) и фильтром валидации `WithRequestValidation`.

---

## 6. Вопросы для самопроверки и собеседования

1. Чем отличается CQRS Уровня 1 (разделение хендлеров) от Уровня 3 (разные БД)? Когда Уровень 3 является преждевременной оптимизацией (over-engineering)?
2. Почему в `Catalog.Application` валидаторы `FluentValidation` регистрируются как `Singleton`, а хендлеры — как `Transient`?
3. Как работает оптимистичная блокировка (`ExpectedVersion`) в Event Sourcing? Что произойдёт, если два клиента одновременно обновляют один `Product`?
4. Почему в `SearchWorker` действует принцип *Deny-by-Default* при отсутствии записи о владельце, вместо того чтобы сделать HTTP-запрос в `Identity`?
5. Как решается проблема out-of-order доставки событий в Read-Model и OpenSearch?
6. Почему `OFFSET 500000 LIMIT 20` деградирует даже при наличии B-Tree индекса, и как это решает keyset pagination (`CatalogListCursor`)?
7. Что произойдёт с загруженным файлом в S3/MinIO, если загрузка в S3 прошла успешно, а последующая write-транзакция в БД откатилась (например, из-за деактивации владельца)? Как это убирать?
