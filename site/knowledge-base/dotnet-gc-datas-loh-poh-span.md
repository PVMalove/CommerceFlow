# Память и рантайм .NET: Server GC, DATAS, LOH, POH и `Span<T>`

Конспект по управлению памятью в современном .NET (CoreCLR / .NET 8–10): Server GC vs Workstation GC, адаптация DATAS в Kubernetes, сегменты LOH и POH, zero-allocation структуры `Span<T>` / `Memory<T>`, `ArrayPool<T>` и блиц-ответы по фундаменту CLR.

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

**Суть.** Мелкие объекты живут в поколениях Gen0/Gen1/Gen2; крупные (≥ 85 000 байт) — в **LOH (Large Object Heap)**; закреплённые буферы для нативного I/O — в **POH (Pinned Object Heap)**. `Span<T>` и `ReadOnlySpan<T>` — это `ref struct` для работы с непрерывными участками памяти без аллокаций в куче, а `Memory<T>` позволяет безопасно передавать буферы через асинхронные границы `await`.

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

- **`IDisposable`, `SafeHandle` и финализаторы.** `IDisposable` освобождает неуправляемые ресурсы детерминированно (`using`). Рукописный финализатор (`~MyClass()`) переводит объект в очередь финализации и заставляет пережить лишнее поколение GC. В современном .NET неуправляемые дескрипторы оборачивают в наследников `SafeHandle`.
- **`System.Threading.Channels` (`Channel<T>`).** Потокобезопасная асинхронная очередь Producer-Consumer с поддержкой backpressure: в `BoundedChannel` метод `WriteAsync` асинхронно приостанавливает продюсера без блокировки потока ThreadPool.
- **Примитивы синхронизации.** `Interlocked.Increment` / `CompareExchange` — lock-free CPU CAS без блокировки потока; `System.Threading.Lock` (C# 13 / .NET 9) — специализированная лёгкая блокировка вместо `Monitor` на `object`; `AsyncLocal<T>` — перенос логического контекста (`TraceId`, метаданные) через границы `await`.
- **`IHttpClientFactory` и пулы сокетов.** `new HttpClient()` на запрос ведёт к Socket Exhaustion (`TIME_WAIT`), а вечный singleton `HttpClient` игнорирует изменения DNS. `IHttpClientFactory` управляет пулом `HttpMessageHandler` с ротацией (по умолчанию 2 минуты).

## 4. Как это выглядит в БД (пример строк)

Таблица `supplier_price_imports` (PostgreSQL — журнал импорта прайсов поставщиков до и после перевода парсера на `ReadOnlySpan<char>` и `ArrayPool<byte>`):

| batch_id | supplier_name | file_size_kb | rows_parsed | duration_ms | gc_gen2_count | parser_mode | status |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `imp-301` | ООО «КамАЗ-Дилер» | `42 800` | `185 000` | `12 140` | `14` | `string.Split` | `Completed` |
| `imp-302` | ООО «КамАЗ-Дилер» | `43 100` | `186 200` | `1 820` | `0` | `ReadOnlySpan+Pool` | `Completed` |
| `imp-303` | АО «СпецТехника» | `18 450` | `74 500` | `640` | `0` | `ReadOnlySpan+Pool` | `Completed` |

## Краткий пересказ-ответ для интервью

> «Классический **Server GC** создаёт кучу и поток GC на каждое логическое ядро — на многоядерных нодах Kubernetes с жёстким лимитом RAM это раздувало Working Set и приводило к `OOMKilled (Exit 137)`. В .NET 8–10 механизм **DATAS** динамически подстраивает число куч и размеры поколений под реальный объём живых данных, экономя 20–40% памяти ценой небольшого роста числа коротких сборок. Для снижения давления на GC важно помнить три зоны: **LOH** (объекты ≥ 85 КБ, собирается в Gen2 и не уплотняется по умолчанию → переиспользуем буферы через `ArrayPool<T>.Shared` с `Return` в `finally`), **POH** (отдельная куча для pinned-буферов сокетов/I/O) и `ref struct` **`Span<T>`** на стеке для парсинга без аллокаций (а через `await` передаём **`Memory<T>`**). На уровне C#/.NET фундамент дополняют `SafeHandle` вместо финализаторов, `Channel<T>` с backpressure и `IHttpClientFactory` против Socket Exhaustion».
