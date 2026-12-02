# Строки, исключения, `IDisposable` и основы GC в C#

Практический конспект уровня **Junior → Middle** о четырёх темах, на которых регулярно сыплются кандидаты на базовом .NET-интервью: устройство `string` и `StringBuilder`, правильная работа с исключениями против `Result`, управление ресурсами через `IDisposable` / `IAsyncDisposable` и базовые поколения сборщика мусора (`Gen0 / Gen1 / Gen2 / LOH`).

## 1. Строки в .NET: неизменяемость, интернирование и `StringBuilder`

- **`string` — неизменяемый ссылочный тип (Immutable Reference Type).** Любая операция (`+`, `.Replace()`, `.Trim()`, `.Substring()`) создаёт **новый** объект `string` в управляемой куче. Внутри `string` хранит длину и массив символов UTF-16 (`char`, по 2 байта на символ).
- **Конкатенация в цикле:** `s += item` для `N` элементов копирует растущую строку каждый раз — сложность по времени и памяти **O(N²)**, что мгновенно забивает `Gen0` (а при длинных строках > 85 000 байт — `LOH`). Решение: `StringBuilder` (хранит связный список чанков `char[]`), `string.Create(...)` или `ReadOnlySpan<char>` для нарезки без аллокаций.
- **String Interning (интернирование):** строковые литералы компилятора (`"RUB"`, `"Confirmed"`) CLR складывает в общую таблицу интернирования на уровне процесса — одинаковые литералы ссылаются на один и тот же адрес. Динамически собранные строки автоматически не интернируются; вызов `string.Intern(s)` опасен утечкой памяти, так как интернированная строка живёт до остановки процесса.
- **Сравнение строк:** для технических идентификаторов, валют, заголовков HTTP и кодов используйте `StringComparison.Ordinal` / `OrdinalIgnoreCase` — они сравнивают байты напрямую и не зависят от локали ОС (турецкая буква `i/İ` — классический баг при `ToUpper()`).

| Задача | Плохо | Хорошо |
| --- | --- | --- |
| Сборка строки в цикле | `res += row + "\n";` | `StringBuilder` с начальным `capacity` |
| Парсинг подстроки `key=val` | `s.Split('=')[1].Trim()` | `ReadOnlySpan<char>` + `IndexOf('=')` + `Slice` |
| Сравнение кодов/валют | `a.ToLower() == b.ToLower()` | `string.Equals(a, b, StringComparison.OrdinalIgnoreCase)` |
| Форматирование логов | `logger.LogInformation($"Deal {id}")` | `[LoggerMessage]` или шаблон `logger.LogInformation("Deal {Id}", id)` |

## 2. Исключения: `throw` vs `throw ex`, `finally` и паттерн `Result`

```csharp
try
{
    await ProcessOrderAsync(cmd, ct);
}
catch (DbUpdateConcurrencyException)
{
    // ПРАВИЛЬНО: сохраняет исходный StackTrace и номер строки, где упало
    throw;
}
catch (Exception ex) when (ex is not OperationCanceledException)
{
    // Exception Filter (when): выполняется ДО раскрутки стека, не портит дамп!
    logger.LogError(ex, "Unexpected failure while processing order {OrderId}", cmd.OrderId);
    // ПЛОХО: throw ex; — перезатирает StackTrace на текущую строку!
    throw;
}
finally
{
    // Выполнится почти всегда (даже при return или throw),
    // КРОМЕ StackOverflowException, OutOfMemory (фатальный), Environment.FailFast и SIGKILL.
}
```

- **Цена исключений:** блок `try` без выброса почти бесплатен. Дорого стоит сам **`throw`**: CLR собирает стек вызовов, ищет обработчики и раскручивает фреймы (тысячи тактов CPU). Поэтому использовать исключения для ожидаемой бизнес-логики (например, «товар закончился», «неверный промокод», «дубликат заказа») — антипаттерн на нагруженных сервисах.
- **Паттерн `Result<T>` / `DomainError`:** предсказуемые доменные отказы возвращаются как типизированное значение (`Validation`, `Conflict`, `NotFound`), а исключения остаются строго для исключительных сбоев инфраструктуры (обрыв сети, битый сокет, баг инварианта).

## 3. `IDisposable`, `IAsyncDisposable`, `using` и финализаторы

- **Зачем нужен `IDisposable`:** сборщик мусора (GC) умеет освобождать только **управляемую память**, но ничего не знает про неуправляемые ресурсы ОС: файловые дескрипторы, TCP-сокеты, подключения к PostgreSQL/SQL Server, буферы `ArrayPool`, `CancellationTokenSource` и `SemaphoreSlim`.
- **Как работает `using`:** `using var conn = ...;` — это синтаксический сахар компилятора для `try { ... } finally { conn?.Dispose(); }`. Для асинхронного освобождения (например, сброс буфера в сеть `Stream.FlushAsync`, закрытие `NpgsqlTransaction`) используется `await using var tx = ...;` (`IAsyncDisposable`).
- **Финализатор (`~MyClass()`) и `GC.SuppressFinalize(this)`:** если класс держит *напрямую* неуправляемый `IntPtr`, реализуют финализатор как страховку (или оборачивают в `SafeHandle`, что предпочтительнее в современном .NET). Объект с финализатором переживает лишний цикл сборки (попадает в Finalization Queue → `f-reachable` → промоутится в `Gen1`), поэтому в `Dispose()` вызывают `GC.SuppressFinalize(this)`, чтобы не тормозить GC.
- **Главное правило в бизнес-коде:** если твой класс держит только управляемые `IDisposable`-объекты (`DbContext`, `HttpClient` НЕ надо диспозить вручную — см. `IHttpClientFactory`), финализатор писать **не нужно** — достаточно `sealed class` + простой `Dispose()`.

## 4. Основы поколений GC: `Gen0`, `Gen1`, `Gen2` и `LOH`

| Поколение | Что туда попадает | Как часто чистится | Почему это важно на собеседовании |
| --- | --- | --- | --- |
| **Gen0** | Все новые объекты < 85 000 байт | Очень часто (миллисекунды, быстро) | Гипотеза поколений: 90%+ объектов в HTTP-запросе умирают сразу после ответа и дёшево убираются в Gen0. |
| **Gen1** | Выжившие после Gen0 | Реже | Буфер между короткоживущими объектами запроса и долгоживущим кэшем. |
| **Gen2** | Выжившие после Gen1 (кэши, синглтоны, застрявшие объекты) | Редко, но **долго** (Full GC) | Если кэш течёт или `async`-запросы висят, объекты утекают в Gen2 → растут паузы Stop-The-World. |
| **LOH** | Объекты ≥ 85 000 байт (большие массивы `byte[]`, длинные строки) | Только вместе с **Gen2**! | По умолчанию LOH **не компактифицируется** → фрагментация кучи. Решение: `ArrayPool<byte>.Shared` и стриминг. |

- **Утечка памяти в управляемом .NET существует:** GC не соберёт объект, пока до него есть хотя бы одна достижимая ссылка от корней (`GC Roots`: стек, `static`-поля, таймеры, незакрытые подписки на `event`). Самые частые причины утечек: подписка на событие долгоживущего синглтона без отписки (`-=`), безразмерный `static Dictionary`/кэш без TTL и забытый `CancellationTokenSource` без `Dispose()`.

## 5. Как это выглядит в БД (пример строк)

Таблица `domain_error_audit` (PostgreSQL — пример фиксации доменных отказов без исключений и технических инцидентов с `trace_id`):

| id | order_id | error_kind | error_code | http_status | trace_id | created_at |
| --- | --- | --- | --- | --- | --- | --- |
| `9101` | `7c1a…01` | `DomainResult` | `order.version_conflict` | `409` | `4bf9…a10c` | `2026-04-02 10:15:01Z` |
| `9102` | `7c1a…02` | `DomainResult` | `inventory.out_of_stock` | `409` | `4bf9…b21d` | `2026-04-02 10:15:04Z` |
| `9103` | `7c1a…03` | `UnhandledException` | `npgsql.transient_timeout` | `503` | `4bf9…c32e` | `2026-04-02 10:15:09Z` |

## 6. Код в проекте ProductsFlow

- [`backend/libs/ProductsFlow.Kernel.Domain/Errors/DomainError.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Kernel.Domain/Errors/DomainError.cs) — структурированный объект доменной ошибки вместо выброса исключений на ожидаемых отказах.
- [`backend/libs/ProductsFlow.Kernel.Domain/Errors/ErrorType.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Kernel.Domain/Errors/ErrorType.cs) — классификация доменных ошибок (`Validation`, `Conflict`, `NotFound`, `Unauthorized`) для чистого маппинга в HTTP/gRPC.
- [`backend/libs/ProductsFlow.Persistence.Postgres/Outbox/PostgresOutboxTransaction.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Persistence.Postgres/Outbox/PostgresOutboxTransaction.cs) — практический пример `IAsyncDisposable` и аккуратного закрытия транзакции и подключения к PostgreSQL.
- [`backend/libs/ProductsFlow.Observability/Middleware/RequestContextMiddleware.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Observability/Middleware/RequestContextMiddleware.cs) — безопасная обработка контекста запроса и `using`-скоупов логирования без утечек.

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. Строки и память на базовом уровне (~1 мин).**
> «В .NET строка `string` — это неизменяемый ссылочный тип поверх UTF-16. Неизменяемость делает строки потокобезопасными и безопасными в качестве ключей `Dictionary`, но создаёт классическую ловушку: склеивание строк через `+` в цикле работает за `O(N²)` и заливает `Gen0` временными копиями. Поэтому для сборки текста я использую `StringBuilder` с предварительным размером, а для разбора заголовков, токенов или CSV на горячих путях — `ReadOnlySpan<char>` со `Slice`, который вообще не аллоцирует подстроки. При сравнении кодов, валют или URL всегда явно указываю `StringComparison.Ordinal` или `OrdinalIgnoreCase`, чтобы не зависеть от локали сервера и не создавать лишние строки через `.ToLower()`».
>
> **2. Исключения против `Result` (~1 мин).**
> «С исключениями важно помнить две вещи: механику и назначение. По механике — для повторного проброса всегда пишем `throw;`, а не `throw ex;`, потому что `throw ex;` обнуляет исходный `StackTrace` и прячет место реального падения. Фильтры `catch (Exception ex) when (...)` ценны тем, что проверяются до раскрутки стека и сохраняют живой контекст для дампов. По назначению — выброс исключения дорог по CPU, поэтому в бизнес-логике ожидаемые отказы вроде конфликта версии, нехватки остатка или ошибки валидации мы в ProductsFlow возвращаем через доменные `Result` и `DomainError`. Исключения оставляем для реально нештатных ситуаций — разрыва сети, таймаута БД или нарушенного системного контракта».
>
> **3. Освобождение ресурсов: `IDisposable` и `IAsyncDisposable` (~1 мин).**
> «Сборщик мусора освобождает только управляемую память, а за сокеты, файлы, подключения к БД, `CancellationTokenSource` и `SemaphoreSlim` отвечает программист. Для этого служит `IDisposable` и конструкция `using`, которая разворачивается компилятором в `try/finally`. Когда освобождение включает асинхронный I/O — например, закрытие транзакции PostgreSQL в `PostgresOutboxTransaction` или сброс сетевого буфера — используем `IAsyncDisposable` и `await using`. Финализаторы (`~Class`) в прикладном коде почти никогда не нужны: они лишь продлевают жизнь объекта до следующего поколения GC; если когда-то и нужно держать сырой хэндл ОС, правильнее обернуть его в `SafeHandle`».
>
> **4. Как устроен GC и почему в .NET бывают утечки (~1 мин).**
> «GC в .NET поколенческий и опирается на гипотезу, что большинство объектов умирает молодыми. Свежие объекты до 85 килобайт попадают в `Gen0`, который чистится за миллисекунды. Выжившие переходят в `Gen1`, а долгоживущие — в `Gen2`, сборка которого уже заметна по паузам. Всё, что больше или равно 85 килобайт, сразу попадает в `LOH` (Large Object Heap) и собирается только вместе с `Gen2`, создавая риск фрагментации — поэтому для больших буферов мы используем `ArrayPool<byte>.Shared` и потоковое чтение. И даже с GC в .NET легко устроить утечку памяти: достаточно забыть отписаться от события синглтона, положить объекты в безлимитный `static Dictionary` или плодить `CancellationTokenSource` без `Dispose()`».
>
> **5. Как это проверяется на практике (~1 мин).**
> «В ежедневной разработке это даёт простые инженерные привычки: анализаторы кода ловят забытые `IDisposable` и `throw ex`, нагрузочные прогоны с `dotnet-counters` показывают Allocation Rate и количество сборок Gen2, а чёткое разделение `DomainError` и системных исключений делает логи чистыми — алерты срабатывают только на реальные 5xx-инциденты, а не на бизнес-ошибки клиента».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `LOH` и 85 000 байт | «Как в .NET 8/9 работает Server GC и DATAS в контейнерах?» | DATAS динамически адаптирует размер кучи под реальную нагрузку, не раздувая RSS контейнера до OOMKill (137). Подробнее → `dotnet-gc-datas-loh-poh-span.md`. |
| `IDisposable` / `using` | «Почему нельзя оборачивать `new HttpClient()` в `using` на каждый запрос?» | После `Dispose()` TCP-сокет остаётся в состоянии `TIME_WAIT` на 60–240 с → исчерпание эфемерных портов (socket exhaustion). Используем `IHttpClientFactory` / `SocketsHttpHandler` с `PooledConnectionLifetime`. |
| `Result` vs `Exception` | «Не превращает ли `Result` код в бесконечные `if (res.IsFailure)`?» | В Application-слое проверки линейны и прозрачны, плюс на границе HTTP/gRPC один маппер превращает `DomainError` в `ProblemDetails` (400/404/409) или `google.rpc.Status` без раскрутки стека. |
| Утечки памяти в .NET | «Как ты найдёшь, какой именно объект утёк на проде в Linux?» | Снимем два `dotnet-gcdump` с интервалом 5–10 минут, сравним diff по типам и посмотрим Retention Path до GC Root. Подробнее → `profiling-diagnostics-dotnet-linux-k8s.md`. |
| `String.Intern` | «Почему `string a = "hi"; string b = "hi"; ReferenceEquals(a, b)` вернёт `true`, а для `new string(...)` — `false`?» | Литералы интернируются компилятором и JIT в единый пул, а динамически созданная строка выделяется как новый объект в куче. |
