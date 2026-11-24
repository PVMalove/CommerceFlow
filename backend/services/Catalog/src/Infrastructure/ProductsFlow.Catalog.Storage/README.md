# ProductsFlow.Catalog.Storage — Памятка слоя

Инфраструктурный адаптер объектного хранилища **MinIO / S3** (`AWSSDK.S3`) для изображений товаров микросервиса `Catalog`.

Реализует узкие интерфейсы `IProductImageStorage` (потоковая загрузка и идемпотентное удаление объектов) и `IProductImageUrlBuilder` (генерация presigned URL через `ValueTask<string>`) из `Catalog.Application`. Построен с учётом защиты от **LOH (Large Object Heap ≥ 85 КБ)**, защиты от подделки MIME-типов и `Content-Length`, а также строгих требований криптографической подписи **AWS Signature V4** в Kubernetes.

---

## Структура слоя

```text
ProductsFlow.Catalog.Storage/
├── Inject.cs                                              # AddCatalogStorage: 2 Singleton IAmazonS3 + мост CatalogStorageOptions <-> ProductImageStorageOptions
├── CatalogStorageOptions.cs                               # Endpoint, PublicEndpoint, BucketName, AccessKey, SecretKey, PresignedUrlTtlSeconds, ForcePathStyle
├── MinioProductImageStorage.cs                            # IProductImageStorage + IProductImageUrlBuilder + EnsureBucketExistsAsync + IDisposable
├── ImageHeaderValidator.cs                                # Проверка реальных magic bytes (JPEG/PNG/WebP) по 12 байтам (0 LOH!)
└── PrefixedBoundedReadStream.cs                           # Потоковая обёртка над non-seekable Stream с жёстким лимитом байт (защита от подмены Content-Length)
```

---

## Жёсткие правила слоя

1. **Потоковая передача без полной буферизации (0 LOH):** загружаемый файл изображения (до 5 МБ) **никогда не считывается в `byte[]` или `MemoryStream`** в памяти API. Считываются только первые 12 байт для проверки сигнатуры, после чего данные уходят в S3 потоково через [`PrefixedBoundedReadStream`](PrefixedBoundedReadStream.cs).
2. **Никакого доверия клиентским HTTP-заголовкам:**
   - заголовок `Content-Type` проверяется по реальным бинарным **Magic Bytes** файла ([`ImageHeaderValidator`](ImageHeaderValidator.cs));
   - заявленный `Content-Length` перепроверяется жёстким счётчиком реально прочитанных байт в `PrefixedBoundedReadStream`.
3. **Раздельные S3-клиенты для внутреннего I/O и публичной подписи (`Endpoint` vs `PublicEndpoint`):** запрещено подписывать URL внутренним клиентом и делать `.Replace("http://minio:9000", "https://cdn...")` — это нарушает AWS Signature V4 (`403 SignatureDoesNotMatch`).
4. **Долгоживущие `Singleton`-клиенты:** оба `IAmazonS3` живут всё время работы процесса и освобождаются при остановке хоста через `MinioProductImageStorage.Dispose()`. Создавать `new AmazonS3Client(...)` на каждый запрос запрещено!
5. **Защита общих `seed/`-изображений и запрет DDL в HTTP-запросах:**
   - бакет инициализируется (`EnsureBucketExistsAsync`) только на bootstrap / из `Host.Migrator`, но не в горячем `UploadAsync`;
   - удаление старого ключа с префиксом `seed/` блокируется политикой `Catalog.Application`, а `DeleteAsync` в адаптере идемпотентно трактует `404 NoSuchKey` как успех.

---

## Теоретическая основа слоя

### 1. Почему изображения хранятся в S3/MinIO, а не в `VARBINARY(MAX)` / `bytea` реляционной БД

Хранение бинарных файлов 1–5 МБ в SQL Server / PostgreSQL приводит к цепной деградации:
1. **Вымывание Buffer Pool / `shared_buffers`:** пара сотен картинок вытесняет горячие B-Tree страницы индексов товаров из RAM БД.
2. **Раздувание WAL / Transaction Log и репликации:** каждое обновление картинки записывает мегабайты в журнал транзакций и тормозит реплики и бэкапы.
3. **Ненужная нагрузка на `Host.Api` при отдаче статики:** вместо того чтобы проксировать трафик картинок через C#-приложение, `Catalog` хранит в БД только компактную строку метаданных (`S3Key`, `ContentType`, `SizeBytes`), а браузер скачивает картинку **напрямую с MinIO/S3/CDN** по короткоживущему **Presigned URL**.

### 2. AWS Signature V4 и почему в Kubernetes строго нужны ДВА `IAmazonS3` клиента

В Kubernetes сетевая топология асимметрична:
- **Внутри кластера** под `Host.Api` обращается к MinIO по внутреннему сервису: `http://minio-internal.storage.svc.cluster.local:9000` (`Endpoint`).
- **Снаружи** браузер покупателя не имеет доступа к внутреннему DNS Kubernetes — ему нужен публичный домен: `https://cdn.productsflow.com` (`PublicEndpoint`).

Почему нельзя взять один клиент на `Endpoint`, сгенерировать presigned URL и заменить домен через `string.Replace(...)`:
- Протокол **AWS Signature V4** включает канонический HTTP-заголовок **`host`** в строку, от которой вычисляется HMAC-SHA256 подпись (`X-Amz-SignedHeaders=host`).
- Если ссылка подписана для `host: minio-internal:9000`, а браузер отправляет запрос на `Host: cdn.productsflow.com`, S3/MinIO пересчитывает HMAC от пришедшего `Host`, подписи не совпадают, и пользователь получает **`403 Forbidden (SignatureDoesNotMatch)`**!
- **Решение в [`MinioProductImageStorage.cs`](MinioProductImageStorage.cs):**
  - **`internalClient`** (настроен на `Endpoint`) выполняет сетевой I/O (`PutObjectAsync`, `DeleteObjectAsync`, `EnsureBucketExistsAsync`) по быстрой внутренней сети кластера.
  - **`publicSigningClient`** (настроен на `PublicEndpoint`) **вообще не ходит в сеть** — используется исключительно для локального вычисления HMAC-SHA256 подписи в `GetPreSignedURL(...)` с правильным внешним `Host` и схемой `https`.

### 3. Память .NET: SOH vs LOH (≥ 85 КБ) vs POH и почему `byte[]` для файлов убивает GC

Управляемая куча .NET состоит из 3 принципиально разных зон:
1. **SOH (Small Object Heap, объекты < 85 000 байт):** разделена на Gen 0, Gen 1, Gen 2. Быстро аллоцируется (bump-pointer) и **компактится (дефрагментируется)** сборщиком мусора.
2. **LOH (Large Object Heap, объекты ≥ 85 000 байт):**
   - Любой массив `byte[5 * 1024 * 1024]` (5 МБ) **мгновенно минует Gen 0/1 и попадает напрямую в LOH** (логически привязанный к **Gen 2**!).
   - LOH **не собирается при сборках Gen 0/Gen 1** — освободить его может только дорогая **полная сборка Gen 2 (Full Blocking GC)**!
   - LOH **по умолчанию не компактится**, что приводит к фрагментации памяти (Memory Fragmentation) и росту RSS-потребления пода в Kubernetes вплоть до **`OOMKilled`**.
3. **POH (Pinned Object Heap, .NET 5+):** отдельная куча для закреплённых буферов асинхронного сокетного I/O (Kestrel / `SocketsHttpHandler`), чтобы закреплённые массивы не мешали дефрагментации SOH.

**Как `ProductsFlow.Catalog.Storage` держит 0 аллокаций в LOH при загрузке 5 МБ файла:**
- В [`ImageHeaderValidator.cs`](ImageHeaderValidator.cs) выделяется крошечный массив `new byte[12]` (12 байт в SOH Gen 0!).
- Из входного сетевого потока `HttpRequest.Body` читаются только первые 12 байт (`ReadAtLeastAsync`).
- [`PrefixedBoundedReadStream`](PrefixedBoundedReadStream.cs) отдаёт `AWSSDK.S3` сначала эти 12 байт, а затем читает хвост напрямую из входного потока маленькими чанками (~16–64 КБ, переиспользуемыми `AWSSDK` / `ArrayPool`) и отправляет их в сокет MinIO. Пиковое потребление памяти в .NET — **десятки килобайт вместо 5–10 МБ на каждый параллельный аплоад**!

### 4. Защита от MIME Spoofing и `Content-Length` Spoofing

1. **MIME Spoofing (подделка `Content-Type`):** злоумышленник может загрузить исполняемый файл (`MZ...`), HTML/XSS-скрипт (`<svg onload=...>`) или bash-скрипт, указав заголовок `Content-Type: image/jpeg`. Если клиент откроет такую ссылку, возникает риск Stored XSS / распространения вредоносного ПО.
   - [`ImageHeaderValidator.MatchesMagicBytes`](ImageHeaderValidator.cs) сверяет реальные бинарные сигнатуры заголовка файла:
     - **JPEG:** `FF D8 FF`
     - **PNG:** `89 50 4E 47 0D 0A 1A 0A`
     - **WebP:** `RIFF` (байты 0..3) + `WEBP` (байты 8..11)
   - Несоответствие немедленно прерывает загрузку (`InvalidDataException`) **до открытия соединения с S3**!
2. **`Content-Length` Spoofing (подделка заявленного размера):** HTTP-клиент может отправить `Transfer-Encoding: chunked` или указать ложный `Content-Length: 1024`, а в теле стримить 2 ГБ мусора (DoS-атака на диск MinIO и канал сети).
   - [`PrefixedBoundedReadStream`](PrefixedBoundedReadStream.cs) считает каждый реально прочитанный байт (`totalRead`) и **немедленно бросает `InvalidDataException`**, как только поток превышает `ImageSizeBytes.MaxBytes` (5 МБ) — даже если входной `Stream` является non-seekable (`CanSeek == false`).

---

## Карта паттернов слоя

| Паттерн | Где реализован в коде | Зачем нужен |
|---|---|---|
| **Dual-Client Signing Split** | [`MinioProductImageStorage.cs`](MinioProductImageStorage.cs) + [`Inject.cs`](Inject.cs) | Разделяет внутренний I/O-клиент (`Endpoint`) и внешний клиент CPU-подписи (`PublicEndpoint`) ради валидности AWS SigV4. |
| **Decorator Stream (Prefix + Bounded)** | [`PrefixedBoundedReadStream.cs`](PrefixedBoundedReadStream.cs) | Позволяет проверить первые 12 байт на non-seekable сетевом потоке и склеить их обратно с хвостом без буферизации и с жёстким лимитом байт. |
| **Magic Bytes Content Verification** | [`ImageHeaderValidator.cs`](ImageHeaderValidator.cs) | Защищает хранилище от подделки `Content-Type` (XSS/malware) по бинарным сигнатурам JPEG/PNG/WebP. |
| **Claim-Check Pattern (S3 + Metadata)** | `MinioProductImageStorage` + БД `product_images` | Хранит тяжёлые бинарники в S3, а в транзакционной БД — только лёгкий ключ `S3Key` и метаданные. |
| **Idempotent Delete** | `MinioProductImageStorage.DeleteAsync` | Перехватывает `AmazonS3Exception` с `HttpStatusCode.NotFound` / `NoSuchKey` и возвращает успех — безопасно для повторных попыток. |
| **Cross-Layer Options Synchronization** | [`Inject.cs`](Inject.cs) (`IConfigureOptions<ProductImageStorageOptions>`) | Синхронизирует прикладные `ProductImageStorageOptions` из инфраструктурных `CatalogStorageOptions` (единая секция конфигурации). |

---

## Конструкции C# и внутреннее устройство .NET в этом слое

### 1. Синхронный `ValueTask.FromResult(url)` на горячем пути (`IProductImageUrlBuilder`)
```csharp
public ValueTask<string> BuildPresignedUrlAsync(
    string bucketName,
    string objectKey,
    TimeSpan? expiry = null,
    CancellationToken cancellationToken = default)
{
    cancellationToken.ThrowIfCancellationRequested();
    // Вычисляется локально на CPU по HMAC-SHA256 без сети -> 0 аллокаций Task<string>!
    var url = this.publicSigningClient.GetPreSignedURL(request);
    return ValueTask.FromResult(url);
}
```
- `ValueTask<string>` — это `readonly struct`. Возврат `ValueTask.FromResult(url)` **не аллоцирует объект `Task<string>` (~72 Б) в куче Gen 0**!
- На странице каталога из 50 товаров (в `ProductImageUrlAttacher` и `ListProductCardsQueryHandler`) это убирает **50 аллокаций `Task<string>` на каждый HTTP-запрос витрины**.

### 2. `Stream.ReadAtLeastAsync` (.NET 7+) для корректного чтения из фрагментированных TCP-пакетов
Классическая ошибка при работе с `NetworkStream` / `HttpRequest.Body`: вызов `await stream.ReadAsync(header, 0, 12)` **не гарантирует чтение всех 12 байт за один вызов** — TCP-стек имеет право вернуть 3 байта из первого сегмента!
- [`ImageHeaderValidator`](ImageHeaderValidator.cs) использует `await content.ReadAtLeastAsync(header, minimumBytes: 12, throwOnEndOfStream: false, cancellationToken)`, который в цикле дочитывает ровно 12 байт (или до реального конца потока, если файл короче 12 байт), исключая ложные отказы на медленных мобильных сетях.

### 3. `ReadOnlySpan<byte>` и UTF-8 строковые литералы (`"RIFF"u8`, `"WEBP"u8`)
В [`ImageHeaderValidator.MatchesMagicBytes`](ImageHeaderValidator.cs):
```csharp
header.Length >= 12
    && header[..4].SequenceEqual("RIFF"u8)
    && header.Slice(8, 4).SequenceEqual("WEBP"u8)
```
- Литералы `"RIFF"u8` и `"WEBP"u8` компилятор C# кладёт прямо в read-only секцию данных бинарника (`.rodata` — **0 аллокаций**).
- `SequenceEqual` для 4 байт JIT превращает в **одну 32-битную инструкцию сравнения регистров CPU (`cmp eax, ...`)**!

### 4. Корректное владение `IDisposable` для двух `IAmazonS3` клиентов
В [`MinioProductImageStorage.cs`](MinioProductImageStorage.cs) реализован `IDisposable` (с защитой от двойного `Dispose` через `Interlocked.Exchange` / флаг `disposed`): при остановке хоста DI-контейнер гарантированно вызывает `Dispose()` на синглтоне, корректно закрывая пулы HTTP-соединений обоих `AmazonS3Client` без утечки неуправляемых сокетов.

### 5. `PrefixedBoundedReadStream` с поддержкой `Read(Span<byte>)` и `ReadAsync(Memory<byte>)`
Наследник `Stream` переопределяет как классические перегрузки `Read(byte[], int, int)`, так и современные zero-copy перегрузки `Read(Span<byte>)` и `ReadAsync(Memory<byte>, CancellationToken)` (возвращающую `ValueTask<int>`), чтобы `AWSSDK.S3` и .NET `Stream.CopyToAsync` работали без промежуточного копирования через `ArrayPool`.

---

## Антипаттерны, которые мы рассмотрели и осознанно НЕ взяли

| Антипаттерн | В чём скрытая опасность | Что используем вместо него |
|---|---|---|
| **Создание `new AmazonS3Client(...)` на каждый запрос (как `async with self.client()` в Python)** | Создаёт новый `HttpClientHandler` и TCP-сокеты на каждый вызов → socket exhaustion (`TIME_WAIT`), рост латентности TLS-рукопожатий и давление на GC. | Два долгоживущих `Singleton IAmazonS3` клиента с освобождением в `Dispose()`. |
| **Загрузка файла в `byte[]` или `MemoryStream` перед отправкой в S3** | Файлы ≥ 85 КБ улетают напрямую в LOH → фрагментация кучи, долгие паузы Gen 2 GC и `OOMKilled` при параллельных загрузках. | Потоковый [`PrefixedBoundedReadStream`](PrefixedBoundedReadStream.cs) + 12-байтный буфер заголовка. |
| **Один `IAmazonS3` на внутренний `Endpoint` + `.Replace(internalHost, publicHost)` в presigned URL** | Ломает криптографическую подпись **AWS Signature V4** (`Host` входит в HMAC) → браузер получает `403 SignatureDoesNotMatch`. | Раздельные клиенты `internalClient` (`Endpoint`) и `publicSigningClient` (`PublicEndpoint`). |
| **Доверие только HTTP-заголовку `Content-Type` без проверки Magic Bytes** | Позволяет загрузить `.exe`/HTML/SVG-скрипт под видом `image/jpeg`. | Проверка реальных бинарных сигнатур JPEG/PNG/WebP в [`ImageHeaderValidator`](ImageHeaderValidator.cs). |
| **Доверие только `Content-Length` без ограничения потока** | Злоумышленник шлёт chunked-поток гигабайтного размера (DoS хранилища). | Жёсткий счётчик байт в [`PrefixedBoundedReadStream`](PrefixedBoundedReadStream.cs), прерывающий чтение при превышении `MaxBytes`. |
| **Вызов `EnsureBucketExistsAsync` внутри `UploadAsync` на каждый HTTP-запрос** | Лишний сетевой `HEAD /{bucket}` round-trip на каждую загрузку + гонки создания бакета под нагрузкой. | Явный bootstrap-метод `EnsureBucketExistsAsync`, вызываемый один раз из `Host.Migrator` / при старте. |
| **Обычный `ReadAsync(header, 0, 12)` вместо `ReadAtLeastAsync`** | На фрагментированном TCP-потоке может вернуть < 12 байт и ложно отклонить валидный WebP/PNG. | `Stream.ReadAtLeastAsync(..., minimumBytes: 12, throwOnEndOfStream: false)`. |
