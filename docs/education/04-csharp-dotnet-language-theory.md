# Конструкции C# (12/13) и внутренняя кухня .NET 10 (на примерах ProductsFlow)

> Подробная теория по языку C#, памяти, многопоточности, асинхронности и CLR/GC для уверенного прохождения технических собеседований — с разбором реальных конструкций из кода ProductsFlow.

---

## 1. Система типов, стек, куча и `readonly record struct`

### Reference Types vs Value Types
- **Reference Types (`class`, `record class`, `interface`, `delegate`, `string`, массивы):**
  - Сам объект всегда живёт в **управляемой куче (Managed Heap)** и имеет заголовок (Object Header + MethodTable pointer — 16 байт на x64 + поля + выравнивание).
  - Переменная хранит ссылку (8 байт на x64). Присваивание копирует ссылку.
- **Value Types (`struct`, `readonly record struct`, `enum`, примитивы `int`, `Guid`, `decimal`):**
  - Хранятся **inline** там, где объявлены: локальная переменная метода — на стеке (если не захвачена замыканием или `async` state machine!); поле класса — прямо внутри тела объекта в куче (без отдельного заголовка и лишнего указателя!).
  - Присваивание копирует значение целиком.

### Почему в ProductsFlow Value Objects — это `readonly record struct`?
Пример из `ProductsFlow.Catalog.Domain/ValueObjects/ProductPrice.cs`:
```csharp
public readonly record struct ProductPrice : IComparable<ProductPrice>
{
    public decimal Value { get; }
    // ...
}
```
1. **Zero Heap Allocation:** создание `ProductPrice`, `ProductId`, `OwnerId`, `SearchRevision` не создаёт мусор в Gen0 GC.
2. **Структурное равенство (`IEquatable<T>`):** компилятор сам генерирует быстрый `Equals(ProductPrice)` и `GetHashCode()` без рефлексии `ValueType.Equals` и без boxing!
3. **Защита от Defensive Copies (`readonly`):** если передать обычный `struct` по `in`-ссылке или хранить его в `readonly`-поле и вызвать на нём метод, компилятор обязан создать скрытую копию (defensive copy), потому что не уверен, что метод не изменит поля. Модификатор `readonly` на структуре гарантирует неизменяемость и **убирает скрытые копии**.
4. **Осторожно с Boxing:** если передать `struct` туда, где ожидается `object` или не-generic интерфейс (например, `IComparable` вместо `IComparable<T>`), CLR упакует его в кучу (boxing). Использование generic-ограничений (`where T : IComparable<T>`) избегает boxing.

### `sealed` на классах и девиртуализация JIT
Почти все классы в проекте помечены `sealed` (`public sealed class User`, `public sealed class KeycloakAccountRevoker`).
- **Архитектурно:** запрещает случайное хрупкое наследование.
- **Производительность (CLR JIT):** компилятор RyuJIT точно знает, что у `sealed`-класса нет наследников, поэтому заменяет виртуальные вызовы (через vtable) на прямые вызовы (**devirtualization**) и может их **заинлайнить (inlining)**, а проверки типов `is SealedClass` сводит к сравнению одного указателя `MethodTable`.

---

## 2. Современные конструкции C# 12/13 в проекте

### Primary Constructors (C# 12)
Пример (`KeycloakRevocationJobs.cs`, `IdentityApi.cs`):
```csharp
public sealed class KeycloakRevocationJobs(
    NpgsqlDataSource source, IKeycloakAccountRevoker revoker, TimeProvider clock)
```
- Параметры конструктора доступны во всём теле класса. Компилятор создаёт скрытые поля только для тех параметров, которые используются в методах (если параметр использован лишь в инициализаторе поля — лишнее поле не создаётся!).
- **Ловушка на собеседовании:** параметры primary constructor **мутабельны** (в отличие от `private readonly` полей), поэтому не переприсваивайте их внутри методов (или явно сохраняйте в `private readonly` поле, когда важна защита от перезаписи).

### Pattern Matching и Switch Expressions
Примеры из `KeycloakAccountRevoker.cs` и `IdentityDeactivationService.cs`:
```csharp
if (actor is not { IsActive: true, Role: Role.Admin }) { ... }
if (field.GetString() is { Length: > 0 and <= 16 * 1024 } token) { ... }
if (deleted.StatusCode is not (HttpStatusCode.NoContent or HttpStatusCode.NotFound)) { ... }
```
- **Property pattern (`{ IsActive: true, Role: Role.Admin }`)** одновременно проверяет `actor != null` и значения свойств.
- **Relational & Logical patterns (`> 0 and <= 16 * 1024`, `not (... or ...)`)** компилируются в эффективные ветвления без лишних промежуточных переменных.
- **`is { } x`** — идиоматичная проверка на не-`null` (работает и для `Nullable<T>`, распаковывая `T` в `x`, например `if (user.PendingDeactivationId is { } pending)`).
- **`switch`-выражения** проверяют исчерпываемость (exhaustiveness) и не требуют `break`.

### Nullable Reference Types (NRT)
В проекте включено `<Nullable>enable</Nullable>`:
- На уровне байткода IL `string` и `string?` — один и тот же тип, но компилятор выполняет статический анализ потока данных (flow analysis) и выдаёт предупреждения при возможном `NullReferenceException`.
- **Null-forgiving operator (`!`)** (например, `user.PendingDeactivationId!.Value` после успешного `Deactivate()`) лишь подавляет предупреждение компилятора — **он не добавляет runtime-проверку!**

### Collection Expressions (`[...]`, C# 12)
```csharp
private readonly List<UserEvent> events = [];
ValidAlgorithms = [SecurityAlgorithms.RsaSha256];
```
- Унифицированный синтаксис для массивов, `List<T>`, `Span<T>`, `IReadOnlyCollection<T>`. Для пустых коллекций и `ReadOnlySpan<T>` компилятор часто использует `Array.Empty<T>()` или статический буфер в сегменте данных сборки (zero-alloc).

### `init`-свойства, `with`-выражения и `record`
```csharp
public sealed record UserEvent(string EventType, Guid UserId, ...)
{
    public Guid? OperationId { get; init; }
}
// Неразрушающая копия (non-destructive mutation):
var copy = duplicate with { Body = newBytes };
```
- `init` разрешает присвоить значение только в конструкторе или object initializer, после чего свойство неизменяемо (под капотом `modreq(IsExternalInit)`).
- `with` вызывает синтезированный конструктор копирования и меняет указанные поля на копии.

### `checked` арифметика
В `PostgresUserRepository.cs` и `ProductPrice.cs`:
```csharp
row.Version = checked(row.Version + 1);
return Result.Success<long, DomainError>(checked((long)rounded));
```
- По умолчанию целочисленное переполнение в C# **не бросает исключение** (тихо оборачивается через `long.MinValue`). Блок/выражение `checked(...)` генерирует IL-инструкции с проверкой (`add.ovf`, `conv.ovf.i8`) и гарантирует `OverflowException` вместо повреждения данных или отрицательных денег/версий.

### Raw String Literals (`"""..."""`)
Используются для всех SQL-запросов (`ClaimSql`, `SnapshotSql`): не требуют экранирования кавычек и автоматически удаляют общий отступ по позиции закрывающих `"""`.

---

## 3. Асинхронность (`async`/`await`), потоки и `IAsyncEnumerable`

### Как `async`/`await` работает под капотом (State Machine)

```mermaid
flowchart TD
    A["Вызов async-метода"] --> B["Компилятор создаёт struct StateMachine<br/>(IAsyncStateMachine)"]
    B --> C{"Awaiter.IsCompleted == true?<br/>(синхронный быстрый путь)"}
    C -- "Да" --> D["Продолжаем синхронно на том же потоке!<br/>Ноль переключений контекста"]
    C -- "Нет (реальный I/O)" --> E["StateMachine боксится в кучу,<br/>регистрируется continuation на I/O Completion Port"]
    E --> F["Поток CLR возвращается в ThreadPool<br/>и обслуживает другие HTTP-запросы"]
    F --> G["ОС сигнализирует о завершении I/O<br/>→ MoveNext() на свободном потоке ThreadPool"]
```

**Ключевые факты для собеседования:**
1. **`async` не создаёт новый поток!** Пока идёт сетевой или дисковый I/O (PostgreSQL, RabbitMQ, Keycloak), **ни один поток не занят**.
2. В ASP.NET Core **нет `SynchronizationContext`**, поэтому после `await` продолжение выполняется на любом свободном потоке ThreadPool (в отличие от UI WPF/WinForms).
3. **`Task` vs `ValueTask`:**
   - `Task<T>` — класс (ссылочный тип в куче), можно `await` сколько угодно раз, кешировать, передавать в `Task.WhenAll`.
   - `ValueTask<T>` — структура (без аллокации при синхронном завершении или пулинге `IValueTaskSource`), но **нельзя** `await` дважды и нельзя вызывать `.Result` до завершения! В `IAsyncDisposable.DisposeAsync()` возвращается именно `ValueTask`.
4. **Никогда не делайте `.Result` / `.Wait()` (sync-over-async):** это блокирует поток ThreadPool и под нагрузкой приводит к **ThreadPool Starvation** (задержки растут лавинообразно, пока ThreadPool инжектирует по 1–2 потока в секунду).
5. **`CancellationToken` и `CreateLinkedTokenSource`:**
   - В `KeycloakRevocationJobs` / `IdentityApi` используется связка токена остановки приложения (`stoppingToken`/`RequestAborted`) и локального бюджета времени (`deadline.CancelAfter(RequestBudget)`):
     ```csharp
     using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
     deadline.CancelAfter(RequestBudget);
     ```
   - `catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)` точно отличает **наш локальный таймаут** (Keycloak не ответил за 25с → `Unavailable` + retry) от **остановки хоста** (нужно немедленно корректно завершиться).
   - `using` на `CancellationTokenSource` обязателен, чтобы отписать callback от родительского токена и не получить утечку памяти!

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
- `HttpCompletionOption.ResponseHeadersRead` не буферизует всё тело ответа в RAM (`byte[]` / `MemoryStream`), а отдаёт сетевой поток сразу после заголовков.
- `DeserializeAsyncEnumerable<T>` читает JSON-массив поэлементно асинхронно — память остаётся **O(1)** даже при тысячах offline-сессий, а буфер `MaxResponseContentBufferSize = 128 KB` не переполняется.

---

## 4. Многопоточность и примитивы синхронизации в ProductsFlow

| Примитив | Где используется в проекте | Как работает и зачем именно он |
| --- | --- | --- |
| **`volatile`** | `JwksAccessTokenVerifier.snapshot`, `IdentitySloMetricsSampler.snapshot` | Создаёт барьер памяти (acquire/release semantics), гарантируя, что потоки на разных ядрах CPU увидят свежую ссылку на неизменяемый `record` без `lock` на горячем пути чтения! |
| **`SemaphoreSlim(1, 1)`** | `JwksAccessTokenVerifier.refresh` | В отличие от `lock (obj)` (Monitor), позволяет делать **`await WaitAsync(ct)`** внутри критической секции (обновление JWKS по HTTP). Применена схема Double-Checked Locking: быстрый путь без блокировки → `WaitAsync` → повторная проверка свежести кэша. |
| **`Interlocked.Exchange` / `Increment`** | `JwksAccessTokenVerifier.Dispose()`, счётчики в тестах | Атомарная CPU-инструкция (`LOCK XCHG` / `LOCK XADD`) без переключения в ядро ОС. Гарантирует однократный `Dispose()` без гонок. |
| **`TaskCompletionSource(RunContinuationsAsynchronously)`** | `IdentityDeactivationWorker.started`, тестовые барьеры | **Критичный флаг `RunContinuationsAsynchronously`!** Без него `TrySetResult()` может синхронно выполнить продолжение ожидающего кода прямо на потоке вызывающего (риск deadlock и захвата чужих блокировок). |
| **`ConcurrentDictionary` / `ConcurrentBag`** | Тестовые моки и сборщики метрик | Потокобезопасные lock-free / fine-grained-lock коллекции. |

---

## 5. Дженерики, Вариантность, `static`-лямбды, `Span<T>` и Source Generators

### Контравариантность (`in`) и ковариантность (`out`) в дженериках
В `libs/ProductsFlow.Kernel.Platform/Cqrs/ICommandHandler.cs`:
```csharp
public interface ICommandHandler<in TCommand, TResponse> where TCommand : ICommand<TResponse>
```
- **`in TCommand` (контравариантность):** тип `TCommand` используется **только во входных позициях** (параметры методов). Позволяет использовать обработчик базовой команды там, где ожидается обработчик производной.
- **`out T` (ковариантность, например `IEnumerable<out T>`, `IReadOnlyList<out T>`):** тип `T` используется **только в выходных позициях** (возвращаемое значение). Позволяет передать `IReadOnlyList<ProductCreatedEvent>` туда, где ожидается `IReadOnlyList<IDomainEvent>`.
- Инвариантные типы (например, `List<T>`, `Task<T>`) не могут быть ни `in`, ни `out`, потому что одновременно принимают и возвращают `T`.

### `static`-лямбды (Zero-Alloc)
Пример из `RequestContextMiddleware.cs` и `IdentityApi.cs`:
```csharp
context.Response.OnStarting(static state =>
{
    var (response, id) = ((HttpResponse, string))state;
    response.Headers["X-Request-ID"] = id;
    return Task.CompletedTask;
}, (context.Response, requestId));
```
- Обычная лямбда, захватывающая локальную переменную (`requestId`), заставляет компилятор сгенерировать скрытый **closure-класс в куче** и новый экземпляр делегата на каждый запрос.
- `static`-лямбда **запрещает захват переменных** на уровне компиляции: делегат кэшируется компилятором один раз в статическом поле, а состояние передаётся явным параметром `state`.

### `Span<T>` / `ReadOnlySpan<T>`
Пример из `KeycloakRevocationWorker.IsRealmAuthority`:
```csharp
var name = authority.AbsolutePath.AsSpan(realm + "/realms/".Length);
return !name.IsEmpty && !name.Contains('/') && !name.Contains('%');
```
- `ReadOnlySpan<char>` — это **`ref struct`** (живёт строго на стеке, не может быть полем класса, не может пересекать `await` и не может быть упакована в `object`).
- В отличие от `string.Substring(...)`, `AsSpan(...)` **не аллоцирует новую строку** — это просто указатель + длина поверх существующей памяти!

### Source Generators (Compile-Time Codegen вместо Reflection)
В .NET 10 рефлексия в рантайме вытесняется генераторами исходного кода на этапе компиляции:
1. **`[LoggerMessage]` (`partial` методы):**
   ```csharp
   [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Identity SLO metrics sample failed ({ErrorType})")]
   private static partial void LogSampleFailure(ILogger logger, string errorType);
   ```
   Генератор создаёт код, который сначала проверяет `logger.IsEnabled(...)` и использует кэшированный `LoggerMessage.Define` — **0 аллокаций** (нет `params object[]` и boxing аргументов, нет парсинга шаблона строки на каждый лог!).
2. **`[JsonSerializable]` (System.Text.Json Source Generator):** генерирует код сериализации без runtime reflection, снижая холодный старт и аллокации.

---

## 6. HTTP-клиенты, время и ресурсы в .NET 10

### Почему нельзя делать `new HttpClient()` на каждый запрос (и почему Singleton `HttpClient` тоже опасен)
1. **`new HttpClient()` в `using` на каждый запрос:** закрытый TCP-сокет уходит в состояние ОС `TIME_WAIT` (до 60–240 секунд). Под нагрузкой заканчиваются эфемерные порты → **Socket Exhaustion**.
2. **Вечный Singleton `HttpClient` без ротации соединений:** держит открытые TCP-соединения бесконечно и **не замечает смену DNS-записей** (например, при перевыкатке подов/сервисов в Kubernetes!).
3. **Правильное решение (используется везде в ProductsFlow):**
   ```csharp
   services.AddHttpClient(...)
       .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
       {
           PooledConnectionLifetime = TimeSpan.FromMinutes(2),
           AllowAutoRedirect = false,
           UseCookies = false
       });
   ```
   `PooledConnectionLifetime = 2m` автоматически пересоздаёт соединения раз в 2 минуты (подхватывая новый DNS) и переиспользует пул сокетов без утечек!

### `TimeProvider` и `Stopwatch.GetTimestamp()`
- **`TimeProvider` (.NET 8+):** встроенная абстракция времени (`GetUtcNow()`, `GetTimestamp()`, `GetElapsedTime()`, `Task.Delay(delay, clock, ct)`). В продакшене инжектируется `TimeProvider.System`, в тестах — `TestClock` (`clock.Advance()`), что позволяет тестировать 30-секундный grace-window, 1-минутную аренду и 5-минутный backoff за миллисекунды!
- **Почему длительности измеряются через `Stopwatch.GetTimestamp()` / `Stopwatch.GetElapsedTime(started)`, а не `DateTime.UtcNow`:**
  - `DateTime.UtcNow` — системные (wall-clock) часы: они могут **прыгать назад** при синхронизации NTP, давая отрицательную длительность!
  - `Stopwatch.GetTimestamp()` — монотонные аппаратные часы (zero-alloc, в отличие от `Stopwatch.StartNew()`, который аллоцирует объект `Stopwatch` в куче!).

### `IDisposable` и `IAsyncDisposable`
- `using` / `await using` разворачиваются компилятором в `try { ... } finally { resource?.Dispose(); }`.
- Для БД (`NpgsqlConnection`, `NpgsqlTransaction`, `DbContext`, `WebApplication`) всегда используется `await using` (`IAsyncDisposable`), чтобы не блокировать поток при асинхронном закрытии/откате сетевой транзакции.

---

## 7. CLR Garbage Collector (GC) и контейнеры Kubernetes

### Поколения кучи (Generational GC)
- **Gen0** — самые короткоживущие объекты (DTO, строки запроса); собирается очень быстро и часто.
- **Gen1** — буфер между Gen0 и Gen2.
- **Gen2** — долгоживущие объекты (кэши, синглтоны); полная сборка дорогая.
- **LOH (Large Object Heap)** — объекты `>= 85 000` байт (большие массивы/буферы); не компактифицируются по умолчанию → риск фрагментации (именно поэтому `MaxResponseContentBufferSize` ограничен, а списки offline-сессий стримятся!).
- **POH (Pinned Object Heap)** — закреплённые буферы для нативного I/O (сокеты Kestrel/Npgsql).

### Workstation GC vs Server GC + DATAS (.NET 9/10)
- **Workstation GC (`DOTNET_gcServer=0`):** 1 куча на процесс, меньше памяти — используется для коротких K8s Job миграторов (`Host.Migrator`).
- **Server GC (`DOTNET_gcServer=1`) + DATAS (`DOTNET_GCDynamicAdaptationMode=1`):** по одной куче на ядро CPU для максимального throughput; **DATAS** (Dynamic Adaptation To Application Sizes, по умолчанию в .NET 9/10) динамически сжимает число активных куч на низкой нагрузке и расширяет на пике.
- **Критичная ловушка `DOTNET_GCHeapHardLimitPercent` в CoreCLR:**
  - В переменной окружения CoreCLR парсит значение как **шестнадцатеричное (HEX)**!
  - Строка `"75"` трактуется как `0x75 = 117%` и игнорируется → контейнер получает `OOMKilled (Exit 137)`!
  - Правильное значение для 75% от лимита памяти cgroups — **`0x4B`** (25% остаётся под JIT-код, стеки потоков, TLS/OpenSSL и нативные буферы). В Helm-чартах `Catalog` и `Identity` для этого написан хелпер `printf "0x%X" (int .Values.global.gcHeapHardLimitPercent)`.

---

## 8. Вопросы и мини-задачи для подготовки к собеседованию (.NET / C#)

1. **Память:** Где хранится `struct`, объявленный как поле внутри `class`? А локальный `struct` внутри `async`-метода, если он используется после `await`?
2. **Defensive Copy:** Зачем писать `readonly struct`, а не просто `struct` с `get`-свойствами?
3. **`async`/`await`:** Что происходит с потоком ThreadPool в момент `await httpClient.GetAsync(...)`? Почему `Task.Run` внутри ASP.NET Core контроллера для I/O — антипаттерн?
4. **Синхронизация:** Почему нельзя использовать `await` внутри блока `lock (obj)`? Чем его заменить (`SemaphoreSlim`) и как реализовать Double-Checked Locking?
5. **Кэш и видимость памяти:** Зачем в `JwksAccessTokenVerifier` поле `snapshot` помечено `volatile`? Поможет ли `volatile` для `counter++`? *(Нет! Для инкремента нужен `Interlocked.Increment`.)*
6. **Делегаты:** Чем `static x => ...` отличается от обычной лямбды `x => ...`? Когда возникает closure allocation?
7. **`Span<T>`:** Почему `ReadOnlySpan<char>` нельзя сохранить в поле класса и нельзя использовать через `await`?
8. **HTTP:** Объясните разницу между Socket Exhaustion и DNS Starvation в `HttpClient` и роль `SocketsHttpHandler.PooledConnectionLifetime`.
9. **Source Generators:** Почему `[LoggerMessage]` быстрее обычного `logger.LogInformation("User {Id}", id)`?
10. **GC в Docker/K8s:** Почему `DOTNET_GCHeapHardLimitPercent=75` не сработает, а нужно `0x4B`, и зачем оставлять 25% запаса от `memory.limits`?
11. **Вариантность:** Почему `IReadOnlyList<Dog>` можно присвоить переменной `IReadOnlyList<Animal>`, а `List<Dog>` — нельзя `List<Animal>`?
12. **Арифметика:** Что вернёт `long.MaxValue + 1` в C# без `checked` и с `checked`?
