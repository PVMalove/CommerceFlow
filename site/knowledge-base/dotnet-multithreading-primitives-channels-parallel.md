# Многопоточность в .NET: Memory Model, `Interlocked`, `ConcurrentDictionary`, `Channels` и `Parallel`

Конспект уровня **Middle и Senior** по многопоточному программированию на C#. Разбираем, почему гонка данных возникает даже на одном `int`, что гарантируют `volatile` и `Interlocked` CAS, какие ловушки прячет `ConcurrentDictionary` (потокобезопасный словарь, защищающий бакеты от порчи при конкурентных записях, где фабрика `GetOrAdd` без `Lazy` всё равно может вызваться дважды), когда выбирать `Parallel.ForEachAsync` и как строить конвейеры с Backpressure на `System.Threading.Channels`.

## 1. Memory Model, переупорядочивание инструкций и `volatile`

Обычный флаг `bool _stop` между двумя потоками может зависнуть навсегда по двум причинам:

1. **JIT-компилятор** в Release-сборке может вынести чтение `_stop` из цикла `while (!_stop) {}` в регистр CPU и превратить цикл в бесконечный (`if (!_stop) while (true) {}`).
2. **Процессор** (CPU Store Buffer и Out-of-Order Execution) может переупорядочить операции чтения и записи относительно других ядер. Особенно сильно это проявляется на ARM64, где модель памяти слабее, чем на x86-64.

Модификатор `volatile` запрещает кэшировать поле в регистре и добавляет барьеры памяти: **Acquire-семантику** на чтение (операции ниже не поднимутся выше) и **Release-семантику** на запись (операции выше не опустятся ниже).

При этом `volatile` **не делает составные операции атомарными**. Инкремент `_count++` для `volatile int` состоит из трёх шагов (чтение, сложение, запись), поэтому два потока потеряют часть обновлений. Для атомарных счётчиков нужен `Interlocked`.

## 2. `Interlocked`, CAS (Compare-And-Swap) и Lock-Free

```csharp
// Атомарное обновление максимума без lock через цикл Compare-And-Swap (CAS).
public static void UpdateMax(ref long currentMax, long candidate)
{
    long initial, computed;
    do
    {
        // Читаем актуальное значение с Acquire-барьером, чтобы не видеть устаревший кэш регистра.
        initial = Volatile.Read(ref currentMax);
        // Если текущий максимум уже не меньше кандидата, менять значение не нужно.
        if (candidate <= initial) return;
        computed = candidate;
    }
    // Атомарно записываем computed только если currentMax всё ещё равен initial.
    // Если другой поток успел обновить поле, CompareExchange вернёт новое значение и цикл повторится.
    while (Interlocked.CompareExchange(ref currentMax, computed, initial) != initial);
}
```

Метод `Interlocked.CompareExchange(ref loc, newVal, comparand)` опирается на атомарную инструкцию процессора (`LOCK CMPXCHG` на x86 или `LDXR+STXR` на ARM). Если `loc` равен `comparand`, процессор записывает `newVal`. Иначе метод возвращает актуальное значение, и цикл повторяет попытку.

- Lock-Free уместен в узких примитивах: счётчиках метрик, скользящих окнах Retry Budget (`BffRetryBudget` из Google SRE Book ограничивает долю повторов от общего потока против Retry Storm), переходах состояний Circuit Breaker (`Closed`, `Open`, `HalfOpen`) и генерации sequence ID.
- Lock-Free вреден в сложной бизнес-логике с несколькими инвариантами. Баги ABA и переупорядочивания памяти отлаживаются неделями, поэтому там надёжнее взять `Lock` (.NET 9), `SemaphoreSlim` (облегчённый управляемый семафор внутри одного процесса с поддержкой `WaitAsync`) или `Channel`.

## 3. `ConcurrentDictionary` и его главная ловушка

| Операция | Потокобезопасна? | Важный нюанс на собеседовании |
| --- | --- | --- |
| `TryGetValue` | Да (lock-free на чтение) | Чтение в `ConcurrentDictionary` обходится без блокировок и работает очень быстро. |
| `GetOrAdd(key, factory)` | Запись в таблицу да, **вызов `factory` нет** | Два потока с одним новым ключом могут одновременно запустить `factory` (например, дважды сходить в БД или Keycloak), хотя в словарь попадёт только один результат. |
| `Count` / `Keys` / `ToArray()` | Да, но **дорогие** | Берут блокировку **всех** бакетов словаря одновременно и останавливают всех писателей. |

Чтобы убрать двойной вызов `factory` (паттерн Single-Flight), кладите в словарь `Lazy<Task<T>>` с режимом `LazyThreadSafetyMode.ExecutionAndPublication`. При исключении обязательно удаляйте упавшую запись из словаря, иначе `Faulted Task` останется в кэше навсегда.

## 4. `System.Threading.Channels` (Producer-Consumer с Backpressure) и `Parallel`

```csharp
// Создаём ограниченный (Bounded) канал на 1000 элементов,
// чтобы при всплеске событий очередь не росла бесконечно до OOM.
var channel = Channel.CreateBounded<AuditEvent>(new BoundedChannelOptions(capacity: 1000)
{
    // Wait тормозит производителя при заполнении буфера (Backpressure).
    // Для некритичной телеметрии вместо Wait можно выбрать DropOldest.
    FullMode = BoundedChannelFullMode.Wait,
    // Указываем false, если в канал пишут или читают несколько потоков одновременно.
    // Установка true при одном читателе/писателе включает внутренние оптимизации канала.
    SingleReader = false,
    SingleWriter = false
});

// Потребитель читает события асинхронно через await foreach без блокировки потоков ThreadPool.
await foreach (var evt in channel.Reader.ReadAllAsync(ct))
{
    await WriteBatchAsync(evt, ct);
}
```

- Выбирайте `Channel<T>` вместо `BlockingCollection<T>`. `BlockingCollection` блокирует поток ThreadPool во время ожидания и вызывает ThreadPool Starvation. `Channel<T>` полностью асинхронный, работает на `ValueTask` (задача-структура, которую нельзя `await` дважды, но она экономит аллокации на быстром синхронном пути), почти не аллоцирует память и поддерживает стратегии переполнения (`Wait`, `DropWrite`, `DropOldest`).
- Разделяйте `Parallel.ForEach` и `Parallel.ForEachAsync` (.NET 6+):
  - `Parallel.ForEach` подходит только для синхронных **CPU-bound** вычислений и распределяет работу по ядрам через `Partitioner`. Никогда не передавайте туда `async`-лямбду: компилятор превратит её в `async void` и потеряет исключения.
  - `Parallel.ForEachAsync` предназначен для параллельных **I/O-bound** задач. Всегда задавайте `MaxDegreeOfParallelism`, чтобы не уронить БД или внешний API шквалом из 500 одновременных запросов.

> **Главная ошибка:** создавать неограниченный `Channel.CreateUnbounded<T>()`, передавать `async`-лямбду в `Parallel.ForEach` или вызывать `Parallel.ForEachAsync` без `MaxDegreeOfParallelism`. При медленном потребителе неограниченный канал съест всю память до OOMKill (137), `async`-лямбда в `Parallel.ForEach` станет `async void` и уронит процесс неперехваченным исключением, а неограниченный I/O-параллелизм мгновенно исчерпает пул соединений БД. Всегда ограничивайте ёмкость канала и степень параллелизма.

## 5. Как это выглядит в БД (пример строк)

Таблица `outbox_messages` в PostgreSQL показывает многопоточную обработку несколькими воркерами через `lease_id` и `leased_until` (верхняя граница срока временной аренды пачки) без гонок благодаря `SKIP LOCKED`:

| message_id | event_type | status | lease_id | leased_until | attempt_count |
| --- | --- | --- | --- | --- | --- |
| `msg-801` | `OrderConfirmed` | `Processing` | `worker-pod-1#a4f` | `2026-04-02 10:25:30Z` | `1` |
| `msg-802` | `OrderConfirmed` | `Processing` | `worker-pod-2#b9c` | `2026-04-02 10:25:30Z` | `1` |
| `msg-803` | `InventoryReserved` | `Pending` | `NULL` | `NULL` | `0` |

## 6. Код в проекте ProductsFlow

- [`backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Search/SearchSingleFlightCoordinator.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Search/SearchSingleFlightCoordinator.cs): координатор Single-Flight, схлопывающий десятки одновременных одинаковых поисковых запросов в один вызов.
- [`backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Resilience/BffRetryBudget.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Resilience/BffRetryBudget.cs): потокобезопасный расчёт бюджета ретраев в конкурентной среде.
- [`backend/libs/ProductsFlow.Kernel.Platform/Resilience/ProductsFlowCircuitBreaker.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Kernel.Platform/Resilience/ProductsFlowCircuitBreaker.cs): конкурентный конечный автомат Circuit Breaker (`Closed`, `Open`, `HalfOpen`).
- [`backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Http/BffConcurrencyLimiter.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Http/BffConcurrencyLimiter.cs): ограничение параллельных запросов (Bulkhead) без блокировки потоков ThreadPool.

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. Memory Model и `volatile` (~1 мин).**
> «Многопоточность в .NET часто ломается из-за непонимания Memory Model. Даже простой булевый флаг остановки между двумя потоками без синхронизации может зависнуть в Release-сборке: JIT вынесет его чтение в регистр CPU, а процессор переупорядочит записи в буферах кэша. Ключевое слово `volatile` решает проблему видимости и ставит Acquire/Release барьеры, но не даёт атомарности для составных операций вроде `count++`. Для атомарных счётчиков, флагов и переходов состояний я использую `Interlocked` (`Increment`, `Exchange` и `CompareExchange` в CAS-цикле)».
>
> **2. Ловушки `ConcurrentDictionary` и Single-Flight (~1 мин).**
> «В стандартных потокобезопасных коллекциях чаще всего спотыкаются о `ConcurrentDictionary.GetOrAdd(key, factory)`. Чтение в словаре lock-free и очень быстрое, но фабрика значения вызывается вне блокировки. На холодном кэше два потока с одним ключом запустят тяжёлый поход в БД или Keycloak одновременно. В ProductsFlow мы закрываем это паттерном Single-Flight (например, в `SearchSingleFlightCoordinator.cs` и при обмене токенов в `KeycloakIdentityTokenExchange.cs`): кладём в словарь общую `Task` или `Lazy<Task>` и обязательно удаляем запись при исключении, чтобы не закэшировать упавшую задачу. Ещё одно правило: не вызывать `.Count` у `ConcurrentDictionary` на горячем пути, потому что он блокирует все бакеты сразу».
>
> **3. Асинхронные очереди `System.Threading.Channels` (~1 мин).**
> «Для сценариев Producer-Consumer (буферизация логов, аудит, фоновые батчи) в современном .NET я использую `System.Threading.Channels` вместо `BlockingCollection`. `Channel` полностью асинхронный, работает на `ValueTask` с минимальными аллокациями и не блокирует потоки `ThreadPool`. При этом я всегда создаю ограниченный канал через `CreateBounded`, а не `CreateUnbounded`: при медленном потребителе неограниченная очередь молча вырастет до OOMKill (137). Политика `BoundedChannelFullMode.Wait` даёт честный backpressure, а `DropOldest` подходит для некритичной телеметрии».
>
> **4. `Parallel.ForEachAsync` против `Parallel.ForEach` (~1 мин).**
> «Я чётко разделяю CPU-bound и I/O-bound параллелизм. Для чисто вычислительных задач (сжатие, криптография, расчёт графиков) подходит `Parallel.ForEach`, который делит данные между ядрами. Для параллельных сетевых или БД-запросов я беру `Parallel.ForEachAsync` либо Bulkhead на `SemaphoreSlim` (как в `BffConcurrencyLimiter.cs`) с жёстким `MaxDegreeOfParallelism`. Без этого лимита код легко исчерпает пул соединений PostgreSQL или получит `429` от внешнего сервиса».
>
> **5. Выбор примитива синхронизации (~1 мин).**
> «Мой чеклист выбора примитива короткий. Внутри короткой синхронной критической секции беру новый `System.Threading.Lock` (.NET 9). Если внутри секции нужен `await`, использую `SemaphoreSlim(1, 1)` с таймаутом и `CancellationToken` (токен отмены, разделённый на `Source` для команды отмены и `Token` только для прослушивания сигнала). Для простых счётчиков и переходов состояния (как в `BffRetryBudget` и `ProductsFlowCircuitBreaker`, который при серии ошибок размыкает вызовы к упавшему сервису в `Open` ради fail-fast) применяю `Interlocked`, а для обмена данными между потоками ставлю ограниченный `Channel<T>`».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `Interlocked.CompareExchange` | «Что такое ABA-проблема в lock-free структурах?» | Поток 1 прочитал `A` и уснул. Поток 2 поменял значение `A` на `B`, а потом вернул `A`. Поток 1 проснулся, увидел `A` и решил, что ничего не менялось. В lock-free стеках и узлах это лечат версионированным счётчиком. |
| `SemaphoreSlim` vs `lock` | «Почему нельзя делать `await` внутри `lock`?» | `Monitor` и `Lock` привязаны к конкретному `ManagedThreadId` потока, а после `await` продолжение может выполниться на другом потоке ThreadPool, что дало бы `SynchronizationLockException`. Компилятор запрещает это статически. Подробнее см. `dotnet-concurrency-starvation-lock-valuetask.md`. |
| `Bounded Channel` | «Как корректно завершить `Channel` при Graceful Shutdown?» | Производитель вызывает `channel.Writer.Complete()`, а воркер дочитывает оставшиеся элементы в цикле `await foreach` поверх `channel.Reader.ReadAllAsync(ct)` и спокойно завершается. |
| `False Sharing` | «Слышал про False Sharing в многопоточном коде на C#?» | Два независимых поля, которые меняют разные ядра, попадают в одну 64-байтную кэш-линию CPU и вызывают постоянный пинг-понг кэша (MESI). На сверхгорячих счётчиках это лечат паддингом через `[StructLayout(LayoutKind.Explicit)]` на 64 байта. |
| `Task.Run` в ASP.NET Core | «Когда `Task.Run` внутри контроллера вреден, а когда оправдан?» | Для I/O-операций он вреден, потому что просто перекидывает работу на другой поток того же ThreadPool и тратит время на переключение контекста. Оправдан редко, только для тяжёлой CPU-задачи с контролем параллелизма, но лучше вынести её в фонового воркера. |
