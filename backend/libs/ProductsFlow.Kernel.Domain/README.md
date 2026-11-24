# ProductsFlow.Kernel.Domain — Памятка слоя

Общее ядро доменных примитивов платформы ProductsFlow. Не зависит ни от одного конкретного микросервиса и ни от одной инфраструктурной библиотеки (подключён только `CSharpFunctionalExtensions`).

## Базовые строительные блоки

1. **`EventSourcedAggregate<TId, TEvent>` (`Abstractions/EventSourcedAggregate.cs`):**
   - Наследуется от `CSharpFunctionalExtensions.Entity<TId>` — сущности и агрегаты получают единую семантику равенства по типизированному `Id` (`Equals`, `GetHashCode`, `==`, `!=`) без дублирования кода.
   - Хранит `Version` (число применённых событий), `ExpectedVersion` (версия оптимистичной конкурентности для event store) и **ленивые** буферы `Changes` / `Events` (`null` до первой мутации → `Array.Empty<TEvent>()`, 0 лишних аллокаций при чистом чтении истории через `ReplayHistory`).
   - Параметр `publishToOutbox` в `Raise(domainEvent, publishToOutbox)` позволяет записывать служебные события (например, `product.imported.v1`) в историю без публикации в outbox.

2. **`Enumeration` (`Primitives/Enumeration.cs`) — Smart Enum (Enumeration Class):**
   - **Зачем нужен:** решает ограничения обычного C# `enum` (который является просто `int`), когда у каждого значения есть внешнее строковое wire-имя (`product.created.v2`, `image/jpeg`) и связанные доменные свойства/поведение (`IsInitial`, `IsTerminal`, `PublishesToOutbox`, `FileExtension`). Вместо размазывания нескольких `switch`-методов по кодовой базе все метаданные живут внутри конкретного значения.
   - **Устройство под капотом:**
     - Использует закрытый generic static-кэш `Cache<TEnum>` — CLR инициализирует его потокобезопасно без `lock` **ровно 1 раз за жизнь процесса** для каждого наследника.
     - Рефлексия выполняется только в момент инициализации кэша, после чего элементы хранятся в `ImmutableArray<TEnum>` и двух `FrozenDictionary` (по `Id` и по `Name`).
     - Все вызовы `GetAll<TEnum>()`, `TryFromId<TEnum>(...)` и `TryFromName<TEnum>(...)` работают за **O(1) без рефлексии, без аллокаций и без исключений** (удобно оборачивать в `Result<TEnum, DomainError>`).
   - **Граница применения:** используйте `Enumeration` **точечно** — только при наличии свойств/поведения у значений (`ProductEventType`, `ImageContentType`). Для простых закрытых списков без поведения (`ProductStatus`, `ProductAuditAction`, `ProductListSortOption`) используйте обычный `enum` (4 байта, compile-time `switch`).

3. **Сущности (`Entity<TId>`) vs компактные Value Objects (`readonly record struct`):**
   - `Entity<TId>` — ссылочный тип (`class`), потому что сущности и корни агрегатов имеют жизненный цикл и всё равно живут в куче.
   - `CSharpFunctionalExtensions.ValueObject` — это тоже `class` (16 Б заголовков в SOH + `int? _cachedHashCode`), а его `IEnumerable<object> GetEqualityComponents()` при каждом `==` создаёт 2 итератора (`yield`) и боксит значимые поля (`Guid`, `decimal`, `int`) в `object`.
   - Поэтому компактные Value Objects (`ProductId`, `OwnerId`, `ProductName`, `ProductCategory`, `ProductPrice`, `SearchRevision`, `ImageSizeBytes`, `Viewer`) оформляются как **`readonly record struct`** (живут inline/на стеке, 0 боксинга, 0 defensive copies), а `CSharpFunctionalExtensions.ValueObject` остаётся только для крупных составных VO с коллекциями.

4. **`DomainError`, `DomainErrorList` и `ErrorType` (`Errors/`):**
   - Ожидаемые бизнес-отказы возвращаются через `Result<T, DomainError>` / `UnitResult<DomainError>` (`readonly struct` на стеке), а множественные ошибки валидации агрегируются в `DomainErrorList` (Notification Pattern).
   - Исключения (`InvalidDataException`, `InvalidOperationException`) используются только для fail-fast при невозможном повреждении данных БД или нарушении контракта программистом.

## Ключевые конструкции C# и CLR в ядре

- **Generic specialization (`EventSourcedAggregate<TId, TEvent>`):** для значимых `TId` (`ProductId`, `OwnerId`) JIT генерирует отдельный нативный код без боксинга при вызове `IComparable<TId>` и `IEquatable<TId>`.
- **Per-type generic static cache (`Enumeration.Cache<TEnum>`):** CLR создаёт изолированные статические поля для каждого наследника и гарантирует потокобезопасную однократную инициализацию без `lock`; поиск идёт по `FrozenDictionary` (read-only хэш-таблица .NET 8/10) и `ImmutableArray` (struct-обёртка над массивом без heap-аллокаций).
- **`Array.Empty<T>()` + ленивые буферы:** возвращает единый кэшированный пустой массив (Gen 2) вместо создания `new List<T>()` на каждом read-only восстановлении агрегата.
- **`checked(Version + 1)`:** аппаратная проверка переполнения `long`, не допускающая молчаливого wrap-around версий потока.
- **`ArgumentNullException.ThrowIfNull(...)`:** выносит `throw` в cold-метод `[DoesNotReturn]`, улучшая JIT-инлайнинг горячего пути `Raise` и `ReplayHistory`.

