# Многопоточность в .NET: Memory Model, `Interlocked`, `ConcurrentDictionary`, `Channels` и `Parallel`

Конспект уровня **Middle → Senior** по многопоточному программированию на C#: почему гонка данных возникает даже на одном `int`, что гарантирует `volatile` и `Interlocked` CAS, скрытые ловушки `ConcurrentDictionary` (потокобезопасный словарь — защищает от порчи бакетов при конкурентных записях (но фабрика GetOrAdd может вызваться дважды без Lazy!)), когда выбирать `Parallel.ForEachAsync` и как строить конвейеры с Backpressure на `System.Threading.Channels`.

## 1. Memory Model, переупорядочивание инструкций и `volatile`

- **Почему простой `bool _stop;` в двух потоках может зависнуть навсегда:**
  1. **JIT-компилятор** в Release-сборке может вынести чтение `_stop` из цикла `while (!_stop) {}` в регистр CPU (`if (!_stop) while (true) {}`).
  2. **Процессор (CPU Store Buffer / Out-of-Order Execution)** может переупорядочить операции чтения и записи относительно других ядер (особенно на ARM64, где модель памяти слабее x86-64).
- **Что делает `volatile`:** запрещает кэшировать поле в регистре и добавляет барьеры памяти (**Acquire-семантика** на чтение — операции после не уедут вверх; **Release-семантика** на запись — операции до не уедут вниз).
- **Чего `volatile` НЕ делает:** он **не делает составные операции атомарными**! `volatile int _count; _count++;` — это 3 операции (Read → Add → Write), и два потока потеряют инкременты. Для атомарных счётчиков нужен `Interlocked`.

## 2. `Interlocked`, CAS (Compare-And-Swap) и Lock-Free

```csharp
// Атомарный потокобезопасный апдейт максимума без lock (CAS-цикл)
public static void UpdateMax(ref long currentMax, long candidate)
{
    long initial, computed;
    do
    {
        initial = Volatile.Read(ref currentMax);
        if (candidate <= initial) return;
        computed = candidate;
    }
    while (Interlocked.CompareExchange(ref currentMax, computed, initial) != initial);
}
```

- **Как работает `Interlocked.CompareExchange(ref loc, newVal, comparand)`:** на уровне CPU выполняется атомарная инструкция (`LOCK CMPXCHG` на x86 / `LDXR+STXR` на ARM). Если `loc == comparand`, записывается `newVal`, иначе возвращается актуальное значение, и цикл повторяется.
- **Где уместен Lock-Free:** счётчики метрик, скользящие окна Retry Budget (`BffRetryBudget` (бюджет ретраев — слово Budget (из Google SRE Book) означает ограничение доли повторов от общего потока против Retry Storm)), переходы состояний Circuit Breaker (`Closed → Open → HalfOpen`), генерация sequence ID.
- **Где НЕ нужен Lock-Free:** сложная бизнес-логика с несколькими инвариантами (ошибки ABA и memory ordering отлаживаются неделями — там проще и надёжнее `Lock` (.NET 9) / `SemaphoreSlim` (облегчённый семафор — суффикс Slim в .NET означает быструю управляемую реализацию внутри одного процесса с поддержкой WaitAsync) / `Channel`).

## 3. `ConcurrentDictionary` и его главная ловушка

| Операция | Потокобезопасна? | Важный нюанс на собеседовании |
| --- | --- | --- |
| `TryGetValue` | Да (lock-free на чтение!) | Чтение в `ConcurrentDictionary` не берёт блокировок — очень быстрое. |
| `GetOrAdd(key, factory)` | Запись в таблицу — да; **вызов `factory` — НЕТ!** | Два потока с одним новым ключом могут **оба** запустить `factory` (например, два раза сходить в БД/Keycloak), хотя в словарь попадёт только один результат! |
| `Count` / `Keys` / `ToArray()` | Да, но **дорогие** | Берут блокировку **всех** бакетов словаря одновременно (stop-the-world для писателей)! |

- **Как исправить двойной вызов `factory` (Single-Flight):** кладите в словарь `Lazy<Task<T>>` с `LazyThreadSafetyMode.ExecutionAndPublication` (или удаляйте упавшую `Task` из словаря при ошибке, чтобы не закэшировать навсегда `Faulted Task`!).

## 4. `System.Threading.Channels` (Producer-Consumer с Backpressure) и `Parallel`

```csharp
// Bounded Channel ограничивает очередь в памяти — защищает от OOM при всплеске событий
var channel = Channel.CreateBounded<AuditEvent>(new BoundedChannelOptions(capacity: 1000)
{
    FullMode = BoundedChannelFullMode.Wait, // Backpressure (или DropOldest для телеметрии)
    SingleReader = false,
    SingleWriter = false
});

// Consumer: await foreach без блокировки потоков ThreadPool
await foreach (var evt in channel.Reader.ReadAllAsync(ct))
{
    await WriteBatchAsync(evt, ct);
}
```

- **Почему `Channel<T>`, а не `BlockingCollection<T>`:** `BlockingCollection` **блокирует поток ThreadPool** при ожидании (вызывает ThreadPool Starvation), а `Channel<T>` полностью асинхронный (`ValueTask` (задача-структура — приставка Value предупреждает, что это struct (нельзя await'ить дважды!), экономящий аллокацию при быстром синхронном пути)-based), почти без аллокаций и с гибкими стратегиями переполнения (`Wait`, `DropWrite`, `DropOldest`).
- **`Parallel.ForEach` vs `Parallel.ForEachAsync` (.NET 6+):**
  - `Parallel.ForEach` — только для **CPU-bound** синхронных вычислений (разбивает работу по ядрам через `Partitioner`). Никогда не передавайте туда `async` лямбду (получится `async void`!).
  - `Parallel.ForEachAsync` — для **I/O-bound** параллельных задач с обязательным ограничением степени параллелизма `MaxDegreeOfParallelism`, чтобы не положить БД или внешний API шквалом из 500 одновременных запросов.

## 5. Как это выглядит в БД (пример строк)

Таблица `outbox_messages` (PostgreSQL — многопоточная обработка несколькими воркерами с `lease_id` (идентификатор/срок временной аренды — суффикс _until чётко задаёт верхнюю границу времени владения пачкой) без гонок благодаря `SKIP LOCKED`):

| message_id | event_type | status | lease_id | leased_until | attempt_count |
| --- | --- | --- | --- | --- | --- |
| `msg-801` | `OrderConfirmed` | `Processing` | `worker-pod-1#a4f` | `2026-04-02 10:25:30Z` | `1` |
| `msg-802` | `OrderConfirmed` | `Processing` | `worker-pod-2#b9c` | `2026-04-02 10:25:30Z` | `1` |
| `msg-803` | `InventoryReserved` | `Pending` | `NULL` | `NULL` | `0` |

## 6. Код в проекте ProductsFlow

- [`backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Search/SearchSingleFlightCoordinator.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Search/SearchSingleFlightCoordinator.cs) — координатор Single-Flight: схлопывает десятки одновременных одинаковых поисковых запросов в один вызов.
- [`backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Resilience/BffRetryBudget.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Resilience/BffRetryBudget.cs) — потокобезопасный расчёт бюджета ретраев в конкурентной среде.
- [`backend/libs/ProductsFlow.Kernel.Platform/Resilience/ProductsFlowCircuitBreaker.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Kernel.Platform/Resilience/ProductsFlowCircuitBreaker.cs) — конкурентный конечный автомат Circuit Breaker (`Closed` / `Open` / `HalfOpen`).
- [`backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Http/BffConcurrencyLimiter.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Http/BffConcurrencyLimiter.cs) — ограничение параллельных запросов (Bulkhead) без блокировки потоков ThreadPool.

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. Memory Model и `volatile` (~1 мин).**
> «Многопоточность в .NET часто ломается не из-за сложных алгоритмов, а из-за непонимания Memory Model. Даже простой булевый флаг остановки между двумя потоками без синхронизации может зависнуть в Release-сборке: JIT вынесет его чтение в регистр CPU, а процессор переупорядочит записи в буферах кэша. Ключевое слово `volatile` решает проблему видимости и задаёт Acquire/Release барьеры, но не даёт атомарности для составных операций вроде `count++`. Для атомарных счётчиков, флагов и переходов состояний я использую `Interlocked` (`Increment`, `Exchange`, `CompareExchange` — CAS-цикл)».
>
> **2. Ловушки `ConcurrentDictionary` и Single-Flight (~1 мин).**
> «Из стандартных потокобезопасных коллекций чаще всего спотыкаются о `ConcurrentDictionary.GetOrAdd(key, factory)`. Чтение в нём lock-free и очень быстрое, но фабрика значения вызывается вне блокировки — значит при холодном кэше два потока с одним ключом запустят тяжёлый поход в БД или Keycloak одновременно. В ProductsFlow для таких мест мы используем паттерн Single-Flight (например, `SearchSingleFlightCoordinator.cs` и обмен токенов в `KeycloakIdentityTokenExchange.cs`): складываем в словарь общую `Task`/`Lazy<Task>` и обязательно чистим запись при исключении, чтобы не закэшировать упавшую задачу. Ещё одна мелочь — не дёргать `.Count` у `ConcurrentDictionary` на горячем пути, потому что он лочит все бакеты».
>
> **3. Асинхронные очереди `System.Threading.Channels` (~1 мин).**
> «Для сценариев Producer-Consumer (буферизация логов, аудит, фоновые батчи) в современном .NET я использую `System.Threading.Channels`, а не устаревший `BlockingCollection`. `Channel` полностью асинхронный, работает на `ValueTask` с минимальными аллокациями и не блокирует потоки `ThreadPool`. И критически важно использовать `CreateBounded` с разумной ёмкостью, а не `CreateUnbounded` — иначе при медленном потребителе очередь молча вырастет до OOMKill (137). Политика `BoundedChannelFullMode.Wait` даёт честный backpressure, а `DropOldest` подходит для некритичной телеметрии».
>
> **4. `Parallel.ForEachAsync` против `Parallel.ForEach` (~1 мин).**
> «Чётко разделяю CPU-bound и I/O-bound параллелизм. Для чисто вычислительных задач (сжатие, криптография, расчёт графиков) подходит `Parallel.ForEach`, который делит данные между ядрами. Но для параллельных сетевых или БД-запросов использую `Parallel.ForEachAsync` (или `SemaphoreSlim` Bulkhead, как в `BffConcurrencyLimiter.cs`) с жёстким `MaxDegreeOfParallelism`: без ограничения можно мгновенно исчерпать пул соединений PostgreSQL или получить `429` от внешнего сервиса».
>
> **5. Выбор примитива синхронизации (~1 мин).**
> «Мой чеклист выбора прост: внутри короткой синхронной критической секции — новый `System.Threading.Lock` (.NET 9), если внутри секции нужен `await` — `SemaphoreSlim(1, 1)` с таймаутом и `CancellationToken` (токен отмены — разделение на Source (кто командует отменой) и Token (кто только слушает сигнал) защищает вызывающий код), для простых счётчиков и переходов состояния (как в `BffRetryBudget` и `ProductsFlowCircuitBreaker` (автоматический предохранитель — при серии ошибок размыкает вызовы к упавшему сервису (Open → fail-fast), спасая потоки)) — `Interlocked`, а для обмена данными между потоками — ограниченный `Channel<T>`».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `Interlocked.CompareExchange` | «Что такое ABA-проблема в lock-free структурах?» | Поток 1 прочитал `A`, уснул; Поток 2 поменял `A → B → A`; Поток 1 проснулся, увидел `A` и решил, что ничего не менялось (опасно в lock-free стеках/узлах, лечится версионированным счётчиком). |
| `SemaphoreSlim` vs `lock` | «Почему нельзя делать `await` внутри `lock`?» | `Monitor`/`Lock` привязаны к конкретному `ManagedThreadId` потока, а после `await` продолжение выполнится на другом потоке ThreadPool → `SynchronizationLockException` (компилятор запрещает это статически). Подробнее → `dotnet-concurrency-starvation-lock-valuetask.md`. |
| `Bounded Channel` | «Как корректно завершить `Channel` при Graceful Shutdown?» | Производитель вызывает `channel.Writer.Complete()`, а воркер дочитывает оставшиеся элементы в `await foreach (var x in channel.Reader.ReadAllAsync(ct))` и чисто завершается. |
| `False Sharing` | «Слышал про False Sharing в многопоточном коде на C#?» | Два независимых поля, модифицируемых разными ядрами, лежат в одной 64-байтной кэш-линии CPU → постоянный пинг-понг кэша (MESI). Лечится паддингом (`[StructLayout(LayoutKind.Explicit)]` на 64 байта) на сверхгорячих счётчиках. |
| `Task.Run` в ASP.NET Core | «Когда `Task.Run` внутри контроллера вреден, а когда оправдан?» | Для I/O-операций вреден — просто перекидывает работу на другой поток того же ThreadPool, тратя переключение контекста. Оправдан редко — только для тяжёлой CPU-задачи с контролем степени параллелизма (или лучше вынести в фонового воркера). |
