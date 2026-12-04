# Многопоточность в .NET: ThreadPool Starvation, `lock` vs `SemaphoreSlim` и `Task` vs `ValueTask`

Конспект по внутренностям многопоточности и асинхронности в C#/.NET: голодание пула потоков (Sync-over-Async), дедлоки, диагностика дампов, запрет `await` внутри `lock`, асинхронные критические секции на `SemaphoreSlim` (облегчённый семафор — суффикс Slim в .NET означает быструю управляемую реализацию внутри одного процесса с поддержкой WaitAsync), неблокирующий I/O (IOCP/epoll) и выбор между `Task` и `ValueTask` (задача-структура — приставка Value предупреждает, что это struct (нельзя await'ить дважды!), экономящий аллокацию при быстром синхронном пути).

## 1. ThreadPool Starvation и Sync-over-Async

**Суть.** **ThreadPool Starvation (голодание пула потоков)** — состояние деградации, при котором рабочие потоки пула заблокированы синхронным ожиданием (`.Result`, `.Wait()`, `.GetAwaiter().GetResult()` или тяжёлыми блокировками), а продолжения асинхронных операций и новые входящие запросы выстраиваются в очередь и не могут выполниться. Задержки улетают в бесконечность, запросы падают по таймаутам, хотя загрузка CPU остаётся низкой.

### Механика пула потоков и Hill Climbing

- В .NET ThreadPool есть глобальная FIFO-очередь (куда попадают входящие запросы Kestrel) и локальные work-stealing очереди рабочих потоков.
- По умолчанию минимальный размер пула равен числу логических ядер.
- При исчерпании свободных потоков алгоритм **Hill Climbing** добавляет новые потоки очень медленно — примерно **1–2 потока каждые 500 мс**. Если заблокировались 50 потоков, на добор 50 новых уйдёт 25–50 секунд, за которые сервис успеет полностью захлебнуться.

### Пошаговый сценарий Sync-over-Async

```csharp
// Антипаттерн: синхронная блокировка потока пула над async-операцией
public IActionResult GetData()
{
    var data = _service.GetDataAsync().Result; // или .GetAwaiter().GetResult()
    return Ok(data);
}
```

1. HTTP-запрос берёт рабочий Поток #1 и вызывает асинхронный I/O (`GetDataAsync()`).
2. Поток #1 намертво блокируется на `.Result`.
3. I/O завершается в ядре ОС (IOCP/epoll), и рантайм ставит продолжение задачи (`continuation`) в очередь ThreadPool.
4. Чтобы разблокировать Поток #1, нужен свободный поток для выполнения продолжения — но под нагрузкой все потоки пула уже стоят на `.Result`. Круг замкнулся.

### Классический Deadlock vs пулы ресурсов

- **Старый .NET Framework / UI (`SynchronizationContext` (контекст выполнения — «рюкзак» логического потока, который CLR переносит через await (Activity/TraceId, Culture, Principal))).** Однопоточный контекст синхронизации давал мгновенный deadlock даже на одном запросе: `.Result` держит контекст, а продолжение пытается вернуться в него же. В ASP.NET Core `SynchronizationContext == null`, поэтому один запрос проходит, а падение наступает под нагрузкой через Starvation.
- **Deadlock на `SemaphoreSlim` / Bulkhead.** Если внутри захваченного семафора происходит синхронное ожидание или повторный захват того же семафора — слоты исчерпываются и сервис встаёт.

### Кейс из лизинговой ERP и диагностика

В адаптере совместимости legacy вызывался `.GetAwaiter().GetResult()`. При замедлении API поставщика до 10–15 секунд кабинет перестал отвечать даже на главную страницу. Исправление: сквозной `async`/`await` с пробросом `CancellationToken` (токен отмены — разделение на Source (кто командует отменой) и Token (кто только слушает сигнал) защищает вызывающий код), изоляция поставщика через Bulkhead + Circuit Breaker и 5% Retry Budget.

**Индикаторы на продакшене:**

- **CPU:** низкий или средний (потоки спят на блокировках); **RAM:** стабильна.
- **`dotnet-counters`:** растёт `ThreadPool Queue Length`, а `ThreadPool Thread Count` медленно ползёт вверх на 1–2 потока/сек.
- **Дамп процесса (`dotnet-dump collect` / `dotnet-dump analyze`):** команды `clrthreads` и `dumpasync -stacks` показывают десятки потоков на `Task.Wait()` / `GetResult()`.
- `ThreadPool.SetMinThreads(200, 200)` помогает сгладить холодный всплеск, но не лечит блокирующий код.

## 2. Почему нельзя `await` внутри `lock` и как использовать `SemaphoreSlim`

**Суть.** Конструкция `lock` разворачивается в `Monitor.Enter` / `Monitor.Exit` и имеет жёсткую привязку к потоку ОС (**Thread Affinity**): освободить монитор обязан ровно тот же поток, который его захватил. После `await` выполнение часто возобновляется на другом потоке пула, что нарушило бы инвариант владения (`SynchronizationLockException`). Поэтому компилятор C# запрещает `await` внутри `lock` ошибкой **`CS1996`**.

```csharp
// lock (_syncObj) разворачивается компилятором в:
bool lockTaken = false;
try
{
    Monitor.Enter(_syncObj, ref lockTaken); // записывает ManagedThreadId в SyncBlock
    // критическая секция
}
finally
{
    if (lockTaken) Monitor.Exit(_syncObj);  // должен вызвать ТОТ ЖЕ поток!
}
```

### Асинхронная критическая секция на `SemaphoreSlim(1, 1)`

У `SemaphoreSlim` нет привязки к потоку ОС: счётчик слотов меняется через `Interlocked`, ожидание через `WaitAsync(ct)` не блокирует поток пула, а `Release()` может безопасно вызвать любой поток в `finally`.

```csharp
public class SafeAsyncCache
{
    private readonly SemaphoreSlim _semaphore = new SemaphoreSlim(initialCount: 1, maxCount: 1);
    private readonly Dictionary<string, string> _cache = new();

    public async Task<string> GetOrCreateAsync(string key, CancellationToken ct)
    {
        // ВАЖНО: WaitAsync стоит ДО try!
        await _semaphore.WaitAsync(ct);
        try
        {
            if (_cache.TryGetValue(key, out var value))
                return value;

            value = await FetchFromDbAsync(key, ct);
            _cache[key] = value;
            return value;
        }
        finally
        {
            _semaphore.Release();
        }
    }
}
```

### Подводные камни `SemaphoreSlim`

- **Не реентерабелен (Non-Reentrant).** В отличие от `lock`, повторный вход в тот же `SemaphoreSlim(1, 1)` из вложенного метода вызывает мгновенный самодедлок.
- **Размещение `WaitAsync(ct)` строго до `try`.** Если поставить `WaitAsync` (асинхронно дождаться задачи с личным CancellationToken — в отличие от синхронного .Wait(), не блокирует поток) внутри `try`, при отмене токена (`OperationCanceledException`) сработает `finally` с лишним `Release()`, что выбросит `SemaphoreFullException` или сломает эксклюзивность секции.
- **Таймауты и изоляция.** Глобальный семафор поверх сетевого вызова без таймаута заблокирует всех ожидающих при деградации зависимости.

## 3. Неблокирующий I/O, контексты и ловушки `async`/`await`

### «Если поток ушёл в пул, кто ждёт ответа от БД?»

Ни один поток приложения не ждёт! Драйвер ОС инициирует асинхронную операцию на уровне ядра (**IOCP** в Windows, **epoll** в Linux). Когда сетевая карта получает пакет, прерывание будит ядро, событие попадает в очередь завершения, I/O-поток переводит `Task` в `RanToCompletion`, и свободный Worker Thread пула запускает `MoveNext()` продолжения.

### `ExecutionContext` vs `SynchronizationContext` и `ConfigureAwait(false)`

- **`ExecutionContext`** переносит логический контекст (`AsyncLocal<T>`, культуру, W3C `traceparent` (стандартный заголовок W3C для сквозного трейсинга — связывает HTTP, gRPC, SQL, RabbitMQ и Kafka в одно дерево в Tempo/Grafana)) через все `await` по умолчанию.
- **`SynchronizationContext`** управляет тем, на какой поток вернуть продолжение (UI-поток в WPF/WinForms, `HttpContext` в старом ASP.NET). В ASP.NET Core `SynchronizationContext == null`.
- **`ConfigureAwait(false)`** обязателен в библиотеках общего назначения (защита от дедлоков у UI-потребителей); в ASP.NET Core не обязателен, но иногда используется на горячих путях ради снижения накладных расходов.

### Частые ошибки в асинхронном коде

- **`async void` (антипаттерн, кроме UI-обработчиков событий).** Нельзя дождаться завершения; необработанное исключение нельзя поймать внешним `catch` — оно роняет весь процесс.
- **Eliding `async`/`await` (`return _repo.GetAsync(id);`).** Экономит машину состояний, но **опасен при наличии `using` / `try-catch`** (ресурс закроется `Dispose()` до фактического завершения задачи, а промежуточный метод пропадёт из stack trace).
- **`Task.Run` поверх I/O.** Бессмысленно тратит поток пула на запуск операции, которая сама по себе потока не требует; `Task.Run` нужен только для CPU-bound вычислений.

## 4. `Task<T>` vs `ValueTask<T>`: когда оправдан и какие запреты

**Суть.** `Task<T>` — ссылочный тип (`class`), аллоцируется в куче (за исключением кэшированных синглтонов вроде `Task.CompletedTask`, `bool`, малых `int`). `ValueTask<T>` — `readonly struct`, хранящий либо готовый синхронный результат `T`, либо ссылку на `Task<T>` / пулируемый `IValueTaskSource<T>`.

| Критерий | Когда выбирать `ValueTask<T>` | Когда оставлять `Task<T>` |
| --- | --- | --- |
| Характер пути | Высокая доля синхронных завершений (кэш 95%+, готовый буфер `PipeReader`/`Stream`). | Операция почти всегда асинхронна (SQL, HTTP, брокер). |
| Нагрузка | Высокий RPS (BFF, прокси, парсеры), где важна экономия Gen0 GC. | Обычный прикладной бизнес-код и публичные API общего назначения. |
| Возврат без результата | Методы без значения (`async Task`) уже переиспользуют `Task.CompletedTask`. | По умолчанию `Task` проще и безопаснее. |

### Критические запреты для `ValueTask<T>`

1. **Запрет двойного `await`.** После первого `await` нижележащий `IValueTaskSource` может сразу вернуться в пул и обслуживать чужой запрос — повторный `await` даст `InvalidOperationException` или повреждение данных.
2. **Запрет `.Result` / `.GetAwaiter().GetResult()` до завершения (`!IsCompleted`).**
3. **Нельзя передавать напрямую в `Task.WhenAll` / `Task.WhenAny`** — требуется явная конвертация через `.AsTask()` (с аллокацией `Task`), и после этого исходный `ValueTask` больше не трогают.
4. **Нельзя сохранять в поле класса** для параллельного ожидания несколькими потребителями.

## 5. Как это выглядит в БД (пример строк)

Таблица `deal_scoring_requests` (PostgreSQL — журнал внешних запросов скоринга, где устраняли `.Result` и оборачивали вызов в `SemaphoreSlim` / Single-Flight):

| request_id | deal_no | counterparty_inn | score_value | status | latency_ms | created_at |
| --- | --- | --- | --- | --- | --- | --- |
| `sc-881` | LS-2026-0412 | `7707083893` | `84` | `Completed` | `185` | `2026-12-02 09:10Z` |
| `sc-882` | LS-2026-0413 | `7728168971` | `NULL` | `TimedOut` | `2 001` | `2026-12-02 09:11Z` |
| `sc-883` | LS-2026-0414 | `7810241502` | `91` | `CachedHit` | `1` | `2026-12-02 09:12Z` |

## 6. Код в проекте ProductsFlow

- [`backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Search/SearchSingleFlightCoordinator.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Search/SearchSingleFlightCoordinator.cs) — неблокирующий Single-Flight без `lock` поверх `await` и без ThreadPool Starvation.
- [`backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Http/BffConcurrencyLimiter.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Http/BffConcurrencyLimiter.cs) — асинхронное ограничение параллелизма через `ConcurrencyLimiter` / `ValueTask`.
- [`backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.IdentityClient/KeycloakIdentityTokenExchange.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.IdentityClient/KeycloakIdentityTokenExchange.cs) — потокобезопасное асинхронное кэширование и обмен токенов с учётом `CancellationToken`.
- [`backend/libs/ProductsFlow.Observability/Middleware/RequestContextMiddleware.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Observability/Middleware/RequestContextMiddleware.cs) — перенос корреляционного контекста через `ExecutionContext` / `AsyncLocal` сквозь `await`.

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. ThreadPool Starvation и почему `.Result` убивает сервис (~1 мин).**
> «Самая разрушительная ошибка в асинхронном ASP.NET Core — Sync-over-Async (`.Result`, `.Wait()`, `.GetAwaiter().GetResult()`). Рабочий поток из `ThreadPool` засыпает и ничего не делает, ожидая I/O. Когда сетевой ответ приходит из ядра ОС (IOCP в Windows или `epoll` в Linux), продолжению `Task` нужен свободный поток из того же пула, а все потоки заняты блокирующим ожиданием. Алгоритм Hill Climbing впрыскивает новые потоки очень медленно — по 1–2 потока в секунду — поэтому сервис зависает при CPU 10–15% и растущей `ThreadPool Queue Length`».
>
> **2. Кто ждёт I/O, если поток ушёл в пул (~1 мин).**
> «Если на интервью спрашивают «а кто же ждёт ответа от PostgreSQL?», точный ответ — **ни один поток .NET не ждёт**. Сетевой вызов регистрируется в ядре ОС (`epoll`/`IOCP`), поток возвращается в пул обрабатывать другие HTTP-запросы, а когда сетевая карта получает пакет, аппаратное прерывание будит ядро, I/O-диспетчер завершает `Task`, и любой свободный рабочий поток пула выполняет следующий шаг `MoveNext()`».
>
> **3. Почему нельзя `await` внутри `lock` и как правильно брать `SemaphoreSlim` (~1 мин).**
> «`lock` (и новый `System.Threading.Lock` в .NET 9) обладает **Thread Affinity**: снять блокировку обязан ровно тот же поток ОС, который её взял. После `await` продолжение почти наверняка окажется на другом потоке пула, поэтому компилятор жёстко запрещает `await` внутри `lock` (`CS1996`). Для асинхронной критической секции я использую `SemaphoreSlim(1, 1)` с тремя обязательными мерами предосторожности: `await _sem.WaitAsync(ct)` всегда стоит **до `try`** (чтобы при отмене `ct` в `finally` не вылетел лишний `Release()` и `SemaphoreFullException`), никогда не вхожу в него повторно из вложенного метода (он не реентерабелен → самодедлок), и всегда ставлю таймаут на сетевые вызовы внутри».
>
> **4. Контексты и ловушки `async void` / eliding / `Task.Run` (~1 мин).**
> «Важно чётко различать два контекста: `ExecutionContext` переносит `AsyncLocal<T>` и `traceparent` автоматически через все `await` (и `ConfigureAwait(false)` его **не ломает**), а `SynchronizationContext` отвечает за возврат в конкретный поток (в ASP.NET Core его нет, но в общих библиотеках `ConfigureAwait(false)` страхует UI-потребителей от дедлока). Ещё три антипаттерна, которые всегда ловлю на ревью: `async void` (непойманное исключение роняет процесс), слепой eliding `return repo.GetAsync()` внутри `using`/`try-catch` (ресурс закроется до конца задачи!) и `Task.Run` вокруг асинхронного I/O».
>
> **5. `Task<T>` vs `ValueTask<T>` (~1 мин).**
> «По умолчанию в прикладном коде всегда возвращаю `Task<T>` — он простой, безопасный и многоразовый. На **`ValueTask<T>`** перехожу только после профилирования горячих путей с высокой долей синхронных завершений (95%+ кэш-хит, буферы `PipeReader`/`Channel`, `BffConcurrencyLimiter.cs`), жёстко соблюдая контракт: один `await`, никакого `.Result` до завершения и явный `.AsTask()` перед передачей в `Task.WhenAll`».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `ThreadPool.SetMinThreads` | «Можно ли просто поднять `SetMinThreads(500, 500)` и забыть про Starvation?» | Это костыль: он лишь маскирует проблему ценой сотен лишних стеков потоков (по ~1 МБ), context switching и давления на GC — чинить нужно саму причину (убирать sync-over-async и ставить Bulkhead). |
| `System.Threading.Lock` (.NET 9) | «Чем новый `Lock` в .NET 9 лучше `lock (new object())`?» | Выделенный тип без оверхеда `SyncBlock` у `object`, более быстрый fast-path и удобный `using (_lock.EnterScope())`, но для `await` внутри он по-прежнему не подходит. |
| `SemaphoreSlim` vs `Single-Flight` | «Почему для кэша по ключу один глобальный `SemaphoreSlim(1, 1)` плох?» | Он сериализует промахи по *разным* ключам! Правильнее либо `ConcurrentDictionary<TKey, Lazy<Task<T>>>` (Single-Flight, как `SearchSingleFlightCoordinator.cs`), либо полосатый (striped) массив семафоров. |
| `TaskCreationOptions.RunContinuationsAsynchronously` | «Зачем передавать этот флаг в `TaskCompletionSource`?» | Без него `TrySetResult()` может синхронно выполнить тяжёлый код продолжения прямо на потоке, который вызвал `TrySetResult()` (например, на критичном I/O-потоке или внутри `lock` → риск дедлока!). |
| `CancellationToken` | «Как проверить, что зависший вызов действительно отменяется по `CancellationToken`?» | Передавать `ct` вплоть до драйвера (`Npgsql`, `HttpClient`, `gRPC`), а в тестах пробрасывать отменённый токен или `CancelAfter(50ms)` и проверять `OperationCanceledException`. |
