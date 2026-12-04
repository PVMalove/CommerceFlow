# Память и рантайм .NET: Server GC, DATAS, LOH, POH и `Span<T>`

Конспект по управлению памятью в современном .NET (CoreCLR / .NET 8–10): Server GC vs Workstation GC, адаптация DATAS в Kubernetes, сегменты LOH и POH, zero-allocation структуры `Span<T>` / `Memory<T>`, `ArrayPool<T>` (пул массивов — методы Rent/Return (арендовать/вернуть) напоминают, что буфер чужой и его обязан вернуть владелец в finally) и блиц-ответы по фундаменту CLR.

## 1. Server GC и DATAS в .NET

**Суть.** В .NET сборщик мусора работает в двух режимах: **Workstation GC** (минимум памяти для десктопа) и **Server GC** (максимальная пропускная способность на многоядерных серверах с отдельной управляемой кучей и выделенным потоком GC на каждое логическое ядро). **DATAS (Dynamic Adaptation to Application Sizes)**, появившийся в .NET 8 и развивающийся в .NET 9/10, динамически подстраивает число активных куч и лимиты поколений под реальный объём живых данных (live data size), устраняя избыточное потребление RAM в контейнерах Kubernetes.

### Как устроен классический Server GC

- **Кучи на ядра (Per-Core Heaps).** Для `N` логических ядер создаётся `N` независимых куч (у каждой свои Gen0, Gen1, Gen2, LOH/POH). Рабочие потоки аллоцируют память в куче своего ядра без конкуренции за блокировки.
- **Параллельная сборка.** В фазе сборки просыпаются `N` высокоприоритетных потоков GC, параллельно выполняя Mark, Plan, Sweep/Compact.
- **Цена пропускной способности.** Классический Server GC откладывает сборку Gen2 как можно дольше, позволяя памяти расти вплоть до лимита хоста или контейнера.

### Проблема в Kubernetes до DATAS и как её решает DATAS

Если контейнер запущен на 32–64-ядерной ноде с лимитом `1–2 GB RAM`, классический Server GC создаёт десятки куч, отъедая сотни мегабайт уже на старте и рискуя словить **OOMKilled (Exit Code 137)** при всплеске нагрузки.

Включение DATAS в `runtimeconfig.json` или через переменную окружения:

```json
{
  "configProperties": {
    "System.GC.DynamicAdaptationMode": 1
  }
}
```

Или `DOTNET_GCDynamicAdaptationMode=1`.

- **Компактный Working Set.** Кучи не раздуваются превентивно; размер Gen0/Gen1 масштабируется пропорционально объёму живых данных приложения.
- **Динамическое число куч.** При низкой нагрузке задействуется меньше куч, снижая базовое потребление RAM на 20–40% (например, с 1.5 ГБ до ~380 МБ на холостом ходу) без деградации при всплесках.
- **Компромисс.** Сборки мусора могут запускаться немного чаще, что в предельных CPU-bound сценариях может стоить 1–3% максимального throughput.

### Диагностика GC и отличие OOMKill от CPU Throttling

- Ключевые метрики `dotnet-counters`: `% Time in GC` (норма до 3–5%; > 10–15% — давление аллокаций), `GC Heap Size`, соотношение `Gen0 : Gen1 : Gen2`, размер `LOH`.
- **Memory Limit vs CPU Limit в Kubernetes:** при исчерпании памяти ядро Linux убивает под сигналом `SIGKILL` (**Exit Code 137**); при исчерпании `limits.cpu` под не падает, но попадает под **CFS CPU Throttling**, что растягивает Stop-the-World паузы GC и вызывает таймауты HTTP/gRPC.

## 2. LOH, POH, `Span<T>` и `Memory<T>`

**Суть.** Мелкие объекты живут в поколениях Gen0/Gen1/Gen2; крупные (≥ 85 000 байт) — в **LOH (Large Object Heap)**; закреплённые буферы для нативного I/O — в **POH (Pinned Object Heap)**. `Span<T>` и `ReadOnlySpan<T>` (срез памяти только для чтения без копирования — Span означает «окно» поверх существующего буфера без новых аллокаций в куче) — это `ref struct` для работы с непрерывными участками памяти без аллокаций в куче, а `Memory<T>` позволяет безопасно передавать буферы через асинхронные границы `await`.

### 2.1. LOH (Large Object Heap)

- **Порог:** объекты размером **≥ 85 000 байт** (большие `byte[]`, строки, массивы) минуют Gen0/Gen1 и попадают напрямую в LOH.
- **Сборка и фрагментация:** LOH логически относится к Gen2 и собирается только во время тяжёлого Full GC. По умолчанию LOH **не уплотняется** (no compaction), поэтому частые аллокации и освобождения буферов разного размера создают «дыры» и риск `OutOfMemoryException` при наличии свободной памяти.
- **Защита:** переиспользование буферов через `ArrayPool<T>.Shared` (а при необходимости — явное разовое уплотнение через `GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce`).

### 2.2. POH (Pinned Object Heap, .NET 5+)

- При работе с сокетами, файловыми дескрипторами и P/Invoke неуправляемый код требует фиксированный адрес памяти.
- Раньше закрепление через `GCHandle.Alloc(..., GCHandleType.Pinned)` мешало GC уплотнять обычные поколения вокруг «гвоздя».
- Выделение массивов в отдельной куче POH через `GC.AllocateArray<T>(length, pinned: true)` изолирует неподвижные буферы, оставляя Gen0–Gen2 свободными для компактификации.

### 2.3. `Span<T>` / `ReadOnlySpan<T>` vs `Memory<T>`

- **`Span<T>` (`ref struct`):** 16 байт на x64 (`ref T _pointer` + `int _length`). Живёт строго на стеке: нельзя хранить в полях `class`, упаковывать в `object`, захватывать в лямбдах или держать через границу `await` (так как машина состояний `async` может оказаться в куче). Операция `.Slice(start, length)` не выделяет память, в отличие от `string.Substring()`.
- **`Memory<T>` (обычная `struct`):** хранит ссылку на владеющий объект, смещение и длину. Можно хранить в полях классов и передавать через `await`, а в синхронном коде получать срез через `.Span`.

### 2.4. Практика и защита от `StackOverflowException`

- **Парсинг без аллокаций:** разбор CSV/JSON-прайсов, банковских выписок, VIN и HMAC-подписей поверх `ReadOnlySpan<char>`, `ReadOnlySpan<byte>`, `Utf8Parser` и `Utf8JsonReader` сводит аллокации временных строк к нулю.
- **Гибридный буфер `stackalloc` + `ArrayPool<T>`:**

```csharp
byte[]? rented = null;
Span<byte> buffer = size <= 512
    ? stackalloc byte[size]
    : (rented = ArrayPool<byte>.Shared.Rent(size));
try
{
    // работаем с buffer без лишних аллокаций
}
finally
{
    if (rented != null)
        ArrayPool<byte>.Shared.Return(rented, clearArray: true);
}
```

### Компромиссы `ArrayPool<T>` и `stackalloc`

- **Забытый `Return()`** — пул вынужден аллоцировать новые массивы, память растёт.
- **Use-After-Free** — запись в буфер после возврата в пул вызывает тихое повреждение данных другого потока.
- **Чувствительные данные** (токены, пароли, ключи) требуют `clearArray: true` при возврате.
- **Динамический `stackalloc`** без проверки верхнего порога грозит фатальным `StackOverflowException`.

## 3. Блиц по фундаменту C# / .NET

- **`IDisposable` (контракт асинхронного освобождения ресурсов — суффикс -able в C# обозначает способность объекта (поддержка await using)), `SafeHandle` и финализаторы.** `IDisposable` освобождает неуправляемые ресурсы детерминированно (`using`). Рукописный финализатор (`~MyClass()`) переводит объект в очередь финализации и заставляет пережить лишнее поколение GC. В современном .NET неуправляемые дескрипторы оборачивают в наследников `SafeHandle`.
- **`System.Threading.Channels` (`Channel<T>`).** Потокобезопасная асинхронная очередь Producer-Consumer с поддержкой backpressure: в `BoundedChannel` (ограниченный асинхронный канал — слово Bounded гарантирует backpressure и защищает RAM от переполнения при всплеске) метод `WriteAsync` асинхронно приостанавливает продюсера без блокировки потока ThreadPool.
- **Примитивы синхронизации.** `Interlocked.Increment` / `CompareExchange` — lock-free CPU CAS без блокировки потока; `System.Threading.Lock` (C# 13 / .NET 9) — специализированная лёгкая блокировка вместо `Monitor` на `object`; `AsyncLocal<T>` — перенос логического контекста (`TraceId`, метаданные) через границы `await`.
- **`IHttpClientFactory` (транспортный пул сокетов для HttpClient — управляет PooledConnectionLifetime, предотвращая TIME_WAIT и устаревший DNS) и пулы сокетов.** `new HttpClient()` на запрос ведёт к Socket Exhaustion (`TIME_WAIT` (стандартный HTTP-заголовок задержки перед повтором — сообщает клиенту точное окно ожидания при 429 Too Many Requests)), а вечный singleton `HttpClient` игнорирует изменения DNS. `IHttpClientFactory` управляет пулом `HttpMessageHandler` с ротацией (по умолчанию 2 минуты).

## 4. Как это выглядит в БД (пример строк)

Таблица `supplier_price_imports` (PostgreSQL — журнал импорта прайсов поставщиков до и после перевода парсера на `ReadOnlySpan<char>` и `ArrayPool<byte>`):

| batch_id | supplier_name | file_size_kb | rows_parsed | duration_ms | gc_gen2_count | parser_mode | status |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `imp-301` | ООО «КамАЗ-Дилер» | `42 800` | `185 000` | `12 140` | `14` | `string.Split` | `Completed` |
| `imp-302` | ООО «КамАЗ-Дилер» | `43 100` | `186 200` | `1 820` | `0` | `ReadOnlySpan+Pool` | `Completed` |
| `imp-303` | АО «СпецТехника» | `18 450` | `74 500` | `640` | `0` | `ReadOnlySpan+Pool` | `Completed` |

## 5. Код в проекте ProductsFlow

- [`backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/BffSessionCipher.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/BffSessionCipher.cs) — аутентифицированное шифрование Web-сессий `AesGcm` (`nonce`, `tag`, `ciphertext`, `associatedData`) с бесшовной ротацией ключей; рядом в [`BffOriginCsrfValidator.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Auth/BffOriginCsrfValidator.cs) и [`CheckoutFingerprintV2.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Core/ProductsFlow.Order.Application/Checkout/CheckoutFingerprintV2.cs) используется `CryptographicOperations.FixedTimeEquals` для constant-time проверки подписей.
- [`backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Pagination/CatalogCursorCodec.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Pagination/CatalogCursorCodec.cs) — компактное кодирование/декодирование курсоров без раздувания строк на горячем пути каталога.
- [`backend/services/Order/src/Core/ProductsFlow.Order.Domain/ValueObjects/Money.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Core/ProductsFlow.Order.Domain/ValueObjects/Money.cs) — неизменяемый Value Object (`readonly record struct`): при присваивании копируется по значению, а в полях объекта и массивах хранится встроенно без отдельной аллокации на экземпляр.
- [`backend/services/Catalog/Dockerfile`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/Dockerfile) — контейнерная сборка .NET-сервиса для работы под лимитами cgroups v2 в Kubernetes.

## 6. Развёрнутый рассказ для интервью (~5 минут)

> **1. Server GC, Kubernetes и DATAS (~1 мин).**
> «Классический **Server GC** в .NET создаёт отдельную кучу и поток сборщика на каждое логическое ядро. На сервере без контейнеров это отлично масштабирует пропускную способность, но на 32-ядерной ноде Kubernetes, где нашему поду выдали 512–1024 МБ RAM, статический Server GC раздувал Working Set и регулярно упирался в `OOMKilled (Exit 137)`. В .NET 8–10 появился и стал стандартом **DATAS (Dynamic Adaptation To Application Sizes)**: рантайм динамически подстраивает число куч и пороги поколений под реальный объём живых данных, срезая потребление памяти на 20–40% ценой небольшого роста частых и коротких сборок Gen0».
>
> **2. LOH, POH и борьба с фрагментацией (~1 мин).**
> «Под высокой нагрузкой нужно помнить про две специальные кучи. В **LOH (Large Object Heap)** попадают объекты от **85 000 байт** (крупные массивы `byte[]`, огромные JSON-строки, буферы файлов). LOH собирается только вместе с дорогим `Gen2` и по умолчанию не компактифицируется, что ведёт к фрагментации и росту RSS. Вторая зона — **POH (Pinned Object Heap)**, созданная специально для закреплённых буферов сокетов и нативного I/O, чтобы пиннинг не мешал GC уплотнять обычные поколения. Вместо выделения новых больших массивов на каждый запрос мы арендуем буферы через **`ArrayPool<byte>.Shared`** и гарантированно возвращаем их в `finally` (с `clearArray: true` для токенов и секретов)».
>
> **3. `Span<T>`, `Memory<T>` и `stackalloc` (~1 мин).**
> «Для парсинга больших прайс-листов, заголовков, курсоров (как в `CatalogCursorCodec.cs`) или потоковой криптографии настоящим прорывом стало семейство `Span<T>` / `ReadOnlySpan<T>`. Это `ref struct`, живущий строго на стеке и позволяющий делать `.Slice()` поверх массива, строки или `stackalloc`-буфера вообще без аллокаций в куче. У него есть жёсткое ограничение: `ref struct` нельзя положить в поле обычного класса и нельзя пронести через `await` (потому что машина состояний `async` переезжает в кучу). Если буфер нужен через границу `await` — используем **`Memory<T>`** и уже внутри синхронной фазы берём `.Span`».
>
> **4. Безопасный паттерн `stackalloc` + `ArrayPool` и эффект в цифрах (~1 мин).**
> «На практике для мелких буферов до ~1 КБ мы используем `stackalloc`, а для всего крупнее — `ArrayPool<T>.Shared.Rent(size)`, защищаясь от `StackOverflowException` и не забывая про два риска пула: забытый `Return()` (утечка) и Use-After-Free (запись после возврата). В нашем кейсе импорта прайса поставщика на 185 тысяч строк перевод парсера со `string.Split` на `ReadOnlySpan<char>` + `ArrayPool` сократил время разбора с ~12 секунд и 14 сборок Gen2 до ~1.8 секунды и **0 сборок Gen2**».
>
> **5. Фундамент ресурсов и примитивов (~1 мин).**
> «Помимо GC, на интервью всегда держу рядом три базовые опоры рантайма: для неуправляемых дескрипторов — `IDisposable` и `SafeHandle` вместо ручных финализаторов (которые продлевают жизнь объектам до Gen1/Gen2); для асинхронных очередей с backpressure — `BoundedChannel<T>`; и для исходящего HTTP — `IHttpClientFactory` / `SocketsHttpHandler` с ротацией пула, чтобы не ловить `TIME_WAIT` Socket Exhaustion и устаревший DNS».

## 7. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `DATAS` | «Когда DATAS может ухудшить ситуацию и его стоит выключить?» | На сервисах с экстремальными требованиями к максимальному throughput и запасом RAM (где не нужны частые мелкие сборки при пиках), но для большинства K8s-микросервисов DATAS выигрывает. |
| `Span<T>` и `async` | «Почему в C# 13 стало можно использовать `ref struct` в `async`-методе?» | Можно только если переменная `Span<T>` *не пересекает* границу `await` (используется до `await` или после него, но не живёт между ними в полях State Machine). |
| `LOH` компактификация | «Можно ли принудительно уплотнить LOH и стоит ли делать это по таймеру?» | Через `GCSettings.LargeObjectHeapCompactionMode = CompactOnce` + `GC.Collect()`, но в проде это вызывает огромную паузу STW — правильно изначально не мусорить в LOH (использовать `ArrayPool` и стриминг). |
| `ArrayPool<T>.Shared` | «Что вернёт `ArrayPool<byte>.Shared.Rent(100)`?» | Массив длиной **не меньше** 100 (обычно степень двойки, например 128 байт) с мусором от предыдущего владельца — всегда работаем через `.AsSpan(0, 100)`! |
| `GC.SuppressFinalize` | «Зачем вызывать `GC.SuppressFinalize(this)` в `Dispose()`?» | Чтобы убрать объект из Finalization Queue: иначе даже уже закрытый ресурс переживёт сборку Gen0 и попадёт в очередь финализации (`f-reachable`), зря нагружая GC. |
