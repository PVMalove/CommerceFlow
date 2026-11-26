# Конструкции C# (12/13) и внутренняя кухня .NET 10 (на примерах ProductsFlow)

> Подробная теория по языку C#, управлению памятью, **DI-контейнеру и Options**, **LINQ / Expression Trees**, исключениям и фильтрам `when`, многопоточности, асинхронности, **`Span<T>` / `Memory<T>` / `ArrayPool<T>`**, тестированию (xUnit + Testcontainers) и CLR/GC для уверенного прохождения Middle+/Senior собеседований.

---

## 1. Система типов, стек, куча и `public readonly record struct`

### Reference Types vs Value Types: где что хранится (Стек vs Куча)
- **Reference Types (`class`, `record` / `record class`, `interface`, `delegate`, `string`, массивы):**
  - Сам объект всегда живёт в **управляемой куче (Managed Heap)** и имеет служебный заголовок (Object Header / SyncBlockIndex + `MethodTable*` — **16 байт на x64** + поля + выравнивание до 8 байт).
  - Переменная на стеке (или поле внутри другого объекта) хранит **только ссылку** (8 байт на x64). Присваивание копирует ссылку, оба имени указывают на один объект в куче.
  - **`interface`** — это ссылочный контракт, у него нет собственного «тела» в памяти: переменная типа `IProductRepository` или `IComparable` хранит 8-байтную ссылку на реальный объект в куче. Если туда положить `class`, указатель ведёт на этот объект в куче; если положить `struct` (включая `readonly record struct`), CLR выполнит **boxing** — создаст обёртку в куче (+16 байт заголовка) и скопирует туда структуру.
- **Value Types (`struct`, `record struct`, `readonly record struct`, `enum`, примитивы `int`, `Guid`, `decimal`):**
  - Хранятся **inline** прямо там, где объявлены:
    - локальная переменная метода → **на стеке** (или вообще в регистрах CPU); **исключения:** если переменная захвачена замыканием (лямбдой), итератором `yield` или переживает `await` в `async`-методе — компилятор переносит её в **кучу** (в класс замыкания или сбоксированную `StateMachine`);
    - поле внутри `class` / `record` → **в куче**, прямо внутри тела родительского объекта (без отдельного заголовка 16 байт и лишнего указателя);
    - элемент массива `ProductPrice[]` → **в куче**, но в одном плотном непрерывном блоке памяти (CPU cache-friendly, без заголовка на каждый элемент).
  - Присваивание и передача в метод по умолчанию **копируют значение целиком** (если не передано по `ref` / `in` / `out`).

### Сравнение: `class`, `record`, `interface`, `struct`, `record struct`, `readonly record struct`

| Критерий | `class` | `record` (`record class`) | `interface` | `struct` | `record struct` | `public readonly record struct` |
| --- | --- | --- | --- | --- | --- | --- |
| **Вид типа** | Reference Type | Reference Type | Reference-контракт | Value Type | Value Type | Value Type |
| **Где хранится экземпляр** | Всегда в **куче** (на стеке — 8B ссылка) | Всегда в **куче** (на стеке — 8B ссылка) | В переменной 8B ссылка на объект в **куче** (для `struct` вызывает **boxing**) | **Inline**: стек / регистры / тело объекта / плотный массив (в куче — только при boxing, closure, `async`/`yield`) | **Inline**: стек / регистры / тело объекта / плотный массив | **Inline**: стек / регистры / тело объекта / плотный массив |
| **Заголовок объекта (x64)** | 16 байт (SyncBlock + MethodTable) | 16 байт | Заголовок реального объекта в куче (+16B при boxing структуры) | **0 байт** (если не в boxing) | **0 байт** (если не в boxing) | **0 байт** (если не в boxing) |
| **Сравнение (`==` и `Equals`)** | По ссылке (по умолчанию) | **По значению** (компилятор генерирует `IEquatable<T>`, `==`, `GetHashCode`) | По умолчанию — реализация конкретного типа (осторожно с boxing!) | `ValueType.Equals` через **медленную рефлексию** (если не переопределить вручную), `==` нет | **По значению** (быстрый сгенерированный `IEquatable<T>`, `==`, `GetHashCode` без рефлексии) | **По значению** (быстрый сгенерированный `IEquatable<T>`, `==`, `GetHashCode` без рефлексии) |
| **Иммутабельность** | Мутабельный по умолчанию | Позиционные свойства — `init` (неизменяемы после создания) | Контракт (может требовать `get` или `get; set;`) | Мутабельный по умолчанию | **Ловушка!** Позиционные параметры генерируют `get; set;` (мутабелен!) | **Строго иммутабелен** (`readonly`, позиционные свойства `get; init;`) |
| **Defensive copies (`in` / `readonly` поля)** | Не применимо (ссылка) | Не применимо (ссылка) | Не применимо (ссылка) | **Да!** Компилятор делает скрытую копию при вызове методов/свойств | **Да!** Без `readonly` компилятор делает скрытые копии | **Нет!** Модификатор `readonly` гарантирует отсутствие мутаций |
| **Неразрушающее копирование (`with`)** | Нет | Да (создаёт новый объект в куче) | Нет | Да (с C# 10, копия на стеке) | Да (копия на стеке) | Да (копия на стеке, zero-alloc) |
| **Наследование** | Одиночное наследование классов + интерфейсы | Только от другого `record class` + интерфейсы | Множественное наследование интерфейсов | **Нет** (только реализация интерфейсов) | **Нет** (только реализация интерфейсов) | **Нет** (только реализация интерфейсов) |
| **Когда применять** | Сущности с идентичностью и жизненным циклом (`User`, `Product`), сервисы | DTO, события, сообщения, снимки состояния | Абстракции зависимостей, полиморфизм (`IUnitOfWork`) | Редко (вместо него лучше `readonly struct` или `readonly record struct`) | Почти никогда (из-за мутабельности и defensive copies) | **Value Objects** (`ProductPrice`, `ProductId`), маленькие неизменяемые пары/идентификаторы |

> **Правило выбора размера для `readonly record struct`:** структура идеально работает, пока её размер небольшой (обычно до 16–24 байт, например `decimal` = 16 байт, `Guid` = 16 байт, `long` = 8 байт). Крупные структуры (> 32–64 байт) дорого копировать по значению — их либо передают по `in`, либо делают `record class`.

### Почему в ProductsFlow Value Objects — это `public readonly record struct`?
Пример из `ProductsFlow.Catalog.Domain/ValueObjects/ProductPrice.cs`:
```csharp
public readonly record struct ProductPrice : IComparable<ProductPrice>
{
    public decimal Value { get; }
    // ...
}
```
1. **Zero Heap Allocation:** создание `ProductPrice`, `ProductId`, `OwnerId`, `SearchRevision` не создаёт мусор в Gen0 GC и не тратит по 16 байт на заголовок каждого объекта.
2. **Структурное равенство (`IEquatable<T>`):** компилятор сам генерирует быстрый `Equals(ProductPrice)`, `==`, `!=` и `GetHashCode()` без рефлексии `ValueType.Equals` и без boxing!
3. **Защита от Defensive Copies (`readonly`):** если передать обычный `struct` или мутабельный `record struct` по `in`-ссылке или хранить его в `readonly`-поле класса и вызвать на нём метод, компилятор обязан создать скрытую копию (defensive copy), потому что не уверен, что метод не изменит поля. Модификатор `readonly` на структуре гарантирует неизменяемость и **полностью убирает скрытые копии**.
4. **Иммутабельность без ловушки `record struct`:** у обычного `record struct Point(int X, int Y)` свойства генерируются с `set;`, а добавление `readonly` (`public readonly record struct Point(int X, int Y)`) делает их `init;` и защищает от случайного изменения значения.
5. **Осторожно с Boxing и `interface`:** если передать `readonly record struct` туда, где ожидается `object` или не-generic `interface` (например, `IComparable` вместо `IComparable<T>`), CLR упакует его в кучу (boxing). Использование generic-ограничений (`where T : IComparable<T>`) и структурных дженериков позволяет вызывать методы интерфейса **без boxing** (JIT специализирует код под конкретный value-type).

### `sealed` на классах и девиртуализация JIT
Почти все классы в проекте помечены `sealed` (`public sealed class User`, `public sealed class KeycloakAccountRevoker`):
- **Архитектурно:** запрещает случайное хрупкое наследование (предпочитаем композицию).
- **Производительность (CLR RyuJIT):** JIT точно знает, что у `sealed`-класса нет наследников, поэтому заменяет виртуальные вызовы через vtable на прямые (**devirtualization**) и может их **заинлайнить (inlining)**, а проверку `x is SealedClass` сводит к сравнению одного указателя `MethodTable`.

---

## 2. Современные конструкции C# 12/13 в проекте

### Primary Constructors (C# 12)
```csharp
public sealed class KeycloakRevocationJobs(
    NpgsqlDataSource source, IKeycloakAccountRevoker revoker, TimeProvider clock)
```
- Компилятор создаёт скрытые поля только для параметров, реально используемых в методах/свойствах (если параметр использован лишь в инициализаторе поля или передан в `base(...)` — дублирующее поле не создаётся).
- **Ловушка на собеседовании:** параметры primary constructor **мутабельны** (не `readonly`), поэтому нельзя переприсваивать их в методах.

### Pattern Matching и Switch Expressions
```csharp
if (actor is not { IsActive: true, Role: Role.Admin }) { ... }
if (field.GetString() is { Length: > 0 and <= 16 * 1024 } token) { ... }
if (deleted.StatusCode is not (HttpStatusCode.NoContent or HttpStatusCode.NotFound)) { ... }
```
- **Property pattern (`{ IsActive: true, Role: Role.Admin }`)** одновременно проверяет `!= null` и значения свойств.
- **Relational & Logical patterns (`> 0 and <= 16 * 1024`, `not (... or ...)`)** компилируются в эффективные ветвления без промежуточных переменных.
- **`is { } x`** — идиоматичная проверка на не-`null`, автоматически распаковывающая `Nullable<T>` в `T x` (`if (user.PendingDeactivationId is { } pending)`).

### Nullable Reference Types (NRT), Collection Expressions (`[...]`), `init`/`with`, `checked`
- **NRT (`<Nullable>enable</Nullable>`):** чисто статический анализ на этапе компиляции. Оператор **`!`** (null-forgiving) лишь глушит предупреждение — **runtime-проверки он не добавляет!**
- **Collection Expressions (`[]`):** для пустых коллекций и `ReadOnlySpan<T>` компилятор часто использует `Array.Empty<T>()` или статический буфер в сегменте данных сборки (zero-alloc).
- **`init` + `with`:** `init` разрешает запись только при инициализации (`modreq(IsExternalInit)`), `with` выполняет неразрушающее копирование `record`.
- **`checked` арифметика (`checked(row.Version + 1)`):** без `checked` целочисленное переполнение тихо оборачивается через `long.MinValue`; с `checked` генерируются IL-инструкции `add.ovf`/`conv.ovf`, бросающие `OverflowException` вместо порчи версий и денег.
- **Raw String Literals (`"""..."""`):** чистый многострочный SQL без экранирования и с автоматическим удалением общего отступа.

---

## 3. DI-контейнер и система Options (`IOptions` / `Snapshot` / `Monitor`)

### Времена жизни (Lifetimes) в `Microsoft.Extensions.DependencyInjection`

| Lifetime | Когда создаётся | Когда вызывается `Dispose` | Типичные примеры в ProductsFlow |
| --- | --- | --- | --- |
| **Singleton** | Один раз на весь контейнер | При остановке хоста (`IHost.DisposeAsync`) | `NpgsqlDataSource`, `TimeProvider`, `JwksAccessTokenVerifier`, `AbstractValidator<T>` (FluentValidation), `BackgroundService`, `IDbContextFactory<T>` |
| **Scoped** | Один раз на HTTP-запрос или `CreateAsyncScope()` | При завершении запроса / выходе из `await using scope` | `DbContext`, `IUnitOfWork`, `IUserRepository`, `CatalogTenantContext`, Command/Query Handlers |
| **Transient** | При каждом запросе из DI | При завершении **того scope**, из которого был разрешён! *(Внимание: Transient `IDisposable`, разрешённый из корневого контейнера, живёт вечно → утечка памяти!)* | Лёгкие stateless-хэлперы, `DelegatingHandler` для `IHttpClientFactory` |

### Защита от ошибок DI
- **Captive Dependency:** внедрение `Scoped`-сервиса в `Singleton` (подробно разобрано в [08-background-workers-and-hosting.md](08-background-workers-and-hosting.md)).
- **`ValidateScopes = true` и `ValidateOnBuild = true`:** в ASP.NET Core включены по умолчанию в `Development` и ловят Captive Dependency и незарегистрированные зависимости **на старте приложения**, а не в рантайме при первом запросе пользователя. В продакшн-тестах (`WebApplicationFactory`) полезно включать оба флага явно.

### `IOptions<T>` vs `IOptionsSnapshot<T>` vs `IOptionsMonitor<T>`

| Интерфейс | Lifetime в DI | Подхватывает изменение конфига без рестарта? | Named Options? | Особенности и ловушки |
| --- | --- | --- | --- | --- |
| **`IOptions<T>`** | **Singleton** | Нет (читается 1 раз на старте) | Нет | Минимальный оверхед; безопасен везде |
| **`IOptionsSnapshot<T>`** | **Scoped** | **Да** (перечитывается на каждый HTTP-запрос, стабилен внутри запроса) | Да (`.Get("name")`) | **Нельзя внедрять в Singleton / `BackgroundService`!** (Captive Dependency!) |
| **`IOptionsMonitor<T>`** | **Singleton** | **Да** (`CurrentValue` всегда свежий + коллбэк `OnChange(...)`) | Да (`.Get("name")`) | Можно использовать из Singleton-сервисов (например, `Catalog.IdentityClient` / воркеры). **Ловушка:** `OnChange` возвращает `IDisposable` — если не отписаться, возникает утечка памяти; также `PhysicalFileProvider` на Linux может дергать `OnChange` дважды на одну запись файла |

> **Best Practice:** всегда добавляйте `.ValidateDataAnnotations().ValidateOnStart()` (или `IValidateOptions<T>`), чтобы битая конфигурация валила под сразу на запуске (fail-fast), а не через час на первом запросе.

---

## 4. LINQ, `IEnumerable<T>` vs `IQueryable<T>` и Expression Trees

### Главная разница на собеседовании

| Критерий | `IEnumerable<T>` | `IQueryable<T>` |
| --- | --- | --- |
| Где выполняется фильтр | **В памяти процесса .NET** (LINQ to Objects) | **Переводится провайдером в SQL** (EF Core → PostgreSQL / MS SQL) |
| Тип предикатов | Делегат **`Func<T, bool>`** (скомпилированный IL-код — «чёрный ящик») | Дерево выражений **`Expression<Func<T, bool>>`** (AST-структура данных, которую EF Core разбирает и транслирует в `WHERE`) |
| Ловушка | Если привести `DbSet<Product>` к `IEnumerable<Product>` до `.Where(...)`, EF выгрузит **ВСЮ таблицу** в RAM и отфильтрует её в C#! | Не любой C#-метод переводится в SQL (например, свой хэлпер внутри `.Where(...)` вызовет `InvalidOperationException` в EF Core 3+) |

### Отложенное выполнение (Deferred Execution) и ловушки LINQ
1. **Deferred vs Immediate:** операторы `Where`, `Select`, `OrderBy`, `Skip`, `Take` **не выполняют запрос** — они лишь строят цепочку итераторов (`yield return` state machine) или дополняют дерево `Expression`. Реальное выполнение происходит при `foreach`, `ToListAsync()`, `FirstOrDefaultAsync()`, `CountAsync()`, `AnyAsync()`.
2. **Multiple Enumeration:** если передать `IEnumerable<T>` в метод и дважды сделать `if (items.Any()) { foreach (var x in items) ... }`, запрос к БД или тяжёлый генератор выполнится **дважды**! Материализуйте в `IReadOnlyList<T>` (`ToListAsync()`), если нужно несколько проходов.
3. **N+1 проблема в EF Core:**
   - Загрузка 100 заказов и в цикле обращение к `order.Lines` (при Lazy Loading или отдельным запросом) порождает **1 + 100 SQL-запросов**.
   - **Решения:**
     - **DTO Projection (`.Select(o => new OrderDto(...))`)** — лучший вариант для Read-запросов: вытягивает только нужные колонки, без Change Tracker!
     - **`Include` + `AsSplitQuery()`** — при загрузке нескольких коллекций (`Include(o => o.Lines).Include(o => o.Transitions)`) один `JOIN` даёт декартово произведение (**Cartesian Explosion**: 100 × 50 = 5000 дублирующихся строк!); `AsSplitQuery()` разбивает запрос на 2 чистых `SELECT` без дублей.

---

## 5. Исключения, фильтры `when` и сохранение Stack Trace

### `throw;` vs `throw ex;`
- **`throw;`** перевыбрасывает исходное исключение, **сохраняя оригинальный `StackTrace`** (точную строку, где произошла ошибка).
- **`throw ex;`** **перезаписывает `StackTrace`** текущей строкой `catch`-блока — вы теряете реальное место падения в продакшн-логах!
- Если нужно пробросить исключение из другого потока или сохранённой переменной без потери стека — используйте `ExceptionDispatchInfo.Capture(ex).Throw()`.

### Зачем нужны Exception Filters (`catch (...) when (...)`)
Пример из `KeycloakRevocationJobs` и воркеров ProductsFlow:
```csharp
catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
{
    // Это наш локальный 25-секундный таймаут к Keycloak, а не остановка приложения!
    return RevokeResult.Unavailable("timeout");
}
```
**Внутренняя механика CLR (двухпроходная обработка исключений):**
1. **Первый проход (Search Pass):** CLR идёт вверх по стеку и вычисляет предикаты `when (...)` **ДО раскрутки стека (stack unwinding)** и **ДО выполнения блоков `finally`**!
2. Если `when` вернул `false`, стек остаётся абсолютно нетронутым — в crash dump и отладчике сохраняются все локальные переменные в точке сбоя, а перехваченный `catch` даже не запускается (в отличие от `catch { if (...) throw; }`, который уже успел раскрутить стек и сломать дамп).

---

## 6. Асинхронность (`async`/`await`), потоки и `IAsyncEnumerable`

### Как `async`/`await` работает под капотом (State Machine)

```mermaid
flowchart TD
    A["Вызов async-метода"] --> B["Компилятор создаёт struct StateMachine<br/>(IAsyncStateMachine)"]
    B --> C{"Awaiter.IsCompleted == true?<br/>(синхронный быстрый путь)"}
    C -- "Да" --> D["Продолжаем синхронно на том же потоке!<br/>Ноль переключений контекста"]
    C -- "Нет (реальный I/O)" --> E["StateMachine боксится в кучу,<br/>регистрируется continuation на I/O Completion Port (epoll/IOCP)"]
    E --> F["Поток CLR возвращается в ThreadPool<br/>и обслуживает другие HTTP-запросы"]
    F --> G["ОС сигнализирует о завершении I/O<br/>→ MoveNext() на свободном потоке ThreadPool"]
```

**Ключевые факты для собеседования:**
1. **`async` не создаёт новый поток!** Пока идёт сетевой или дисковый I/O (PostgreSQL, RabbitMQ, Keycloak), **ни один поток не занят** (работают асинхронные сокеты ОС: `epoll` на Linux, `IOCP` на Windows).
2. В ASP.NET Core **нет `SynchronizationContext`**, поэтому после `await` продолжение выполняется на любом свободном потоке ThreadPool. В библиотечном коде (`libs/*`) иногда всё же пишут `ConfigureAwait(false)`, чтобы библиотека была безопасна и при вызове из UI-приложений.
3. **`Task<T>` vs `ValueTask<T>`:**
   - `Task<T>` — ссылочный тип (можно `await` многократно, кэшировать, передавать в `Task.WhenAll`).
   - `ValueTask<T>` — структура (ноль аллокаций при синхронном завершении или пулинге `IValueTaskSource`), но **нельзя** `await` дважды и нельзя читать `.Result` до завершения! `IAsyncDisposable.DisposeAsync()` возвращает `ValueTask`.
4. **Запрет sync-over-async (`.Result` / `.Wait()`):** блокирует поток ThreadPool → под нагрузкой **ThreadPool Starvation** (пул добавляет новые потоки медленно, латентность взлетает до секунд).
5. **`CancellationToken` и `CreateLinkedTokenSource`:**
   ```csharp
   using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
   deadline.CancelAfter(RequestBudget);
   ```
   `using` на `CancellationTokenSource` **обязателен**: без него в родительском токене (`stoppingToken`, живущем днями!) остаётся callback-ссылка, вызывающая **утечку памяти** на каждом запросе.

### `IAsyncEnumerable<T>` и потоковое чтение (`await foreach`)
Пример из `KeycloakAccountRevoker.RevokeOfflineSessionsAsync`:
```csharp
using var listed = await SendAsync(HttpMethod.Get, url, token, null, ct,
    HttpCompletionOption.ResponseHeadersRead);
await using var stream = await listed.Content.ReadAsStreamAsync(ct);
await foreach (var entry in JsonSerializer.DeserializeAsyncEnumerable<JsonElement>(stream, SessionListOptions, ct))
{
    ...
}
```
`HttpCompletionOption.ResponseHeadersRead` + `DeserializeAsyncEnumerable<T>` обрабатывают массив из тысяч offline-сессий с памятью **O(1)**, не переполняя буфер `MaxResponseContentBufferSize = 128 KB` и не аллоцируя гигантские массивы в LOH.

---

## 7. Многопоточность и примитивы синхронизации в ProductsFlow

| Примитив | Где используется в проекте | Как работает и зачем именно он |
| --- | --- | --- |
| **`volatile`** | `JwksAccessTokenVerifier.snapshot`, `IdentitySloMetricsSampler.snapshot` | Создаёт барьер памяти (acquire/release semantics), гарантируя, что потоки на разных ядрах CPU увидят свежую ссылку на неизменяемый `record` без `lock` на горячем пути чтения. **Не делает составные операции (`x++`) атомарными!** |
| **`SemaphoreSlim(1, 1)`** | `JwksAccessTokenVerifier.refresh` | В отличие от `lock (obj)` (`Monitor` / C# 13 `System.Threading.Lock`), поддерживает **`await WaitAsync(ct)`** внутри критической секции (обновление JWKS по HTTP). |
| **`Interlocked.Exchange` / `Increment` / `CompareExchange`** | `JwksAccessTokenVerifier.Dispose()`, lock-free счётчики | Атомарная CPU-инструкция (`LOCK XCHG` / `LOCK CMPXCHG`) без перехода в ядро ОС. Гарантирует однократный `Dispose()` без гонок. |
| **`TaskCompletionSource(RunContinuationsAsynchronously)`** | `IdentityDeactivationWorker.started`, тестовые барьеры | **Критичный флаг `RunContinuationsAsynchronously`!** Без него `TrySetResult()` может синхронно выполнить продолжение ожидающего кода прямо на потоке вызывающего (риск deadlock и захвата чужих блокировок). |
| **`Channel<T>`** | Асинхронные producer/consumer очереди в памяти | Современная async-замена `BlockingCollection<T>`: поддерживает `BoundedChannelOptions` (backpressure), `SingleReader`/`SingleWriter` оптимизации и `ReadAllAsync(ct)`. |

---

## 8. Дженерики, `Span<T>`, `Memory<T>`, `ArrayPool<T>`, `static`-лямбды и Source Generators

### Вариантность в дженериках (`in` / `out`)
В `libs/ProductsFlow.Kernel.Platform/Cqrs/ICommandHandler.cs`:
```csharp
public interface ICommandHandler<in TCommand, TResponse> where TCommand : ICommand<TResponse>
```
- **`in TCommand` (контравариантность):** только во входных позициях (параметры).
- **`out T` (ковариантность, `IReadOnlyList<out T>`):** только в выходных позициях (возврат).
- **`List<T>` инвариантен**, потому что одновременно принимает и возвращает `T` (иначе в `List<Dog>`, приведённый к `List<Animal>`, можно было бы положить `Cat`).

### `Span<T>` vs `Memory<T>` vs `ArrayPool<T>`

| Тип | Где живёт | Можно пересекать `await` / хранить в поле `class`? | Зачем нужен |
| --- | --- | --- | --- |
| **`Span<T>` / `ReadOnlySpan<T>`** | **`ref struct`** (строго стек!) | **Нет!** (иначе стек мог бы быть уничтожен, пока ссылка жива) | Мгновенный zero-alloc срез массива, строки (`AsSpan`), `stackalloc` (как в `KeycloakRevocationWorker.IsRealmAuthority`) |
| **`Memory<T>` / `ReadOnlyMemory<T>`** | Обычный `struct` (ссылка на массив/owner + offset + length) | **Да!** | Передача буферов в `async` I/O (`Stream.ReadAsync(Memory<byte>)`, RabbitMQ `ReadOnlyMemory<byte> Body`) без копирования `byte[]` |
| **`ArrayPool<byte>.Shared`** | Пул переиспользуемых массивов | Да (`Rent` → `try/finally Return`) | Избавляет от постоянных аллокаций больших буферов в **LOH** (объекты `>= 85 KB`) |

### `static`-лямбды и Source Generators
1. **`static`-лямбды** (`RequestContextMiddleware`, `IdentityApi`): запрещают захват локальных переменных компилятором → **0 closure-аллокаций** на каждый HTTP-запрос; делегат кэшируется один раз, а контекст передаётся явным параметром `state`.
2. **`[LoggerMessage]` Source Generator:** на этапе компиляции генерирует проверку `logger.IsEnabled(level)` и кэшированный делегат `LoggerMessage.Define` → **0 boxing**, 0 `params object[]`, 0 парсинга шаблона строки.
3. **`[JsonSerializable]` (`System.Text.Json`):** compile-time сериализация без runtime reflection.

---

## 9. HTTP-клиенты, время, ресурсы и CLR GC в Kubernetes

### `HttpClient`, `SocketsHttpHandler`, `TimeProvider` и `Stopwatch`
1. **Socket Exhaustion vs DNS Starvation:**
   - `new HttpClient()` на каждый запрос → закрытые сокеты копятся в `TIME_WAIT` → **Socket Exhaustion**.
   - Вечный Singleton `HttpClient` без `PooledConnectionLifetime` → игнорирует смену DNS в K8s → **DNS Starvation**.
   - **Решение ProductsFlow:** `IHttpClientFactory` + `SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2), AllowAutoRedirect = false, UseCookies = false }`.
2. **`TimeProvider` (.NET 8+):** в продакшене `TimeProvider.System`, в тестах — `TestClock` (`clock.Advance(TimeSpan.FromSeconds(30))`), позволяющий тестировать 30s grace window, 60s lease и 5m backoff за миллисекунды без `Thread.Sleep`!
3. **Монотонные длительности:** `Stopwatch.GetTimestamp()` + `Stopwatch.GetElapsedTime(started)` — zero-alloc и иммунны к скачкам системных часов NTP (в отличие от `DateTime.UtcNow`).

### CLR Garbage Collector (GC) и контейнеры Kubernetes
- **Поколения:** **Gen0** (быстрая сборка короткоживущих DTO), **Gen1** (буфер), **Gen2** (долгоживущие кэши — дорогая сборка), **LOH** (`>= 85 000` байт, не компактифицируется по умолчанию → риск фрагментации), **POH** (закреплённые буферы для нативного I/O сокетов).
- **Workstation GC (`DOTNET_gcServer=0`):** 1 куча, минимум памяти — для коротких K8s Job миграторов (`Host.Migrator`).
- **Server GC (`DOTNET_gcServer=1`) + DATAS (`DOTNET_GCDynamicAdaptationMode=1`):** по куче на ядро для максимального throughput; DATAS (.NET 9/10) динамически сжимает число куч на низкой нагрузке.
- **Ловушка `DOTNET_GCHeapHardLimitPercent` в CoreCLR:** парсится как **HEX**! Строка `"75"` читается как `0x75 = 117%` и игнорируется → **`OOMKilled (Exit 137)`**. Для 75% нужно **`0x4B`** (25% остаётся на JIT, стеки потоков, TLS/OpenSSL и нативные буферы). В Helm-чартах `Catalog` и `Identity` используется `printf "0x%X" (int .Values.global.gcHeapHardLimitPercent)`.

---

## 10. Тестирование в .NET: пирамида тестов, xUnit и Testcontainers

В ProductsFlow принцип тестирования — **проверять реальное поведение систем, а не моки EF Core**:

| Уровень | Инструменты в проекте | Что проверяет |
| --- | --- | --- |
| **Unit Tests** | xUnit + чистый Domain + `TestClock : TimeProvider` | Инварианты агрегатов (`User`, `Product`, `PaymentAuthorization`), Value Objects, чистый `ProductStateEvolver`, `Result<T, DomainError>` |
| **Architecture Tests** | Reflection / NetArchTest (`CatalogArchitectureTests`, `IdentityObservabilityIntegrationTests`) | Границы слоёв Clean Architecture (`Domain` без EF/ASP.NET, `Contracts` без `Domain`, Worker-хосты без `Microsoft.AspNetCore.*`) |
| **Integration / Polyglot Tests** | **Testcontainers** + `IClassFixture` / `ICollectionFixture<CatalogPolyglotFixture>` + `WebApplicationFactory` | Реальные контейнеры **PostgreSQL, MS SQL Server, RabbitMQ, OpenSearch, Redis, Keycloak 26.8.2** — тестируют настоящие `FOR UPDATE SKIP LOCKED`, `UPDLOCK`, `CHECK`-constraints, миграции, JWKS и Token Exchange! |

### Почему нельзя тестировать EF Core / SQL через `UseInMemoryDatabase`
`UseInMemoryDatabase` не поддерживает транзакции, строчные блокировки (`FOR UPDATE`), `CHECK`-ограничения, уникальные частичные индексы, raw SQL (`Npgsql`) и диалект PostgreSQL/MS SQL. Тест на InMemory проходит зелёным, а в production падает SQL или возникает race condition! **Testcontainers + `ICollectionFixture`** поднимают один общий контейнер на набор тестов и дают 100% достоверность за секунды.

---

## 11. Вопросы и мини-задачи для собеседования (.NET / C#, 25 вопросов)

### Память, типы и синтаксис
1. Где хранится `struct`, объявленный как поле внутри `class`? А локальный `struct` внутри `async`-метода, если он используется после `await`? *(Внутри тела класса в куче; внутри сбоксированной state machine в куче.)*
2. Зачем писать `readonly struct`, а не просто `struct` с `get`-свойствами? *(Убирает скрытые defensive copies при передаче по `in` или чтении из `readonly`-поля.)*
3. Как `sealed` ускоряет работу кода на уровне RyuJIT? *(Девиртуализация vtable, инлайнинг, быстрая проверка типа по одному `MethodTable`.)*
4. Почему `IReadOnlyList<Dog>` можно присвоить `IReadOnlyList<Animal>`, а `List<Dog>` — нельзя `List<Animal>`? *(Ковариантность `out` vs инвариантность.)*
5. Что вернёт `long.MaxValue + 1` без `checked` и с `checked`? *(`long.MinValue` vs `OverflowException`.)*
6. Почему параметры Primary Constructor не эквивалентны `private readonly` полям? *(Они мутабельны.)*
7. Чем `static x => ...` отличается от обычной лямбды `x => ...`? *(Запрещает closure-аллокацию в куче.)*
8. Почему `ReadOnlySpan<char>` нельзя сохранить в поле класса и нельзя использовать через `await`, а `ReadOnlyMemory<byte>` — можно? *(`ref struct` на стеке vs обычный `struct`.)*

### DI, Options, LINQ и исключения
9. Что такое **Captive Dependency**, и какие три способа её избежать в `BackgroundService`? *(Scoped в Singleton → `IServiceScopeFactory.CreateAsyncScope`, `IDbContextFactory`, Singleton `NpgsqlDataSource`.)*
10. В чём разница между `IOptions<T>`, `IOptionsSnapshot<T>` и `IOptionsMonitor<T>`, и почему `IOptionsSnapshot<T>` нельзя внедрять в Singleton?
11. Что произойдёт, если разрешить `Transient` `IDisposable` сервис из корневого `IServiceProvider`? *(Утечка памяти до остановки приложения.)*
12. Чем `IEnumerable<T>` отличается от `IQueryable<T>` с точки зрения типов (`Func` vs `Expression`) и выполнения SQL?
13. Что такое **Cartesian Explosion** при нескольких `.Include(...)` в EF Core и как её решает `.AsSplitQuery()`?
14. В чём разница между `throw;` и `throw ex;`? *(Сохранение vs перезапись `StackTrace`.)*
15. Как `catch (Exception ex) when (predicate)` работает на уровне CLR и чем он лучше `if (!predicate) throw;` внутри `catch`? *(Проверяется на первом проходе ДО раскрутки стека и `finally`.)*

### Асинхронность и многопоточность
16. Что происходит с потоком ThreadPool во время `await httpClient.GetAsync(...)`? Почему `Task.Run` для I/O в ASP.NET Core — антипаттерн?
17. Чем `ValueTask<T>` отличается от `Task<T>` и какие два правила запрещено нарушать с `ValueTask<T>`? *(Нельзя `await` дважды и нельзя `.Result` до завершения.)*
18. Почему `.Result` / `.Wait()` приводят к **ThreadPool Starvation**, даже если deadlock не наступил (в ASP.NET Core нет `SynchronizationContext`)?
19. Почему нельзя делать `await` внутри `lock (obj)` и как реализовать Double-Checked Locking с `SemaphoreSlim(1, 1)`?
20. Зачем поле `snapshot` помечено `volatile` и почему `volatile` **не** защищает `counter++`? *(Гарантирует memory barrier/видимость, но не атомарность RMW — нужен `Interlocked`.)*
21. Зачем указывать `TaskCreationOptions.RunContinuationsAsynchronously` в `TaskCompletionSource`? *(Исключает синхронный запуск continuation на потоке вызывающего `TrySetResult`.)*
22. Зачем вызывать `using` на `CancellationTokenSource.CreateLinkedTokenSource(stoppingToken)`? *(Иначе утечка callback-подписки в долгоживущем родительском токене.)*

### Инфраструктура, GC и тестирование
23. Объясните разницу между **Socket Exhaustion** и **DNS Starvation** в `HttpClient` и роль `SocketsHttpHandler.PooledConnectionLifetime`.
24. Почему `DOTNET_GCHeapHardLimitPercent=75` не сработает в CoreCLR (нужно `0x4B`), зачем оставлять 25% запаса от `memory.limits`, и что такое **DATAS** в .NET 9/10?
25. Почему интеграционные тесты с БД лучше писать на **Testcontainers**, а не на `EF Core InMemory`, и какую проблему решает `TimeProvider` в тестах?
