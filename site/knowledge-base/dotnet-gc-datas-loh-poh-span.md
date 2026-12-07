# Память и рантайм .NET: Server GC, DATAS, LOH, POH и `Span<T>`

Конспект по управлению памятью в современном .NET (CoreCLR, .NET 8-10): Server GC и Workstation GC, адаптация DATAS в Kubernetes, сегменты LOH и POH, структуры без аллокаций `Span<T>` и `Memory<T>`, `ArrayPool<T>` (пул массивов: методы `Rent` и `Return` означают «арендовать» и «вернуть», напоминая, что буфер чужой и владелец обязан вернуть его в `finally`) и блиц-ответы по основам CLR.

## 1. Server GC и DATAS в .NET

Сборщик мусора в .NET поддерживает два базовых режима. **Workstation GC** минимизирует расход RAM на десктопе, а **Server GC** максимизирует пропускную способность на многоядерных серверах за счёт отдельной управляемой кучи и выделенного потока GC на каждое логическое ядро.

**DATAS (Dynamic Adaptation to Application Sizes)** появился в .NET 8 и развивается в .NET 9 и .NET 10. Этот механизм динамически подстраивает число активных куч и лимиты поколений под реальный объём живых данных (live data size), устраняя избыточный расход RAM в контейнерах Kubernetes.

### Как устроен классический Server GC

- **Кучи на ядра (Per-Core Heaps).** Для `N` логических ядер рантайм создаёт `N` независимых куч со своими Gen0, Gen1, Gen2, LOH и POH. Рабочие потоки выделяют память в куче своего ядра без конкуренции за блокировки.
- **Параллельная сборка.** В фазе сборки просыпаются `N` высокоприоритетных потоков GC и параллельно выполняют Mark, Plan и Sweep/Compact.
- **Цена пропускной способности.** Классический Server GC откладывает сборку Gen2 как можно дольше, поэтому потребление памяти растёт вплоть до лимита хоста или контейнера.

### Проблема в Kubernetes до DATAS и как её решает DATAS

Если контейнер работает на 32-64-ядерной ноде с лимитом `1-2 GB RAM`, классический Server GC создаёт десятки куч. Приложение съедает сотни мегабайт уже на старте и при всплеске трафика получает **OOMKilled (Exit Code 137)**.

DATAS включают в `runtimeconfig.json` или через переменную окружения `DOTNET_GCDynamicAdaptationMode=1`:

```json
{
  "configProperties": {
    "System.GC.DynamicAdaptationMode": 1
  }
}
```

- **Компактный Working Set.** Кучи не раздуваются превентивно. Размер Gen0 и Gen1 масштабируется пропорционально объёму живых данных приложения.
- **Динамическое число куч.** При низкой нагрузке рантайм держит меньше активных куч и снижает базовое потребление RAM на 20-40% (например, с 1.5 ГБ до ~380 МБ на холостом ходу) без просадки при всплесках.
- **Компромисс.** Сборки мусора запускаются немного чаще. В предельных CPU-bound сценариях это может стоить 1-3% максимального throughput.

### Диагностика GC и отличие OOMKill от CPU Throttling

В `dotnet-counters` сначала проверяют `% Time in GC` (норма до 3-5%, выше 10-15% сигнализирует о давлении аллокаций), `GC Heap Size`, соотношение `Gen0 : Gen1 : Gen2` и размер `LOH`.

Поведение Kubernetes при нехватке памяти и CPU принципиально различается. При исчерпании `limits.memory` ядро Linux мгновенно убивает под сигналом `SIGKILL` (**Exit Code 137**). При исчерпании `limits.cpu` под продолжает жить, но попадает под **CFS CPU Throttling**. Планировщик замораживает потоки, растягивает Stop-the-World паузы GC и провоцирует таймауты HTTP и gRPC.

## 2. LOH, POH, `Span<T>` и `Memory<T>`

Мелкие объекты живут в поколениях Gen0, Gen1 и Gen2. Крупные объекты размером от 85 000 байт попадают в **LOH (Large Object Heap)**, а закреплённые буферы для нативного I/O выделяют в **POH (Pinned Object Heap)**.

`Span<T>` и `ReadOnlySpan<T>` (срез памяти только для чтения без копирования: Span означает «окно» поверх существующего буфера без новых аллокаций в куче) представляют собой `ref struct` для работы с непрерывными участками памяти. Тип `Memory<T>` решает ту же задачу там, где буфер нужно пронести через асинхронную границу `await`.

### 2.1. LOH (Large Object Heap)

Объекты размером **>= 85 000 байт** (крупные `byte[]`, длинные строки, большие массивы) минуют Gen0 и Gen1 и сразу попадают в LOH. Логически LOH относится к Gen2 и очищается только во время тяжёлого Full GC.

По умолчанию рантайм **не уплотняет** LOH (no compaction). Частые аллокации и освобождения буферов разного размера оставляют в куче «дыры», из-за чего возникает `OutOfMemoryException` даже при наличии свободной памяти. Для защиты буферы переиспользуют через `ArrayPool<T>.Shared`, а при редкой необходимости заказывают разовое уплотнение через `GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce`.

### 2.2. POH (Pinned Object Heap, .NET 5+)

Сокеты, файловые дескрипторы и вызовы P/Invoke требуют фиксированного адреса памяти для неуправляемого кода. Раньше закрепление через `GCHandle.Alloc(..., GCHandleType.Pinned)` мешало GC уплотнять обычные поколения вокруг закреплённого объекта.

Выделение массивов в отдельной куче POH через `GC.AllocateArray<T>(length, pinned: true)` изолирует неподвижные буферы. Поколения Gen0-Gen2 остаются свободными для компактификации.

### 2.3. `Span<T>` / `ReadOnlySpan<T>` vs `Memory<T>`

`Span<T>` это `ref struct` размером 16 байт на x64 (`ref T _pointer` и `int _length`). Он живёт строго на стеке, поэтому компилятор запрещает хранить его в полях `class`, упаковывать в `object`, захватывать в лямбдах и проносить через `await` (машина состояний `async` размещается в куче). Вызов `.Slice(start, length)` возвращает новое окно без аллокаций, в отличие от `string.Substring()`.

`Memory<T>` это обычная структура `struct`, которая хранит ссылку на владеющий объект, смещение и длину. Её можно сохранять в полях классов и передавать через `await`, а в синхронном участке кода брать срез через свойство `.Span`.

### 2.4. Практика и защита от `StackOverflowException`

Разбор CSV и JSON-прайсов, банковских выписок, VIN и HMAC-подписей поверх `ReadOnlySpan<char>`, `ReadOnlySpan<byte>`, `Utf8Parser` и `Utf8JsonReader` сводит аллокации временных строк к нулю. Для буферов неизвестного размера применяют гибридную схему `stackalloc` и `ArrayPool<T>`:

```csharp
// Ссылка на арендованный массив нужна, чтобы гарантированно вернуть его в пул в finally.
byte[]? rented = null;

// Мелкие буферы до 512 байт берём со стека (0 аллокаций и без риска StackOverflowException).
// Для крупных размеров арендуем массив из общего пула и обязательно обрезаем до точной длины size!
Span<byte> buffer = size <= 512
    ? stackalloc byte[size]
    : (rented = ArrayPool<byte>.Shared.Rent(size)).AsSpan(0, size);

try
{
    // Работаем строго со срезом buffer длины size, не трогая хвост арендованного массива.
    ProcessPayload(buffer);
}
finally
{
    // Возвращаем буфер в пул. Параметр clearArray: true обязателен для токенов, паролей и ключей,
    // чтобы следующий арендатор не прочитал чужие секреты.
    if (rented is not null)
    {
        ArrayPool<byte>.Shared.Return(rented, clearArray: true);
    }
}
```

> **Главная ошибка:** работать со всей длиной массива после `ArrayPool<byte>.Shared.Rent(size)` или забывать `clearArray: true` для секретов. Пул возвращает массив размером **не меньше** `size` (обычно степень двойки, например 128 вместо 100) со старыми байтами от прошлого владельца. Всегда берите срез `.AsSpan(0, size)` и возвращайте буфер в `finally`, иначе появятся тихие баги сериализации, утечка памяти или Use-After-Free.

### Компромиссы `ArrayPool<T>` и `stackalloc`

- Если забыть `Return()`, пул будет постоянно выделять новые массивы, и расход памяти вырастет.
- Запись в буфер после возврата в пул (Use-After-Free) тихо портит данные другого потока.
- Для чувствительных данных (токены, пароли, ключи) необходимо передавать `clearArray: true`.
- Динамический `stackalloc` без проверки верхнего порога грозит фатальным `StackOverflowException`, который нельзя перехватить через `catch`.

## 3. Блиц по основам C# и .NET

- **`IDisposable` (контракт детерминированного освобождения ресурсов: суффикс `-able` в C# обозначает способность объекта, а для `await using` применяется `IAsyncDisposable`), `SafeHandle` и финализаторы.** Конструкция `using` освобождает неуправляемые ресурсы сразу при выходе из области видимости. Рукописный финализатор `~MyClass()` отправляет объект в очередь финализации и заставляет пережить лишнюю сборку GC. В современном .NET неуправляемые дескрипторы оборачивают в наследников `SafeHandle`.
- **`System.Threading.Channels` (`Channel<T>`).** Потокобезопасная асинхронная очередь Producer-Consumer с контролем давления. В `BoundedChannel` (ограниченный асинхронный канал: слово `Bounded` гарантирует backpressure и защищает RAM от переполнения при всплеске) метод `WriteAsync` асинхронно приостанавливает продюсера, не блокируя поток ThreadPool.
- **Примитивы синхронизации.** `Interlocked.Increment` и `CompareExchange` выполняют lock-free операции CPU CAS без блокировки потока. Новый тип `System.Threading.Lock` (C# 13 / .NET 9) заменяет `Monitor` на `object` более лёгкой специализированной блокировкой. `AsyncLocal<T>` переносит логический контекст (`TraceId`, метаданные) через границы `await`.
- **`IHttpClientFactory` (транспортный пул сокетов для `HttpClient`: управляет `PooledConnectionLifetime`, предотвращая `TIME_WAIT` и устаревший DNS) и пулы сокетов.** Создание `new HttpClient()` на каждый запрос ведёт к Socket Exhaustion и тысячам сокетов в `TIME_WAIT` (состояние TCP-сокета после закрытия, пока ядро ждёт запоздавшие пакеты). Вечный singleton `HttpClient` игнорирует изменения DNS. `IHttpClientFactory` переиспользует `HttpMessageHandler` и ротирует его по умолчанию каждые 2 минуты.

## 4. Как это выглядит в БД (пример строк)

Таблица `supplier_price_imports` в PostgreSQL показывает журнал импорта прайсов поставщиков до и после перевода парсера на `ReadOnlySpan<char>` и `ArrayPool<byte>`:

| batch_id | supplier_name | file_size_kb | rows_parsed | duration_ms | gc_gen2_count | parser_mode | status |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `imp-301` | ООО «КамАЗ-Дилер» | `42 800` | `185 000` | `12 140` | `14` | `string.Split` | `Completed` |
| `imp-302` | ООО «КамАЗ-Дилер» | `43 100` | `186 200` | `1 820` | `0` | `ReadOnlySpan+Pool` | `Completed` |
| `imp-303` | АО «СпецТехника» | `18 450` | `74 500` | `640` | `0` | `ReadOnlySpan+Pool` | `Completed` |

## 5. Код в проекте ProductsFlow

- [`backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/BffSessionCipher.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/BffSessionCipher.cs): аутентифицированное шифрование Web-сессий `AesGcm` (`nonce`, `tag`, `ciphertext`, `associatedData`) с бесшовной ротацией ключей. Рядом в [`BffOriginCsrfValidator.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Auth/BffOriginCsrfValidator.cs) и [`CheckoutFingerprintV2.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Core/ProductsFlow.Order.Application/Checkout/CheckoutFingerprintV2.cs) используется `CryptographicOperations.FixedTimeEquals` для constant-time проверки подписей.
- [`backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Pagination/CatalogCursorCodec.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Pagination/CatalogCursorCodec.cs): компактное кодирование и декодирование курсоров без раздувания строк на горячем пути каталога.
- [`backend/services/Order/src/Core/ProductsFlow.Order.Domain/ValueObjects/Money.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Core/ProductsFlow.Order.Domain/ValueObjects/Money.cs): неизменяемый Value Object (`readonly record struct`), который копируется по значению и хранится встроенно в полях и массивах без отдельной аллокации на экземпляр.
- [`backend/services/Catalog/Dockerfile`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/Dockerfile): контейнерная сборка .NET-сервиса для работы под лимитами cgroups v2 в Kubernetes.

## 6. Развёрнутый рассказ для интервью (~5 минут)

> **1. Server GC, Kubernetes и DATAS (~1 мин).**
> «Классический **Server GC** в .NET создаёт отдельную кучу и поток сборщика на каждое логическое ядро. На выделенном сервере это масштабирует пропускную способность, но на 32-ядерной ноде Kubernetes с лимитом 512-1024 МБ RAM статический Server GC раздувал Working Set и часто упирался в `OOMKilled (Exit 137)`. В .NET 8-10 появился **DATAS (Dynamic Adaptation To Application Sizes)**. Рантайм динамически подстраивает число куч и пороги поколений под объём живых данных, срезая расход памяти на 20-40% ценой небольшого роста коротких сборок Gen0».
>
> **2. LOH, POH и борьба с фрагментацией (~1 мин).**
> «Под высокой нагрузкой нужно контролировать две специальные кучи. В **LOH (Large Object Heap)** попадают объекты от **85 000 байт**: крупные массивы `byte[]`, большие JSON-строки и буферы файлов. LOH очищается только вместе с дорогим `Gen2` и по умолчанию не компактифицируется, что приводит к фрагментации и росту RSS. Вторая зона, **POH (Pinned Object Heap)**, хранит закреплённые буферы сокетов и нативного I/O, чтобы пиннинг не мешал GC уплотнять обычные поколения. Вместо выделения новых больших массивов на запрос мы арендуем буферы в **`ArrayPool<byte>.Shared`** и возвращаем их в `finally` с `clearArray: true` для токенов и секретов».
>
> **3. `Span<T>`, `Memory<T>` и `stackalloc` (~1 мин).**
> «Для парсинга прайс-листов, заголовков, курсоров (как в `CatalogCursorCodec.cs`) и потоковой криптографии мы используем `Span<T>` и `ReadOnlySpan<T>`. Это `ref struct`, который живёт строго на стеке и позволяет вызывать `.Slice()` поверх массива, строки или `stackalloc`-буфера без аллокаций в куче. У него жёсткое правило: `ref struct` нельзя положить в поле обычного класса и нельзя пронести через `await`, потому что машина состояний `async` переезжает в кучу. Если буфер нужен за границей `await`, берём **`Memory<T>`**, а внутри синхронного шага получаем `.Span`».
>
> **4. Безопасный паттерн `stackalloc` + `ArrayPool` и эффект в цифрах (~1 мин).**
> «На практике для мелких буферов до 512-1024 байт я использую `stackalloc`, а для всего крупнее арендую буфер через `ArrayPool<T>.Shared.Rent(size)`. Такой порог защищает от `StackOverflowException`, при этом я слежу за двумя рисками пула: забытым `Return()` и записью после возврата (Use-After-Free). В нашем кейсе импорта прайса поставщика на 185 тысяч строк перевод парсера со `string.Split` на `ReadOnlySpan<char>` и `ArrayPool` сократил время разбора с ~12 секунд и 14 сборок Gen2 до ~1.8 секунды и **0 сборок Gen2**».
>
> **5. Базовые ресурсы и примитивы (~1 мин).**
> «Помимо GC я всегда держу в фокусе три опоры рантайма. Для неуправляемых дескрипторов применяю `IDisposable` и `SafeHandle` вместо ручных финализаторов, которые продлевают жизнь объектам до Gen1 и Gen2. Для асинхронных очередей с backpressure использую `BoundedChannel<T>`. Для исходящего HTTP настраиваю `IHttpClientFactory` и `SocketsHttpHandler` с ротацией пула, чтобы избежать `TIME_WAIT` Socket Exhaustion и устаревшего DNS».

## 7. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `DATAS` | «Когда DATAS может ухудшить ситуацию и его стоит выключить?» | На сервисах с экстремальными требованиями к максимальному throughput и большим запасом RAM, где частые мелкие сборки на пиках нежелательны. Для большинства K8s-микросервисов DATAS выигрывает. |
| `Span<T>` и `async` | «Почему в C# 13 стало можно использовать `ref struct` в `async`-методе?» | Компилятор разрешает это только если переменная `Span<T>` не пересекает границу `await`. Она используется строго до `await` или после него и не сохраняется в полях State Machine. |
| `LOH` компактификация | «Можно ли принудительно уплотнить LOH и стоит ли делать это по таймеру?» | Это делается через `GCSettings.LargeObjectHeapCompactionMode = CompactOnce` и `GC.Collect()`. В продакшене такой вызов даёт огромную STW-паузу, поэтому правильнее не мусорить в LOH и использовать `ArrayPool` и стриминг. |
| `ArrayPool<T>.Shared` | «Что вернёт `ArrayPool<byte>.Shared.Rent(100)`?» | Массив длиной **не меньше** 100 байт (обычно степень двойки, например 128) с мусором от прошлого владельца. Всегда работайте через срез `.AsSpan(0, 100)`. |
| `GC.SuppressFinalize` | «Зачем вызывать `GC.SuppressFinalize(this)` в `Dispose()`?» | Чтобы убрать объект из Finalization Queue. Иначе уже закрытый ресурс переживёт сборку Gen0 и попадёт в очередь финализации (`f-reachable`), зря нагружая GC. |
