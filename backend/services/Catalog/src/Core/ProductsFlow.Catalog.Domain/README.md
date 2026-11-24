# ProductsFlow.Catalog.Domain — Памятка слоя

Центральный, полностью изолированный **доменный слой** микросервиса `Catalog`.

## Структура слоя

```text
ProductsFlow.Catalog.Domain/
├── Aggregates/
│   └── Product.cs                  # EventSourcedAggregate<ProductId, ProductDomainEvent> + inline ProductStateData
├── DomainEvents/
│   ├── ProductDomainEvent.cs       # Закрытая иерархия событий (IDomainEvent, ProductEventType)
│   ├── ProductCreatedEvent.cs      # product.created.v2
│   ├── ProductImportedEvent.cs     # product.imported.v1 (PublishesToOutbox = false)
│   ├── ProductUpdatedEvent.cs      # product.updated.v2
│   ├── ProductActivatedEvent.cs    # product.activated.v2
│   ├── ProductDeactivatedEvent.cs  # product.deactivated.v2
│   └── ProductDeletedEvent.cs      # product.deleted.v2 (tombstone без полей карточки)
├── Entities/
│   └── ProductImage.cs             # Entity<ProductId> (CSharpFunctionalExtensions) + Create / Reconstitute
├── Enums/
│   ├── ProductStatus.cs            # Обычный enum Active | Inactive | Deleted (4 байта, без поведения)
│   ├── ProductAuditAction.cs       # Обычный enum действий аудита (4 байта) + ProductAuditActionExtensions.ToActionName()
│   ├── ProductEventType.cs         # Smart Enum (Enumeration): wire-имена + IsInitial, IsTerminal, PublishesToOutbox
│   └── ImageContentType.cs         # Smart Enum (Enumeration): MIME whitelist image/jpeg|png|webp + FileExtension
├── Errors/
│   └── ProductErrors.cs            # Именованные фабрики ошибок с устойчивыми snake_case-кодами
├── Repositories/
│   ├── IProductRepository.cs       # Чистый ES-порт: GetByIdAsync(id, forUpdate), AddAsync, SaveAsync + Image/List
│   ├── IOwnerReadModel.cs
│   ├── IProductAuditReader.cs
│   └── IProcessedIdentityEventRepository.cs
├── Services/
│   ├── ProductStateEvolver.cs      # Гибридный zero-alloc Evolve(in ProductStateData, ...) + Evolve(ProductState?, ...)
│   ├── ProductVisibilityPolicy.cs  # Политика видимости карточки (ADR 0008)
│   └── CheckoutEligibilityPolicy.cs # Строгая политика оформления заказа (deleted → owner inactive → product inactive)
├── Snapshots/
│   ├── ProductState.cs             # sealed record для событий, проекций и чтения витрины
│   └── ProductStateData.cs         # readonly record struct для zero-alloc replay внутри Product
├── Specifications/                 # Курсоры, сортировки, DTO чтения витрины и аудита
├── UnitOfWork/                     # ICatalogUnitOfWork, ICatalogUnitOfWorkFactory
└── ValueObjects/
    ├── ProductId.cs                # readonly record struct : IComparable<ProductId>
    ├── OwnerId.cs                  # readonly record struct : IComparable<OwnerId>
    ├── ProductName.cs              # readonly record struct (3..100 символов)
    ├── ProductCategory.cs          # readonly record struct (3..100 символов)
    ├── ProductPrice.cs             # readonly record struct (decimal >= 0, FromDouble, ToKopecks AwayFromZero)
    ├── SearchRevision.cs           # readonly record struct (>= 1, Next() с защитой от overflow через Result)
    ├── ImageSizeBytes.cs           # readonly record struct (1..5 МБ)
    └── Viewer.cs                   # readonly record struct (OwnerId? UserId, bool IsAdmin)
```

## Правила и технические решения слоя

1. **Нулевые инфраструктурные зависимости:** проект ссылается только на `ProductsFlow.Kernel.Domain` (`CSharpFunctionalExtensions`). Никаких ASP.NET Core, EF Core, RabbitMQ, JSON, gRPC, HTTP или DI.
2. **Наследование от `CSharpFunctionalExtensions.Entity<TId>` vs `readonly record struct` для VO:**
   - Сущности и корни агрегатов (`Product` через `EventSourcedAggregate<TId, TEvent>`, `ProductImage`) наследуют `CSharpFunctionalExtensions.Entity<TId>` — идентичность по типизированному ID (`ProductId`), корректные `Equals`/`GetHashCode`/`==`/`!=`.
   - Компактные Value Objects реализованы как `readonly record struct` вместо ссылочного `CSharpFunctionalExtensions.ValueObject`, потому что базовый `class ValueObject` аллоцирует объект в SOH (`Object Header` 8 Б + `MethodTable*` 8 Б + кэш хэша) и при сравнении `==` через `IEnumerable<object> GetEqualityComponents()` создаёт 2 итератора и боксит значимые поля (`Guid`, `decimal`, `int`). `readonly record struct` хранится inline без заголовков, не порождает защитных копий (defensive copies) и сравнивается по значению без боксинга.
3. **Обычный `enum` vs Smart Enum (`Enumeration`):**
   - Обычный `enum` (4 байта, compile-time `switch expression`, 0 объектов в куче) используется по умолчанию везде, где нет поведения и набора метаданных: `ProductStatus`, `ProductAuditAction` (+ `ToActionName()`), `ProductListSortOption`.
   - Smart Enum (`ProductsFlow.Kernel.Domain.Primitives.Enumeration`, кэшируемый один раз на тип в `FrozenDictionary` + `ImmutableArray`) применяется **точечно** только там, где у каждого значения есть внешнее строковое имя и связанные бизнес-свойства/правила: `ProductEventType` (`IsInitial`, `IsTerminal`, `PublishesToOutbox`) и `ImageContentType` (`FileExtension`, `Create()`).
4. **Граница `Result` vs `InvalidDataException`:**
   - Ожидаемые бизнес-отказы (`Create`, `Update`, `Activate`, `Deactivate`, `MarkDeleted`, `SearchRevision.Next`) возвращают `Result` / `UnitResult` без исключений (защита от DoS по CPU/GC при массовых невалидных запросах).
   - `InvalidDataException` в `ProductStateEvolver` используется исключительно как fail-fast сигнал критического повреждения уже сохранённого потока Event Store. На валидном потоке Zero-Cost EH в .NET стоит 0 нс, а при аварии БД даёт полный `StackTrace` и откат транзакции.
5. **Явное время и детерминизм:**
   - В Domain полностью отсутствует `DateTimeOffset.UtcNow` — все методы агрегата (`Create`, `Update`, `Activate`, `Deactivate`, `MarkDeleted`) и `ProductImage.Create` принимают обязательный `DateTimeOffset occurredAtUtc` (передаётся из `TimeProvider` в Application/Infrastructure); значение `default` отклоняется ошибкой `invalid_timestamp`.
6. **Чистый ES-порт `IProductRepository`:**
   - Репозиторий не содержит бизнес-методов `CreateAsync`/`UpdateAsync`/`ActivateAsync`/`DeactivateAsync`/`DeleteAsync` — только `GetByIdAsync(productId, forUpdate, cancellationToken)`, `AddAsync(product, cancellationToken)` и `SaveAsync(product, cancellationToken)` (плюс операции изображений и чтения витрины).
   - Во всех портах используется полное имя `CancellationToken cancellationToken = default` строго последним параметром.

---

## Теоретическая основа слоя (DDD, Event Sourcing и .NET)

### 1. Инвариант и граница агрегата (Aggregate Boundary)
- **Инвариант** — бизнес-правило, которое должно выполняться **всегда**, в любой момент жизни объекта (например: цена `>= 0`, название `3..100` символов, удалённый товар нельзя активировать, поисковая ревизия строго растёт на `+1`).
- **Агрегат** — кластер объектов с единым корнем (`Product`), который защищает все свои инварианты внутри **одной транзакции БД**. Внешний код никогда не меняет поля напрямую — только вызывает предметный метод корня (`Update`, `Activate`, `Deactivate`, `MarkDeleted`).
- Если инвариант не требует строгой атомарности с `Product` (например, обновление статуса владельца из сервиса `Identity`), он живёт в отдельной проекции (`IOwnerReadModel`) и синхронизируется асинхронно (eventual consistency), а бизнес-правила на стыке двух моделей выносятся в stateless **доменные политики** (`ProductVisibilityPolicy`, `CheckoutEligibilityPolicy`).

### 2. Entity vs Value Object: разница в DDD и в памяти .NET
- **Entity (Сущность)** определяется **идентичностью**, а не набором текущих атрибутов: два объекта `ProductImage` с одинаковым `ProductId`, но разными `S3Key` — это *одна и та же сущность* на разных этапах жизни. Сущности (`Product`, `ProductImage`) — ссылочные типы в куче (`class`), поэтому наследование от `CSharpFunctionalExtensions.Entity<TId>` не добавляет лишних аллокаций.
- **Value Object (Объект-значение)** определяется **только своими значениями** и не имеет жизненного цикла: два `ProductPrice(100m)` полностью взаимозаменяемы.
  - В 64-битном .NET каждый `class` в куче (SOH) несёт **16 байт накладных расходов** (`8 B Object Header` + `8 B MethodTable*`) плюс 8 байт на ссылку и риск cache miss.
  - Компактный `readonly record struct` (`ProductId`, `OwnerId`, `ProductPrice`, `SearchRevision`, `ImageSizeBytes`, `Viewer`) ложится **inline** прямо внутрь агрегата или на стек потока: **0 заголовков, 0 боксинга при `==`, 0 защитных копий (defensive copies)** при обращении через `readonly`-поле или `in`-параметр.

### 3. Event Sourcing под капотом
- В классическом CRUD в БД хранится только *текущее состояние* (прошлое перезаписывается `UPDATE`). В **Event Sourcing** источником истины является append-only журнал фактов (`event_store`), а таблица `products` — лишь синхронная **проекция для быстрого чтения витрины**, которую в любой момент можно удалить и пересобрать заново из истории (`RebuildAsync`).
- **`Version` vs `SearchRevision`:** `Version` — порядковый номер события в потоке (используется для оптимистичной блокировки `ExpectedVersion` в БД). `SearchRevision` — доменная версия документа для OpenSearch (`external versioning`). После импорта legacy-товара (`ProductImportedEvent`) они могут различаться (`Version = 1`, `SearchRevision = 17`), и это нормальное поведение.
- **Два буфера в `EventSourcedAggregate`:** `Changes` (всё, что нужно дописать в `event_store`) и `Events` (то, что нужно опубликовать в `outbox` для внешних сервисов). Событие `ProductImportedEvent` попадает в `Changes`, но имеет `PublishesToOutbox = false`, чтобы импорт старых записей не рассылал ложные события в RabbitMQ. При `FromHistory` оба буфера вообще не аллоцируются (`null` → `Array.Empty<T>()`).

### 4. `Result` vs `Exception` и Zero-Cost EH в .NET
- В CLR таблицы обработчиков исключений хранятся в метаданных отдельно от исполняемого кода (**Zero-Cost Exception Handling**): наличие ветки `throw` на happy-path стоит **0 наносекунд**. Дорого именно *бросать* исключение (выделение объекта в куче + раскрутка стека + сбор `StackTrace`).
- Поэтому:
  - **Ожидаемые бизнес-отказы** (ввод клиента, конфликт статусов, переполнение `SearchRevision`) возвращаются через `Result<T, DomainError>` / `UnitResult<DomainError>` (`readonly struct` на стеке, 0 аллокаций обёртки).
  - **Критические нарушения целостности БД / баги** (`InvalidDataException` в `ProductStateEvolver.Evolve` при повреждённом потоке событий) падают немедленно (**fail-fast**) с полным `StackTrace`, откатом транзакции и HTTP 500.

---

## Smart Enum (`Enumeration`): теория, устройство и границы применения

### Что такое Smart Enum и какую проблему он решает
В C# обычный `enum` — это просто именованный `int` (4 байта). Он отлично работает для закрытых флагов без метаданных, но быстро становится неудобным, когда у каждого значения есть:
- **нестандартное внешнее строковое имя** (например, `"product.created.v2"` с точками или `"image/jpeg"` со слэшем — такие имена невозможно записать как идентификатор C# `enum`),
- **связанные свойства или бизнес-правила** (например, у `ProductEventType`: `IsInitial`, `IsTerminal`, `PublishesToOutbox`; у `ImageContentType`: `FileExtension` и валидация белого списка).

Если держать такие значения в обычном `enum` или строковых константах, по всему проекту расползаются дублирующиеся `switch`-конструкции (`IsInitial(type)`, `GetWireName(type)`, `ShouldPublish(type)`), и при добавлении нового значения легко забыть обновить один из `switch`.

**Smart Enum (паттерн Enumeration Class / Typesafe Enum)** — это закрытый класс с приватным конструктором и фиксированным набором `public static readonly` экземпляров, где каждое значение инкапсулирует свой `Id`, `Name` и связанные доменные свойства/поведение в одном месте.

```csharp
// Все свойства события живут рядом с самим значением — невозможно «забыть» один из switch:
public static readonly ProductEventType Imported = new(
    id: 2,
    name: "product.imported.v1",
    isInitial: true,
    isTerminal: false,
    publishesToOutbox: false);
```

### Как устроен `ProductsFlow.Kernel.Domain.Primitives.Enumeration` под капотом
Наивная реализация Smart Enum (часто встречающаяся в старых проектах) вызывает `typeof(T).GetFields(BindingFlags.Public | BindingFlags.Static)` на **каждом** обращении к `GetAll()` / `FromName()` и бросает `InvalidOperationException` при промахе — это дорого по CPU/GC и нарушает подход `Result`.

В нашей платформе `Enumeration` оптимизирован под продакшен-нагрузку .NET 10:
1. **Per-type generic static cache (`private static class Cache<TEnum>`):** CLR создаёт отдельный закрытый статический класс для каждого наследника (`Cache<ProductEventType>`, `Cache<ImageContentType>`). Инициализация static-конструктора по спецификации CLR выполняется **ровно один раз за жизнь процесса** и полностью потокобезопасна без `lock`.
2. **Нулевая рефлексия в рантайме:** рефлексия отрабатывает один раз при первом обращении к типу, после чего все элементы раскладываются в:
   - `ImmutableArray<TEnum>` — для `GetAll<TEnum>()` (0 аллокаций при чтении);
   - `FrozenDictionary<int, TEnum>` — для `TryFromId<TEnum>(int, out TEnum)`;
   - `FrozenDictionary<string, TEnum>` — для `TryFromName<TEnum>(string, out TEnum)`.
   `FrozenDictionary` (из `System.Collections.Frozen`) тратит немного времени один раз при построении, чтобы подобрать оптимальную read-only хэш-таблицу и выполнять поиск быстрее обычного `Dictionary` с нулевыми аллокациями.
3. **Безопасный API без исключений:** `TryFromId` / `TryFromName` возвращают `bool`, поэтому доменные фабрики вроде `ImageContentType.Create(string?)` возвращают `Result<ImageContentType, DomainError>` без `throw`.
4. **Сравнение без боксинга:** `Enumeration` реализует `IEquatable<Enumeration>` и `IComparable<Enumeration>`, сравнивая тип и `Id` (а static-экземпляры ещё и совпадают по ссылке `ReferenceEquals`).

### Чек-лист: обычный `enum` vs Smart Enum (`Enumeration`)

| Критерий | Обычный `enum` | Smart Enum (`Enumeration`) |
|---|---|---|
| **Размер и память** | **4 байта** (value type, 0 объектов в куче) | Ссылка 8 Б + фиксированный набор singleton-объектов в Gen 2 + `FrozenDictionary` |
| **Проверка полноты компилятором** | Да (`switch expression` + анализаторы) | Нет встроенного exhaustiveness по экземплярам (проверяется тестами или полиморфизмом) |
| **Свойства и поведение у значений** | Нет (нужны внешние методы расширений со `switch`) | Да — свойства, методы и даже закрытые подклассы с разным поведением |
| **Внешние строковые имена (`.`, `/`, `-`)** | Только через отдельный маппинг (`ToActionName()`) | Встроенное поле `Name` + O(1) `TryFromName` |
| **Выбор в `Catalog.Domain`** | `ProductStatus`, `ProductAuditAction` (+ `ToActionName()`), `ProductListSortOption` | `ProductEventType`, `ImageContentType` |

**Золотое правило:** по умолчанию всегда начинай с обычного **`enum`**. Переходи на **`Enumeration`** только тогда, когда у значений реально появляются **связанные свойства или доменное поведение** (или нетривиальные wire-имена с валидацией/метаданными), которые иначе размажутся по нескольким `switch` в разных файлах.

---

## Паттерн `Evolve` и сравнение подходов в Event Sourcing

В Event Sourcing жизненный цикл агрегата разделяется на две фазы (паттерн **Decider**):
1. **Decide (принятие решения):** бизнес-метод агрегата (`Create`, `Update`, `Activate`, `Deactivate`, `MarkDeleted`) проверяет бизнес-правила и возвращает `Result` — либо доменную ошибку, либо порождает новое доменное событие (`ProductDomainEvent`).
2. **Evolve (эволюция состояния):** чистая детерминированная функция `(текущее состояние, событие) → новое состояние`. Она вызывается и при применении нового события (`Raise`), и при восстановлении агрегата из истории (`FromHistory`). Никаких I/O, часов, генераторов GUID и побочных эффектов в `Evolve` быть не может.

### Как работает наш гибридный `Evolve` в `Catalog.Domain`

```csharp
// Внутри Product нет 9 мутируемых private set полей — только одна inline-структура:
private ProductStateData state;

// EventSourcedAggregate вызывает Apply(...) и в Raise(...), и в ReplayHistory(...):
protected override void Apply(ProductDomainEvent domainEvent)
{
    // 1. `in this.state` передаёт адрес inline-поля (8 Б), не копируя структуру при входе.
    // 2. ProductStateData — `readonly record struct`, поэтому компилятор не делает defensive copy.
    // 3. `Evolve` вычисляет следующее состояние на стеке (0 аллокаций в куче!).
    // 4. При сбое проверки (InvalidDataException) поле `this.state` остаётся нетронутым (атомарность).
    this.state = ProductStateEvolver.Default.Evolve(in this.state, domainEvent, Version);
}
```

Для внешних проекций, снапшотов и автономных unit-тестов без создания агрегата `ProductStateEvolver` предоставляет вторую, чисто функциональную перегрузку:

```csharp
ProductState next = evolver.Evolve(currentSnapshot, domainEvent);
```

### Сравнение 5 подходов к применению событий в .NET

| Подход | Суть реализации | Аллокации на replay 500 событий | Атомарность при сбое | Когда применять |
|---|---|---|---|---|
| **1. Классический OOP Mutating `Apply`** | Мутация полей `Name = ...; Price = ...;` через `private set` прямо внутри `Product.Apply(ev)` | **0** (всё в одном экземпляре агрегата) | Слабая: при ошибке в середине метода объект может остаться частично изменённым | Простые агрегаты с 2–3 полями, где не требуется отдельное тестирование переходов |
| **2. Чистый Functional `Evolve` на `sealed record`** | `ProductState Evolve(ProductState? s, Event ev)` с `s with { ... }` на ссылочном `record` | **500 объектов в Gen 0** (~50–60 КБ мусора, 499 умирают сразу) | Полная: старый `ProductState` неизменяем | Короткие потоки (5–20 событий), read-проекции, прототипы, где важна простота кода |
| **3. Гибридный Zero-Alloc `Evolve` (`readonly record struct` + `in`) — выбран в `Catalog`** | Inline `ProductStateData` в агрегате + `Evolve(in ProductStateData, ev, version)` на стеке + внешняя перегрузка над `ProductState` | **0 аллокаций состояния в куче** (только копирование ~96 Б на стеке в L1-кэше CPU) | Полная: замена `this.state = next` происходит одной операцией в конце | Основной стандарт для Event-Sourced агрегатов с плоским набором полей (≤ ~128–160 Б) |
| **4. `ref`-мутация `struct` / вложенные коллекции** | `void Evolve(ref StateData state, Event ev)` либо агрегат с коллекциями (`OrderLines`, `Dictionary`) | **0 аллокаций состояния** (нет даже копирования возврата со стека) | Требует осторожности: нужно менять временную копию или проверять всё до записи | Крупные структуры (> 256 Б) или агрегаты с коллекциями дочерних сущностей (например, `Order` со строками заказа) |
| **5. `dynamic` Dispatch / `ev.ApplyTo(aggregate)`** | `((dynamic)this).Apply((dynamic)ev)` или метод мутации внутри самого класса события | Затраты DLR `CallSite`, боксинг, нет JIT-инлайнинга | Зависит от реализации | **Антипаттерн:** `dynamic` ломает AOT/JIT и прячет ошибки до рантайма; логика в событии нарушает разделение факта и проекций |

### Что делать, когда поток вырастет до тысяч событий (Snapshotting)

Гибридный zero-alloc `Evolve` убирает аллокации GC в памяти, но на потоке из 5 000+ событий узким местом станет чтение строк из БД и десериализация JSON в `ProductEventCodec`. Для таких агрегатов поверх того же `ProductStateEvolver` добавляется **Snapshotting**:

1. Каждые `N` событий (например, `N = 100`) сохраняется сериализованный `ProductState` вместе с `SnapshotVersion = 100`.
2. При загрузке агрегата репозиторий читает последний снапшот (`Version = 100`) и запрашивает из `event_store` только хвост `WHERE version > 100`.
3. `Product` инициализируется из `ProductStateData.FromSnapshot(snapshot)` с `Version = 100` и прогоняет тот же `ProductStateEvolver.Evolve(...)` только по оставшимся событиям хвоста.

### Почему наш гибрид не подходит «слепо везде»

- **Агрегаты с коллекциями (`Order` + `OrderItem[]`, `Ticket` + `Message[]`):** в `readonly record struct` нельзя хранить мутируемый `List<T>` без потери иммутабельности, а копировать `ImmutableList<T>` на каждом событии дорого. Для таких агрегатов лучше комбинировать `EventSourcedAggregate<TId, TEvent>` с приватным `List<T>` внутри агрегата и явным `switch` по закрытой иерархии событий.
- **Очень широкие состояния (> 256 байт):** возврат `struct` по значению начинает заметно копировать стек — в этом случае либо разбивают агрегат на меньшие границы консистентности, либо используют `Evolve` над `sealed record` со снапшотами.

---

## Карта всех паттернов, используемых в Domain-слое

### 1. Тактические паттерны DDD

| Паттерн | Где реализован в коде | Зачем нужен |
|---|---|---|
| **Aggregate & Aggregate Root (Корень агрегата)** | `Aggregates/Product.cs` (наследует `EventSourcedAggregate<ProductId, ProductDomainEvent>`) | Единая граница транзакционной согласованности: все инварианты товара и его ревизии контролируются только через методы корня. |
| **Entity (Сущность)** | `Product` (через `EventSourcedAggregate`), `Entities/ProductImage.cs` (`Entity<ProductId>`) | Объекты с жизненным циклом и идентичностью по `Id`, а не по совпадению всех атрибутов (`Equals`/`GetHashCode` из `CSharpFunctionalExtensions`). |
| **Value Object (Объект-значение)** | `ValueObjects/`: `ProductName`, `ProductCategory`, `ProductPrice`, `SearchRevision`, `ImageSizeBytes`, `Viewer` | Неизменяемые `readonly record struct` без идентичности; проверяют инварианты при создании, сравниваются по значению, 0 аллокаций в куче. |
| **Strongly-Typed ID** | `ValueObjects/ProductId.cs`, `ValueObjects/OwnerId.cs` | Частный случай VO: компилятор не позволит перепутать `productId` и `ownerId` в аргументах методов. |
| **Smart Enum (`Enumeration`)** | `Kernel.Domain/Primitives/Enumeration.cs` → `Enums/ProductEventType.cs`, `Enums/ImageContentType.cs` | Точечно применяется там, где у каждого значения есть внешнее строковое имя и связанные доменные свойства/логика (`IsInitial`, `PublishesToOutbox`, `FileExtension`). Кэшируется в `FrozenDictionary`. |
| **Domain Service / Policy (Политика)** | `Services/ProductVisibilityPolicy.cs`, `Services/CheckoutEligibilityPolicy.cs`, `Services/ProductStateEvolver.cs` | Stateless-логика, зависящая от нескольких сущностей/внешних данных (товар + `Viewer` + `ownerIsActive`), которую неверно вшивать в один агрегат. |
| **Domain Events & Closed Hierarchy** | `DomainEvents/ProductDomainEvent.cs` → 6 `sealed record` (`Created`, `Imported`, `Updated`, `Activated`, `Deactivated`, `Deleted`) | Иммутабельные факты прошлого; закрытая иерархия заменяет магические строки и даёт проверку полноты в `switch`. |
| **Tombstone Event (Надгробие)** | `DomainEvents/ProductDeletedEvent.cs` | Событие удаления без полей карточки товара на уровне типов: инкрементирует `SearchRevision` для удаления из OpenSearch и исключает утечку удалённых данных. |

### 2. Паттерны Event Sourcing и управления состоянием

| Паттерн | Где реализован в коде | Зачем нужен |
|---|---|---|
| **Event Sourcing** | `EventSourcedAggregate<TId, TEvent>`, `Product.FromHistory(...)`, `AcceptChanges(...)` | Источник истины — append-only поток событий; состояние восстанавливается повторным проигрыванием истории без повторной публикации в outbox. |
| **Optimistic Concurrency (`ExpectedVersion`)** | `EventSourcedAggregate.ExpectedVersion` + `Version` | Защита от потерянного обновления (lost update) при конкурентной записи в один поток событий. |
| **Decider (`Decide` + `Evolve`)** | Команды `Product` (*Decide*) + `Services/ProductStateEvolver.cs` (*Evolve*) | Чёткое разделение принятия бизнес-решений (`Result`) и чистой детерминированной эволюции состояния. |
| **Memento / Snapshot** | `Snapshots/ProductState.cs`, `Snapshots/ProductStateData.cs`, `Product.Snapshot()` | Безопасный неизменяемый снимок состояния для событий, проекций витрины и будущих контрольных точек (Snapshotting) без раскрытия внутренностей агрегата. |
| **Lazy Initialization (Ленивые буферы)** | `EventSourcedAggregate.changesBuffer`, `integrationEventsBuffer` | Списки событий не аллоцируются при read-only восстановлении из истории (`Array.Empty<T>()`). |

### 3. Паттерны создания объектов и обработки ошибок

| Паттерн | Где реализован в коде | Зачем нужен |
|---|---|---|
| **Static Factory Method** | `Product.Create(...)`, `ProductImage.Create(...)`, `ProductPrice.Create/FromDouble`, `ImageContentType.Create` | Приватный конструктор не позволяет создать объект в невалидном состоянии; фабрика возвращает `Result<T, DomainError>`. |
| **Reconstitution (Реконституция)** | `Product.FromHistory(...)`, `ProductImage.Reconstitute(...)` | Отдельный путь восстановления уже сохранённого объекта из БД/Event Store без генерации новых событий и с fail-fast проверкой целостности. |
| **Result / Railway-Oriented Programming** | `Result<T, DomainError>`, `UnitResult<DomainError>` (`CSharpFunctionalExtensions`) | Ожидаемые бизнес-отказы явно выражены в сигнатуре метода; 0 выброшенных исключений и 0 аллокаций обёртки (`Result` — `readonly struct`). |
| **Notification Pattern (Сбор всех ошибок)** | `Product.Create(...)`, `Product.Update(...)` + `DomainErrorList` | Возвращает все ошибки валидации полей за один вызов (`invalid_name`, `invalid_category`, `invalid_price`), используя ленивый `List<DomainError>? errors = null` (0 аллокаций на валидных данных). |
| **Named Error Factories (Каталог ошибок)** | `Errors/ProductErrors.cs` | Централизует стабильные `snake_case`-коды контракта, исключая опечатки и дублирование текстов ошибок. |
| **Explicit Clock (Явное время)** | Обязательный `DateTimeOffset occurredAtUtc` во всех командах `Product` и `ProductImage` | Убирает скрытый ambient-контекст `DateTimeOffset.UtcNow`, делая домен на 100% детерминированным и тестируемым. |

### 4. Архитектурные порты (Hexagonal / Ports & Adapters)

| Паттерн | Где реализован в коде | Зачем нужен |
|---|---|---|
| **Repository (чистый ES-порт)** | `Repositories/IProductRepository.cs` (`GetByIdAsync`, `AddAsync`, `SaveAsync`) | Инкапсулирует хранение потоков и проекций за интерфейсом в Domain (Dependency Inversion Principle); бизнес-логика не перетекает в репозиторий. |
| **Unit of Work + Factory** | `UnitOfWork/ICatalogUnitOfWork.cs`, `ICatalogUnitOfWorkFactory.cs` | Явная граница одной транзакции сразу для `Products`, `Owners`, `Audit`, `IdentityEvents` с автоматическим откатом при `DisposeAsync` без `CommitAsync`. |
| **CQRS Read Model Ports** | `Repositories/IOwnerReadModel.cs`, `Repositories/IProductAuditReader.cs`, `Specifications/ProductPage.cs` | Чтение списков, владельцев и аудита идёт напрямую через лёгкие модели чтения без восстановления агрегатов. |
| **Keyset Pagination (Курсоры)** | `Specifications/CatalogListCursor.cs`, `ProductListSortOption.cs`, `ProductPage.cs` | Стабильная двунаправленная пагинация (`after`/`before`) без деградации производительности `OFFSET`. |
| **Transactional Inbox Port** | `Repositories/IProcessedIdentityEventRepository.cs` (`TryClaimAsync`) | Гарантирует идемпотентную обработку событий `Identity` в той же транзакции, что и обновление `IOwnerReadModel`. |

---

## Конструкции C# и внутреннее устройство .NET в этом слое

Ниже собраны все ключевые языковые конструкции, которые реально применены в `ProductsFlow.Kernel.Domain` и `ProductsFlow.Catalog.Domain`, и объяснено, **как они работают на уровне CLR, JIT и памяти**.

### 1. `sealed` на классах и `sealed record` (`Product`, `ProductImage`, `ProductState`, `ProductCreatedEvent`, сервисы)
- **Девиртуализация и JIT-инлайнинг:** когда класс помечен `sealed`, RyuJIT точно знает, что переопределений в наследниках не существует. Виртуальные вызовы (`Equals`, `GetHashCode`, `ToString`, `EventTypeInfo`, интерфейсные вызовы через Dynamic PGO) превращаются в прямой вызов или полностью инлайнятся.
- **Быстрая проверка типов (`is`, `as`, `switch`):** для `sealed`-типа CLR сравнивает указатель `MethodTable*` за **одну инструкцию `cmp`**, не обходя цепочку наследования `ParentMethodTable`.
- **Массивы без проверки ковариантности:** запись в `ProductCreatedEvent[]` работает по быстрому пути, потому что у `sealed`-класса не может быть подтипов.

### 2. `readonly record struct`, параметр `in` и ловушка `default(T)`
Используется во всех компактных VO (`ProductId`, `OwnerId`, `ProductName`, `ProductCategory`, `ProductPrice`, `SearchRevision`, `ImageSizeBytes`, `Viewer`) и в `ProductStateData`.
- **Зачем именно `readonly` на `struct` (Defensive Copies):** если структура *не* `readonly`, компилятор при каждом вызове метода на `readonly`-поле или `in`-параметре тайно копирует всю структуру на стек (защитная копия), опасаясь мутации `this`. С `readonly record struct` вызов идёт напрямую по адресу `ldflda` — **0 защитных копий**.
- **Зачем `in ProductStateData current` в `ProductStateEvolver.Evolve`:** модификатор `in` передаёт **8-байтный managed pointer (`ref readonly`)** вместо копирования ~96 байт структуры на входе в метод.
- **Ловушка `default(T)` для любой `struct`:** в C# нельзя запретить `default(ProductId)` или `new ProductName()` — они создают обнулённую структуру (`Guid.Empty`, `Value == null`, `SearchRevision.Value == 0`) в обход `private`-конструктора и фабрики `Create(...)`!
  - **Как защищаемся в коде:** свойства `ProductId.IsEmpty` / `OwnerId.IsEmpty`, проверка `Value < MinValue` внутри `SearchRevision.Next()`, проверка `Name.Value is null` в `Product.Create(...)` и `ProductStateEvolver.ValidateSnapshot(...)`.

### 3. Раскладка памяти (`LayoutKind`), выравнивание (Alignment) и Padding
- В **`class`** CLR использует `LayoutKind.Auto` — сам переставляет поля, чтобы убрать дырки выравнивания, но всегда добавляет **16 байт заголовков** в x64 (`8 B Object Header` + `8 B MethodTable*`) и округляет размер до кратного 8 байтам.
- В **unmanaged `struct`** (без ссылочных полей внутри, как `ProductId` или `ProductPrice`) C# по умолчанию применяет `LayoutKind.Sequential`: поля лежат ровно в том порядке, в каком объявлены. Неудачный порядок (`bool`, `long`, `bool`) раздувает структуру с 16 Б до 24 Б из-за padding!
- Как только в `struct` появляется хотя бы одно ссылочное поле (например, `string Description` в `ProductStateData`), CLR автоматически переключает раскладку на `LayoutKind.Auto` и упаковывает поля плотно, но всё равно **без 16 Б заголовков кучи**.

### 4. Boxing / Unboxing, специализация дженериков и интерполяция строк
- **Boxing** — упаковка value-типа в объект в куче SOH (+16 Б заголовков + копия данных → мусор в Gen 0).
- **Generic specialization в CLR (`EventSourcedAggregate<TId, TEvent>`, `Entity<ProductId>`):** для каждого значимого типа `T` (`ProductId`, `OwnerId`) JIT компилирует **отдельный нативный код**, поэтому `Id.CompareTo(other)` вызывается напрямую **без боксинга** (тогда как для всех ссылочных типов `T` JIT делит общий `__Canon`-код).
- **`IComparable<T>` vs `IComparable`:** в `ProductId` и `OwnerId` типизированный `CompareTo(ProductId)` работает без боксинга; нетипизированный `CompareTo(object?)` оставлен только для совместимости с `Entity<TId>` и стандартными коллекциями.
- **Интерполяция `$"{...}"` (C# 10+):** компилируется через `DefaultInterpolatedStringHandler` с generic-перегрузками `AppendFormatted<T>(T value)` — передача `ProductPrice` / `SearchRevision` / `int` в `$"{...}"` не боксит их в `object[]` (в отличие от старого `string.Format`).
- **Осознанный компромисс в `ProductDomainEvent.ToPayload()`:** возврат `IReadOnlyDictionary<string, object?>` (требование `IDomainEvent`) действительно боксит `int`, `decimal` и `bool`, но вызывается **только один раз при записи в outbox** — на чтении и replay не вызывается никогда.

### 5. `record`, `abstract record`, `with` и равенство коллекций
- Для **ссылочных `record`** (`ProductState`, `ProductDomainEvent` и 6 наследников) компилятор генерирует структурное `Equals`/`GetHashCode` с проверкой `EqualityContract` (чтобы `ProductCreatedEvent` никогда не был равен `ProductImportedEvent` даже при одинаковых полях!) и скрытый метод `<Clone>$()` для `with { ... }`.
- Выражение `with` на ссылочном `record` делает **поверхностную копию (shallow copy)** в новый объект в Gen 0; на `readonly record struct` (`ProductStateData`) — собирает новую копию **прямо на стеке** без `<Clone>$()` и без кучи.
- **Ловушка `record` + коллекции:** сгенерированный `Equals` сравнивает массивы и списки **по ссылке (`ReferenceEquals`)**, а не по элементам. Поэтому `ProductState` и все `ProductDomainEvent` содержат только скаляры и неизменяемые Value Objects.

### 6. `decimal` (128 Бит) vs `double` (64 Бит), `MidpointRounding` и `checked`-арифметика
- **`double` (IEEE 754, основание 2):** быстр на аппаратном FPU, но не может точно представить десятичные дроби (`0.1 + 0.2 != 0.3`, а `1.005` хранится как `1.00499999999999989...`).
- **`decimal` (128 бит, основание 10):** 96-битная целая мантисса + знак + десятичный масштаб (`0..28`). Хранит деньги точно бит-в-бит (`1.005m = 1005 × 10⁻³`).
- **`MidpointRounding.AwayFromZero` в `ProductPrice.ToKopecks()`:** по умолчанию `decimal.Round` в .NET использует банковское округление `ToEven` (`1.005m → 100`, `2.675m → 268`), что расходится с контрактом Python `ROUND_HALF_UP`. Явный `MidpointRounding.AwayFromZero` даёт точное совпадение (`1.005m → 101`, `2.675m → 268`).
- **`checked(...)` (`Version = checked(Version + 1)`, `checked((long)rounded)`):** в C# целочисленное переполнение по умолчанию **тихо заворачивается** (`int.MaxValue + 1 == int.MinValue`). Блок `checked` добавляет аппаратную проверку флага переполнения `OF` процессора (`jo` — доли наносекунды) и не даёт версии потока или сумме в копейках молча стать отрицательными.

### 7. Pattern Matching (`is`, `switch` expression, Relational/Property Patterns)
- **Диапазоны:** `value.Length is < MinLength or > MaxLength` компилятор сворачивает в **одну беззнаковую проверку** `(uint)(len - 3) > 97`.
- **Switch по типам (`ProductStateEvolver`):** закрытый `switch` по `ProductDomainEvent` компилируется в прямые проверки `MethodTable*` без `dynamic` и рефлексии.
- **Switch по `enum` (`ProductAuditActionExtensions.ToActionName`):** при плотных значениях `1..7` JIT строит таблицу переходов (**jump table**) за `O(1)` и возвращает интернированные строковые литералы из пула (0 аллокаций).
- **Property / Null-распаковка:** `Snapshot is { } state` гарантирует не-`null` и сразу связывает переменную без лишних проверок.

### 8. Per-type Static Cache (`Cache<TEnum>`), `FrozenDictionary` и `ImmutableArray`
- В `Enumeration.cs` вложенный `private static class Cache<TEnum>` создаётся CLR **отдельно для каждого наследника**. Спецификация CLR гарантирует потокобезопасное выполнение static-конструктора ровно 1 раз без ручного `lock` и `volatile`.
- **`FrozenDictionary` (`System.Collections.Frozen`):** read-only хэш-таблица из .NET 8/10, которая один раз при создании подбирает оптимальную стратегию хэширования/поиска под фиксированный набор ключей — работает быстрее `Dictionary` и не требует синхронизации при многопоточном чтении.
- **`ImmutableArray<T>`:** тонкая 8-байтная `struct`-обёртка вокруг обычного массива `T[]` — даёт итерацию по индексу без аллокации enumerator'а в куче и защиту от модификации.

### 9. Контроль аллокаций коллекций (`Array.Empty<T>()`, Capacity, `AsReadOnly()`)
- **`Array.Empty<T>()`:** возвращает один и тот же пустой массив (синглтон в Gen 2) на всю жизнь процесса — 0 байт аллокаций при пустых `Changes` / `Events` / `PullEvents()`.
- **Начальная ёмкость (`capacity`):** `new List<DomainError>(3)`, `new List<TEvent>(2)`, `new HashSet<Guid>(history.Count)`, `new Dictionary<string, object?>(9)` исключают цепочку реаллокаций (`4 → 8 → 16`) и копирования массивов в Gen 0.
- **`AsReadOnly()`:** оборачивает внутренний `List<T>` в `ReadOnlyCollection<T>` без копирования элементов, чтобы внешний код не мог скастовать `IReadOnlyList<T>` обратно к `List<T>` и сломать инварианты агрегата. Обёртка создаётся только при непустом буфере (на записи).

### 10. `ArgumentNullException.ThrowIfNull`, `DateTimeOffset` и `CancellationToken`
- **Хелперы `ThrowIfNull` и инлайнинг JIT:** методы, содержащие прямой `throw new ArgumentNullException(...)`, имеют больший размер IL-кода и хуже инлайнятся RyuJIT. Встроенный `ArgumentNullException.ThrowIfNull(x)` выносит генерацию исключения в отдельный cold-метод `[DoesNotReturn]`, оставляя горячий путь компактным.
- **`DateTimeOffset` vs `DateTime`:** `DateTimeOffset` (16 Б) всегда фиксирует однозначную точку во времени со смещением от UTC, исключая баги `DateTimeKind.Unspecified` при сериализации и хранении в БД. Значение `default` (`0001-01-01`) перехватывается проверкой `InvalidTimestamp()`.
- **`CancellationToken`:** это 8-байтный `readonly struct` (обёртка над `CancellationTokenSource?`). Передача `default` (`CancellationToken.None`) не аллоцирует ничего; в портах всегда ставится **последним параметром** со значением `= default`.
- **Контракт `Equals` + `GetHashCode`:** у всех ключей (`ProductId`, `OwnerId`, `Entity<TId>`, `Enumeration`) хэш-код вычисляется только из неизменяемых полей, а при `a.Equals(b) == true` хэши строго равны — иначе `Dictionary` и `HashSet` теряют записи.

---

## Антипаттерны, которые мы разобрали и осознанно НЕ взяли

Ниже — реальные антипаттерны из аудита исходного кода и изученных референсов, которых **не должно быть** ни в `Catalog.Domain`, ни в остальных микросервисах платформы.

| # | Антипаттерн (как НЕ делаем) | Почему это проблема (архитектура / .NET) | Что используем вместо этого |
|---|---|---|---|
| **1** | **`class ValueObject` с `IEnumerable<object> GetEqualityComponents()` для мелких VO** | Каждый `ProductId` или `ProductPrice` аллоцируется в SOH (16 Б заголовков + `int? _cachedHashCode` + 8 Б ссылка), а каждое сравнение `==` через `yield return` создаёт 2 итератора и боксит `Guid`/`decimal`/`int` (~160 Б мусора в Gen 0). | `readonly record struct` для компактных VO (0 Б в куче, 0 боксинга, 0 defensive copies). `CFE.ValueObject` — только для тяжёлых составных VO с коллекциями. |
| **2** | **`throw new DomainValidationException(...)` для бизнес-правил** | Выброс исключения в 100–1000× медленнее `Result` (аллокация + раскрутка стека + `StackTrace`), скрывает бизнес-отказы из сигнатуры метода и превращается в DoS по CPU/GC при массовых невалидных запросах. | `Result<T, DomainError>` / `UnitResult<DomainError>` (`readonly struct`) + именованные фабрики `Errors/ProductErrors.cs`. `InvalidDataException` — только fail-fast при коррупции Event Store. |
| **3** | **`double` для денежных значений (`Price`)** | Двоичный IEEE 754 не хранит точно десятичные дроби (`0.1 + 0.2 != 0.3`, `1.005` → `1.00499999...`), что ломает округление копеек и создаёт расхождения между C#, Python и MS SQL Server `DECIMAL(18,2)`. | `ProductPrice` на 128-битном `decimal` + явный `MidpointRounding.AwayFromZero` в `ToKopecks()`. |
| **4** | **Primitive Obsession (`Guid id, Guid userId`, магические строки, два флага `IsActive` + `IsDeleted`)** | Компилятор не ловит перепутанные `productId` и `ownerId`, опечатки в `"product.activated.v2"` или невалидный MIME-тип, а два `bool` допускают невозможное состояние `IsActive == true && IsDeleted == true`. | `ProductId`, `OwnerId`, `ProductName`, `ProductCategory`, `SearchRevision`, `ImageSizeBytes`, `ProductStatus` (`enum`), `ProductAuditAction` (`enum`), `ProductEventType` и `ImageContentType`. |
| **5** | **Smart Enum «везде подряд» и наивный `Enumeration` с рефлексией на каждый вызов** | Наивный `GetAll<T>()` через `typeof(T).GetFields(...)` гоняет рефлексию на каждом вызове и бросает `InvalidOperationException`; а Smart Enum для простого списка без поведения (`ProductAuditAction`) плодит лишние объекты в Gen 2 и лишает компиляторной проверки `switch`. | Обычный `enum` по умолчанию (`ProductStatus`, `ProductAuditAction` + `ToActionName()`). Кэшированный `Enumeration` (`Cache<TEnum>` + `FrozenDictionary` + `TryFromName`) — точечно при наличии свойств/поведения. |
| **6** | **«Бог-событие» (`ProductEvent(string EventType, ProductState? Snapshot)`) и `((dynamic)this).Apply((dynamic)ev)`** | Единый класс со строковым типом допускает передачу `Snapshot != null` в событие удаления (утечка данных удалённого товара), а `dynamic` включает DLR `CallSite`, боксинг, ломает JIT-инлайнинг/AOT и прячет ошибки до рантайма. | Закрытая иерархия `ProductDomainEvent` (6 `sealed record`), где `ProductDeletedEvent` физически не может содержать поля карточки + явный `switch` в `ProductStateEvolver`. |
| **7** | **Логика мутации внутри самого события (`ev.ApplyTo(aggregate)`)** | Событие — это неизменяемый факт прошлого; если вшить в него логику изменения агрегата, при появлении нескольких проекций или версий моделей событие обрастает чужими зависимостями. | События остаются чистыми данными (`sealed record`), а логика переходов изолирована в `ProductStateEvolver`. |
| **8** | **Скрытый `DateTimeOffset.UtcNow` / `DateTime.UtcNow` внутри Domain** | Делает агрегат недетерминированным, усложняет тестирование и даёт разные метки времени у события, аудита и проекции внутри одной операции. | Обязательный параметр `DateTimeOffset occurredAtUtc` во всех командах домена (источник — `TimeProvider` в Application/Infrastructure) + проверка `default` → `invalid_timestamp`. |
| **9** | **«Толстый» CRUD-репозиторий (`CreateAsync`, `UpdateAsync`, `ActivateAsync`, `DeleteAsync`)** | Репозиторий берёт на себя вызов бизнес-методов агрегата и проверку правил, размывая границу между Application и Infrastructure и мешая комбинировать операции в одном сценарии. | Чистый ES-порт `IProductRepository` (`GetByIdAsync`, `AddAsync`, `SaveAsync`); все доменные методы вызываются в Application-обработчиках. |
| **10** | **Безусловные аллокации на happy-path и чистый `record with` на длинном replay** | `new List<DomainError>()` в `Validate` и два `new List<ProductEvent>()` в конструкторе агрегата создают мусор в Gen 0 даже при валидном чтении (`GET`), а чистый `sealed record with` при replay 500 событий создаёт 500 временных копий. | Ленивый `List<DomainError>? errors = null`, ленивые буферы в `EventSourcedAggregate` (`Array.Empty<T>()`), и гибридный zero-alloc `Evolve(in ProductStateData, ...)`. |
| **11** | **Мутация 9 `private set`-полей и выброс `OverflowException` на `SearchRevision`** | При исключении в середине `Apply` объект остаётся частично мутированным, а переполнение ревизии падает необработанным `OverflowException` вместо доменной ошибки. | Атомарная замена `this.state = next;` через `ProductStateEvolver` и `SearchRevision.Next()`, возвращающий `Result` (`search_revision_overflow`). |
| **12** | **Нарушения `CancellationToken` (`ct`, не последний аргумент) и `FOR UPDATE` поверх HTTP-вызова** | Сокращение `ct` и `cancellationToken` первым аргументом в `BeginAsync` ломают идиоматику .NET; удержание пессимистичной блокировки БД на время сетевого запроса к `Identity` вызывает очереди блокировок и исчерпание пула соединений. | Полное имя `CancellationToken cancellationToken = default` строго последним параметром; сетевая проверка прав выполняется **до** `GetByIdAsync(..., forUpdate: true)`. |
| **13** | **Протекание JSON/EF-атрибутов и ссылок на Infrastructure в Domain** | Связывает доменную модель со схемой БД и внешним wire-форматом (нарушение Dependency Inversion Principle). | `Catalog.Domain` зависит только от `Kernel.Domain`; формат JSON event store изолирован в `ProductEventStateData` (`Infrastructure`), внешние контракты — в `Catalog.Contracts` без ссылки на Domain. |



