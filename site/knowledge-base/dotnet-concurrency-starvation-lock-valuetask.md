# Многопоточность в .NET: ThreadPool Starvation, `lock` vs `SemaphoreSlim` и `Task` vs `ValueTask`

Конспект по многопоточности и асинхронности в C# и .NET: голодание пула потоков (Sync-over-Async), дедлоки, диагностика дампов, запрет `await` внутри `lock`, асинхронные критические секции на `SemaphoreSlim` (облегчённый семафор: суффикс `Slim` в .NET означает быструю управляемую реализацию внутри одного процесса с поддержкой `WaitAsync`), неблокирующий I/O (IOCP и epoll) и выбор между `Task` и `ValueTask` (задача-структура: приставка `Value` предупреждает, что это `struct`, который нельзя `await`-ить дважды, но который экономит аллокацию на быстром синхронном пути).

## 1. ThreadPool Starvation и Sync-over-Async

**ThreadPool Starvation (голодание пула потоков)** возникает, когда рабочие потоки пула заблокированы синхронным ожиданием (`.Result`, `.Wait()`, `.GetAwaiter().GetResult()` или долгими блокировками). Продолжения асинхронных операций и новые входящие запросы скапливаются в очереди и не получают поток. Задержки растут до таймаутов, хотя загрузка CPU остаётся низкой.

### Механика пула потоков и Hill Climbing

В .NET ThreadPool держит глобальную FIFO-очередь (сюда приходят входящие запросы Kestrel) и локальные work-stealing очереди для каждого рабочего потока. По умолчанию минимальный размер пула равен числу логических ядер.

Когда свободные потоки заканчиваются, алгоритм **Hill Climbing** добавляет новые потоки очень медленно, примерно по **1-2 потока каждые 500 мс**. Если синхронный код заблокировал 50 потоков, на добор 50 новых уйдёт 25-50 секунд. За это время сервис успеет полностью захлебнуться.

### Пошаговый сценарий Sync-over-Async

```csharp
// Антипаттерн: синхронная блокировка рабочего потока пула поверх async-метода.
public IActionResult GetData()
{
    // Поток пула засыпает на .Result и ждёт завершения задачи,
    // хотя продолжению этой же задачи нужен свободный поток из того же пула.
    var data = _service.GetDataAsync().Result; // или .GetAwaiter().GetResult()
    return Ok(data);
}
```

1. HTTP-запрос занимает рабочий Поток #1 и запускает асинхронный I/O (`GetDataAsync()`).
2. Поток #1 блокируется на `.Result`.
3. Операция I/O завершается в ядре ОС (IOCP или epoll), и рантайм ставит продолжение (`continuation`) в очередь ThreadPool.
4. Чтобы разблокировать Поток #1, продолжению нужен свободный поток, но под нагрузкой все потоки пула уже стоят на `.Result`. Круг замыкается.

### Классический Deadlock vs пулы ресурсов

В старом .NET Framework и UI-приложениях однопоточный `SynchronizationContext` (контекст синхронизации, возвращающий продолжение в исходный поток) давал мгновенный deadlock даже на одном запросе. Вызов `.Result` удерживал контекст, а продолжение пыталось вернуться в него же. В ASP.NET Core `SynchronizationContext == null`, поэтому единичный запрос проходит, а сервис падает под нагрузкой из-за Starvation.

Похожий сбой случается на `SemaphoreSlim` или Bulkhead. Если код внутри захваченного семафора вызывает синхронное ожидание или повторно захватывает тот же семафор, слоты заканчиваются и сервис останавливается.

### Кейс из лизинговой ERP и диагностика

В адаптере совместимости legacy вызывался `.GetAwaiter().GetResult()`. Когда API поставщика замедлился до 10-15 секунд, личный кабинет перестал открывать даже главную страницу. Команда перевела цепочку на сквозной `async`/`await` с пробросом `CancellationToken` (токен отмены: разделение на `Source`, который командует отменой, и `Token`, который только слушает сигнал, защищает вызывающий код) и изолировала поставщика через Bulkhead, Circuit Breaker и 5% Retry Budget.

Признаки Starvation в продакшене:

- Загрузка CPU остаётся низкой или средней (потоки спят на блокировках), а потребление RAM стабильно.
- В `dotnet-counters` растёт `ThreadPool Queue Length`, а `ThreadPool Thread Count` медленно ползёт вверх на 1-2 потока в секунду.
- В дампе процесса (`dotnet-dump collect` и `dotnet-dump analyze`) команды `clrthreads` и `dumpasync -stacks` показывают десятки потоков, застрявших на `Task.Wait()` или `GetResult()`.
- `ThreadPool.SetMinThreads(200, 200)` сглаживает холодный всплеск, но не устраняет блокирующий код.

## 2. Почему нельзя `await` внутри `lock` и как использовать `SemaphoreSlim`

Конструкция `lock` разворачивается в `Monitor.Enter` и `Monitor.Exit` и жёстко привязана к потоку ОС (**Thread Affinity**). Освободить монитор обязан ровно тот же поток, который его захватил. После `await` выполнение часто продолжается на другом потоке пула, что нарушило бы инвариант владения и вызвало бы `SynchronizationLockException`. Поэтому компилятор C# запрещает `await` внутри `lock` ошибкой **`CS1996`**.

```csharp
// Конструкция lock (_syncObj) разворачивается компилятором в этот блок:
bool lockTaken = false;
try
{
    // Записывает ManagedThreadId текущего потока в SyncBlock объекта.
    Monitor.Enter(_syncObj, ref lockTaken);

    // Критическая секция.
}
finally
{
    // Освободить монитор обязан строго тот же поток ОС, который вызвал Enter.
    if (lockTaken)
    {
        Monitor.Exit(_syncObj);
    }
}
```

### Асинхронная критическая секция на `SemaphoreSlim(1, 1)`

У `SemaphoreSlim` нет привязки к потоку ОС. Счётчик слотов меняется через `Interlocked`, вызов `WaitAsync(ct)` не блокирует поток пула, а `Release()` в `finally` безопасно выполняет любой поток.

```csharp
public class SafeAsyncCache
{
    // Счётчик (1, 1) даёт эксклюзивный асинхронный доступ вместо lock.
    private readonly SemaphoreSlim _semaphore = new SemaphoreSlim(initialCount: 1, maxCount: 1);
    private readonly Dictionary<string, string> _cache = new();

    public async Task<string> GetOrCreateAsync(string key, CancellationToken ct)
    {
        // Обязательно ждём семафор ДО блока try: если ct отменён, мы не захватили слот
        // и не вызовем лишний Release() в finally.
        await _semaphore.WaitAsync(ct);
        try
        {
            // Повторная проверка кэша внутри критической секции (double-check)
            // защищает от лишнего похода в БД, если предыдущий поток уже заполнил ключ.
            if (_cache.TryGetValue(key, out var value))
            {
                return value;
            }

            // Асинхронный I/O безопасно выполняется внутри семафора без Thread Affinity.
            value = await FetchFromDbAsync(key, ct);
            _cache[key] = value;
            return value;
        }
        finally
        {
            // Слот освобождает тот поток, на котором завершилось продолжение после await.
            _semaphore.Release();
        }
    }
}
```

> **Главная ошибка:** ставить `await _semaphore.WaitAsync(ct)` внутрь блока `try` или вызывать сетевой I/O под семафором без таймаута. При отмене `ct` управление попадёт в `finally`, и лишний `Release()` выбросит `SemaphoreFullException` или сломает эксклюзивность секции. Вложенный повторный вход в тот же `SemaphoreSlim(1, 1)` даст мгновенный самодедлок, потому что семафор не реентерабелен.

### Подводные камни `SemaphoreSlim`

- Семафор не реентерабелен (Non-Reentrant). В отличие от `lock`, повторный захват того же `SemaphoreSlim(1, 1)` из вложенного метода приводит к самодедлоку.
- Вызов `WaitAsync` (асинхронное ожидание семафора с `CancellationToken`: в отличие от синхронного `.Wait()`, не блокирует поток) должен стоять строго до `try`. Иначе при `OperationCanceledException` блок `finally` вызовет лишний `Release()`.
- Глобальный семафор поверх сетевого вызова без таймаута остановит все ожидающие запросы при деградации внешней зависимости.

## 3. Неблокирующий I/O, контексты и ловушки `async`/`await`

### «Если поток ушёл в пул, кто ждёт ответа от БД?»

Ни один поток приложения не ждёт ответа. Драйвер ОС запускает асинхронную операцию на уровне ядра (**IOCP** в Windows, **epoll** в Linux). Когда сетевая карта получает пакет, аппаратное прерывание будит ядро, событие попадает в очередь завершения, I/O-поток переводит `Task` в `RanToCompletion`, и свободный рабочий поток пула запускает `MoveNext()` продолжения.

### `ExecutionContext` vs `SynchronizationContext` и `ConfigureAwait(false)`

- **`ExecutionContext`** («рюкзак» логического потока, который CLR переносит через `await`) автоматически сохраняет `AsyncLocal<T>`, культуру и W3C `traceparent` (стандартный заголовок W3C для сквозного трейсинга: связывает HTTP, gRPC, SQL, RabbitMQ и Kafka в одно дерево в Tempo и Grafana) через все `await`.
- **`SynchronizationContext`** решает, на какой поток вернуть продолжение (UI-поток в WPF и WinForms, `HttpContext` в старом ASP.NET). В ASP.NET Core `SynchronizationContext == null`.
- **`ConfigureAwait(false)`** обязателен в библиотеках общего назначения для защиты UI-потребителей от дедлоков. В ASP.NET Core он не обязателен, но иногда используется на горячих путях ради небольшого снижения накладных расходов.

### Частые ошибки в асинхронном коде

- Метод `async void` допустим только в UI-обработчиках событий. Вызывающий код не может дождаться его завершения, а необработанное исключение нельзя поймать внешним `catch`, поэтому оно роняет весь процесс.
- Пропуск `async`/`await` (eliding вида `return _repo.GetAsync(id)`) экономит машину состояний, но **опасен при наличии `using` или `try-catch`**. Ресурс закроется через `Dispose()` до завершения задачи, а промежуточный метод пропадёт из stack trace.
- Обёртка `Task.Run` вокруг I/O впустую тратит поток пула на операцию, которая и так не занимает поток. Применяйте `Task.Run` только для CPU-bound вычислений.

## 4. `Task<T>` vs `ValueTask<T>`: когда оправдан и какие запреты

`Task<T>` это ссылочный тип (`class`), который выделяется в куче (за исключением кэшированных синглтонов вроде `Task.CompletedTask`, `bool` и малых `int`). `ValueTask<T>` это `readonly struct`, который хранит либо готовый синхронный результат `T`, либо ссылку на `Task<T>` или пулируемый `IValueTaskSource<T>`.

| Критерий | Когда выбирать `ValueTask<T>` | Когда оставлять `Task<T>` |
| --- | --- | --- |
| Характер пути | Высокая доля синхронных завершений (кэш 95%+, готовый буфер `PipeReader` или `Stream`). | Операция почти всегда асинхронна (SQL, HTTP, брокер). |
| Нагрузка | Высокий RPS (BFF, прокси, парсеры), где критична экономия Gen0 GC. | Обычный прикладной бизнес-код и публичные API общего назначения. |
| Возврат без результата | Методы без значения (`async Task`) уже переиспользуют `Task.CompletedTask`. | По умолчанию `Task` проще и безопаснее. |

### Критические запреты для `ValueTask<T>`

1. Нельзя делать `await` дважды. После первого `await` нижележащий `IValueTaskSource` может сразу вернуться в пул и обслуживать чужой запрос, поэтому повторный `await` даст `InvalidOperationException` или повреждение данных.
2. Нельзя вызывать `.Result` или `.GetAwaiter().GetResult()` до завершения (`!IsCompleted`).
3. Нельзя передавать `ValueTask<T>` напрямую в `Task.WhenAll` или `Task.WhenAny`. Сначала конвертируйте его через `.AsTask()` (с аллокацией `Task`), а исходный `ValueTask` больше не используйте.
4. Нельзя сохранять `ValueTask<T>` в поле класса для параллельного ожидания несколькими потребителями.

## 5. Как это выглядит в БД (пример строк)

Таблица `deal_scoring_requests` в PostgreSQL показывает журнал внешних запросов скоринга, где устраняли `.Result` и оборачивали вызов в `SemaphoreSlim` и Single-Flight:

| request_id | deal_no | counterparty_inn | score_value | status | latency_ms | created_at |
| --- | --- | --- | --- | --- | --- | --- |
| `sc-881` | LS-2026-0412 | `7707083893` | `84` | `Completed` | `185` | `2026-12-02 09:10Z` |
| `sc-882` | LS-2026-0413 | `7728168971` | `NULL` | `TimedOut` | `2 001` | `2026-12-02 09:11Z` |
| `sc-883` | LS-2026-0414 | `7810241502` | `91` | `CachedHit` | `1` | `2026-12-02 09:12Z` |

## 6. Код в проекте ProductsFlow

- [`backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Search/SearchSingleFlightCoordinator.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Search/SearchSingleFlightCoordinator.cs): неблокирующий Single-Flight без `lock` поверх `await` и без ThreadPool Starvation.
- [`backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Http/BffConcurrencyLimiter.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Http/BffConcurrencyLimiter.cs): асинхронное ограничение параллелизма через `ConcurrencyLimiter` и `ValueTask`.
- [`backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.IdentityClient/KeycloakIdentityTokenExchange.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.IdentityClient/KeycloakIdentityTokenExchange.cs): потокобезопасное асинхронное кэширование и обмен токенов с учётом `CancellationToken`.
- [`backend/libs/ProductsFlow.Observability/Middleware/RequestContextMiddleware.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Observability/Middleware/RequestContextMiddleware.cs): перенос корреляционного контекста через `ExecutionContext` и `AsyncLocal` сквозь `await`.

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. ThreadPool Starvation и почему `.Result` убивает сервис (~1 мин).**
> «Самая опасная ошибка в асинхронном ASP.NET Core называется Sync-over-Async: это вызовы `.Result`, `.Wait()` или `.GetAwaiter().GetResult()`. Рабочий поток из `ThreadPool` засыпает и простаивает в ожидании I/O. Когда сетевой ответ приходит из ядра ОС (IOCP в Windows или `epoll` в Linux), продолжению `Task` нужен свободный поток из того же пула, но все потоки заняты блокирующим ожиданием. Алгоритм Hill Climbing добавляет новые потоки очень медленно, по 1-2 потока в секунду. В итоге сервис зависает при CPU 10-15% и растущей `ThreadPool Queue Length`».
>
> **2. Кто ждёт I/O, если поток ушёл в пул (~1 мин).**
> «Если интервьюер спрашивает, кто ждёт ответа от PostgreSQL, точный ответ простой: **ни один поток .NET не ждёт**. Сетевой вызов регистрируется в ядре ОС (`epoll` или `IOCP`), а поток возвращается в пул обрабатывать другие HTTP-запросы. Когда сетевая карта получает пакет, аппаратное прерывание будит ядро, I/O-диспетчер завершает `Task`, и любой свободный рабочий поток пула выполняет следующий шаг `MoveNext()`».
>
> **3. Почему нельзя `await` внутри `lock` и как правильно брать `SemaphoreSlim` (~1 мин).**
> «Обычный `lock` и новый `System.Threading.Lock` в .NET 9 обладают **Thread Affinity**: снять блокировку обязан ровно тот же поток ОС, который её взял. После `await` продолжение часто оказывается на другом потоке пула, поэтому компилятор запрещает `await` внутри `lock` ошибкой `CS1996`. Для асинхронной критической секции я беру `SemaphoreSlim(1, 1)` и соблюдаю три правила. Во-первых, `await _sem.WaitAsync(ct)` всегда стоит **до `try`**, чтобы отмена `ct` не вызвала лишний `Release()` и `SemaphoreFullException` в `finally`. Во-вторых, я не вхожу в него повторно из вложенных методов, иначе случится самодедлок. В-третьих, я ставлю таймаут на сетевые вызовы внутри».
>
> **4. Контексты и ловушки `async void`, eliding и `Task.Run` (~1 мин).**
> «Я чётко разделяю два контекста. `ExecutionContext` автоматически переносит `AsyncLocal<T>` и `traceparent` через все `await`, и `ConfigureAwait(false)` его **не ломает**. `SynchronizationContext` отвечает за возврат в конкретный поток: в ASP.NET Core его нет, но в общих библиотеках `ConfigureAwait(false)` страхует UI-потребителей от дедлока. На ревью я также сразу ловлю три антипаттерна: `async void` (непойманное исключение роняет процесс), слепой eliding `return repo.GetAsync()` внутри `using` или `try-catch` (ресурс закроется раньше задачи) и `Task.Run` поверх асинхронного I/O».
>
> **5. `Task<T>` vs `ValueTask<T>` (~1 мин).**
> «В прикладном коде по умолчанию я возвращаю `Task<T>`, потому что он простой, безопасный и многоразовый. На **`ValueTask<T>`** я перехожу только после профилирования горячих путей с высокой долей синхронных завершений (95%+ кэш-хит, буферы `PipeReader`, `Channel`, `BffConcurrencyLimiter.cs`). При этом строго соблюдаю контракт: ровно один `await`, никакого `.Result` до завершения и явный `.AsTask()` перед `Task.WhenAll`».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `ThreadPool.SetMinThreads` | «Можно ли просто поднять `SetMinThreads(500, 500)` и забыть про Starvation?» | Это временный костыль. Он маскирует проблему ценой сотен лишних стеков потоков (по ~1 МБ каждый), переключений контекста и давления на GC. Чинить нужно причину: убрать sync-over-async и поставить Bulkhead. |
| `System.Threading.Lock` (.NET 9) | «Чем новый `Lock` в .NET 9 лучше `lock (new object())`?» | Это выделенный тип без накладных расходов `SyncBlock` у `object`, с более быстрым fast-path и удобным `using (_lock.EnterScope())`. Для `await` внутри он по-прежнему не подходит. |
| `SemaphoreSlim` vs `Single-Flight` | «Почему для кэша по ключу один глобальный `SemaphoreSlim(1, 1)` плох?» | Он выстраивает в очередь промахи по *разным* ключам. Правильнее использовать `ConcurrentDictionary` с ленивой задачей (Single-Flight, как `SearchSingleFlightCoordinator.cs`) или полосатый (striped) массив семафоров. |
| `TaskCreationOptions.RunContinuationsAsynchronously` | «Зачем передавать этот флаг в `TaskCompletionSource`?» | Без него `TrySetResult()` может синхронно выполнить тяжёлый код продолжения прямо на вызывающем потоке (например, на критичном I/O-потоке или внутри `lock`), что создаёт риск дедлока. |
| `CancellationToken` | «Как проверить, что зависший вызов действительно отменяется по `CancellationToken`?» | Пробрасывать `ct` до самого драйвера (`Npgsql`, `HttpClient`, `gRPC`), а в тестах передавать отменённый токен или `CancelAfter(50ms)` и проверять `OperationCanceledException`. |
