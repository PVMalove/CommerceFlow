# ProductsFlow.Catalog.Host.Api — Памятка хоста (HTTP/1.1 + gRPC HTTP/2 h2c)

Публичный и межсервисный API-хост микросервиса `Catalog`. Объединяет модульный **Minimal API** (`IEndpoint` + `Scrutor` на порту **`8080`**, HTTP/1.1) и высокопроизводительный **gRPC-сервер** `CatalogQuoteService` (на порту **`8081`**, HTTP/2 cleartext h2c) поверх единого Polyglot Stack: MS SQL Server Write DB, PostgreSQL Read-Model DB (Dapper), OpenSearch + Redis (Scrutor), MinIO S3 и `IdentityClient`.

---

## Структура хоста

```text
ProductsFlow.Catalog.Host.Api/
├── Program.cs                                             # Точка входа: Kestrel Dual-Port (:8080 HTTP/1.1 + :8081 HTTP/2 h2c), без --migrate!
├── Inject.cs                                              # AddCatalogApi (Polyglot Stack + gRPC + Health Checks + Scrutor IEndpoint) + MapCatalogApi
├── CatalogApiExtensions.cs                                # Совместимый фасад AddCatalogHttpApi для переходных Postgres-тестов
├── Endpoints/                                             # Vertical Slice REPR: 1 сценарий = своя папка (*Endpoint + *Request [ToCommand/ToQuery] + *RequestValidator)
│   ├── IEndpoint.cs                                       # Контракт вертикального среза (авто-сканирование Scrutor при старте)
│   ├── EndpointTags.cs                                    # Централизованные OpenAPI-теги маршрутов (Products, ProductImages, ProductSearch, CatalogCards, Health)
│   ├── Products/                                          # ListProducts/, GetProduct/, CreateProduct/, UpdateProduct/, ActivateProduct/, DeactivateProduct/, DeleteProduct/, GetProductAudit/, GetProductQuote/
│   ├── Images/                                            # GetProductImage/, UpsertProductImage/, DeleteProductImage/
│   ├── Search/SearchProducts/                             # SearchProductsEndpoint + SearchProductsRequest (ToQuery) + SearchProductsRequestValidator
│   ├── Cards/                                             # ListProductCards/ (Endpoint+Request+Validator), GetProductCard/ (Endpoint+Request)
│   └── Health/                                            # GetLivenessEndpoint (/health/live), GetReadinessEndpoint (/health/ready)
├── Filters/
│   ├── ValidationEndpointFilterExtensions.cs              # WithRequestValidation<TRequest>(): EndpointFilterFactory (O(1) индекс на старте + Singleton FluentValidation)
│   └── HttpQueryValidationRules.cs                        # Переиспользуемые FluentValidation-правила синтаксиса HTTP query-параметров
├── Grpc/
│   ├── CatalogQuoteGrpcService.cs                         # [Authorize] gRPC GetCheckoutQuote → GetCheckoutQuoteQueryHandler + маппинг StatusCode
│   └── CatalogGrpcExceptionInterceptor.cs                 # Глобальный gRPC-интерцептор: Cancelled, RpcException, экранирование Internal
├── Health/
│   └── CatalogReadinessHealthChecks.cs                    # SqlServerWriteReadinessHealthCheck + PostgresReadModelReadinessHealthCheck (тег "ready")
├── Authentication/
│   ├── ICatalogActorFeature.cs                            # Per-request слот HttpContext.Features для уже разобранного CatalogActor (O(1))
│   ├── AuthenticatedActor.cs / OptionalActor.cs           # Zero-alloc Minimal API биндеры (readonly record struct + BindAsync, 0 AsyncLocal)
│   ├── CatalogBearerHandler.cs                            # Верификация JWT по JWKS + запись CatalogActor в HttpContext.Features один раз на запрос
│   ├── CatalogActorAccessor.cs                            # O(1) извлечение CatalogActor из Features (с fallback на Claims для gRPC/тестов)
│   └── OptionalCatalogAuthenticationFilter.cs             # Запрет тихого отката к анониму при невалидном Authorization-заголовке
└── Http/
    ├── CatalogExceptionMiddleware.cs                      # Единая обработка ошибок HTTP, BadHttpRequestException, InvalidDataException и отмены
    ├── CatalogHttpResults.cs                              # Преобразование Result<T, DomainError> в wire-конверты data/meta и error
    ├── CatalogResultExtensions.cs                         # Функциональный матчинг: MatchOk, MatchCreated, MatchUnit, Match*Page, MatchImageMutation
    ├── CatalogApiLog.cs                                   # [LoggerMessage] Source Generator для HTTP и gRPC сбоев (0 боксинга, без секретов)
    ├── ImageUploadReader.cs                               # Потоковый ридер multipart/form-data и image/* (вынесен из эндпоинта!)
    └── PooledChunkedReadStream.cs                         # Сегментированный поток 32 КБ на ArrayPool<byte>.Shared (0 диск /tmp, 0 LOH!)
```

---

## Жёсткие правила хоста

1. **Никаких миграций БД и бизнес-логики внутри `Host.Api`:** схема БД и создание бакета S3 выполняются исключительно выделенным хостом [`Host.Migrator`](../ProductsFlow.Catalog.Host.Migrator/README.md). Маршруты `IEndpoint` и gRPC-методы — тонкие адаптеры, вызывающие декорированные `ICommandHandler` / `IQueryHandler`.
2. **Жёсткое разделение портов Kestrel (`8080` vs `8081`):** `8080` обслуживает строго `HttpProtocols.Http1`, а `8081` — строго `HttpProtocols.Http2` (h2c cleartext) для gRPC внутри кластера Kubernetes.
3. **Запрет временных файлов на диске при загрузке фото (`readOnlyRootFilesystem: true`):** загрузка изображений (`PUT /api/v1/products/{id}/image`) работает через `MultipartReader` + [`PooledChunkedReadStream`](Http/PooledChunkedReadStream.cs) (сегменты по 32 КБ из `ArrayPool<byte>.Shared`) либо прямой бинарный поток `image/*` — 0 записей в `/tmp` и 0 аллокаций в LOH!
4. **Изоляция зондов Kubernetes:** `/health/live` **никогда** не обращается к внешним БД/брокеру; проверки MS SQL Server и PostgreSQL Read-Model запускаются строго в `/health/ready` по тегу `"ready"` с 2-секундным таймаутом.
5. **Безопасность аутентификации (Zero-Trust к JWT claims):** `CatalogBearerHandler` проверяет криптографическую подпись JWT по JWKS и извлекает только `sub`; актуальные роль и активность проверяются в `Identity` через `ProductAuthorizer` — одинаково для HTTP и gRPC.

---

## Теоретическая основа хоста

### 1. Minimal API (`IEndpoint` + `Scrutor`) vs классические MVC Controllers
- В ASP.NET Core MVC каждый запрос проходит через `ControllerActivator`, `ActionInvoker`, `ModelStateDictionary`, `IModelBinder` и фильтры действий, создавая заметный оверхед аллокаций там, где контроллер лишь вызывает `handler.Handle(...)`.
- В **Minimal API (.NET 8/10)** `RequestDelegateFactory` компилирует обработчик маршрута в прямой `RequestDelegate`. При использовании **`static`-лямбд** компилятор гарантирует отсутствие захватов переменных (`closure`) и аллокаций делегатов на запрос.
- Паттерн **`IEndpoint` + `Scrutor`** устраняет главный недостаток Minimal API («раздутый `Program.cs` на 500 строк»): каждый вертикальный срез (`Products`, `Images`, `Search`, `Cards`, `Health`) живёт в своей папке и автоматически подключается при старте.

### 2. Зачем писать `static` перед лямбдой (`static async (...) =>`) — разбор на уровне C#, IL и CLR

Модификатор `static` на анонимной функции (появился в C# 9) — это **compile-time запрет на замыкания (closures)**. Он не «ускоряет» лямбду магически сам по себе, если она и так ничего не захватывает, а превращает отсутствие захвата из случайного свойства в **жёсткий контракт компилятора (`CS8820`)**.

#### Что генерирует компилятор C# БЕЗ `static` при случайном захвате
Допустим, разработчик случайно обратился внутри обработчика маршрута к полю `IEndpoint`, свойству `this` или локальной переменной из `MapEndpoint`:

```csharp
// ОПАСНО: захват локальной переменной или поля экземпляра!
public void MapEndpoint(IEndpointRouteBuilder app)
{
    var defaultLimit = 20; // локальная переменная внешней области
    app.MapGet("/api/v1/products", async (HttpContext ctx) =>
    {
        // Компилятор молча сгенерирует display-класс <>c__DisplayClass0_0 в куче!
        return await HandleAsync(ctx, defaultLimit);
    });
}
```

Под капотом Roslyn переписывает такой код в скрытый класс замыкания:
```csharp
private sealed class <>c__DisplayClass0_0
{
    public ListProductsEndpoint <>4__this; // удерживает экземпляр IEndpoint в Gen 2 навсегда!
    public int defaultLimit;               // перенесён со стека в кучу (heap)
    internal Task<IResult> <MapEndpoint>b__0(HttpContext ctx) => ...;
}
```

Последствия в продакшене:
1. **Скрытая Captive Dependency / утечка памяти:** если кто-то инжектирует сервис в конструктор `IEndpoint` (или получит `IServiceProvider` в `MapEndpoint`) и использует его внутри не-`static` лямбды, этот сервис будет захвачен в `<>c__DisplayClass` и **проживёт до остановки процесса** (Gen 2), даже если планировался как `Scoped` или одноразовый startup-объект.
2. **Лишняя косвенность вызова в `RequestDelegateFactory`:** делегат становится **экземплярным** (`delegate.Target != null`), поэтому скомпилированный ASP.NET Core `RequestDelegate` на каждом HTTP-запросе загружает скрытый аргумент `target` (`ldarg.0` / `Expression.Constant(target)`) перед вызовом метода.
3. **Аллокации в горячих циклах (LINQ / `HealthChecks` / фильтры):** в коллбэках, вызываемых на каждом запросе (например, `static registration => registration.Tags.Contains(ReadyTag)` в `GetReadinessEndpoint` или `static raw => ...` в FluentValidation), случайный захват переменной превращается в аллокацию `new <>c__DisplayClass` + `new Func<...>` **на каждый HTTP-запрос**!

#### Что гарантирует `static`
```csharp
app.MapGet("/api/v1/products/search", static async (
    [AsParameters] SearchProductsRequest request,
    [FromServices] IQueryHandler<SearchProductsQuery, Page<ProductView>> handler,
    [FromServices] CatalogHttpResults results,
    CancellationToken cancellationToken) =>
{
    var result = await handler.Handle(request.ToQuery(), cancellationToken);
    return result.MatchSearchPage(results);
});
```

1. **Ошибка компиляции `CS8820` при любой попытке захвата:** сослаться на `this`, поле класса или локальную переменную из `MapEndpoint` физически невозможно — код просто не соберётся.
2. **Чистый `static`-метод без `Target`:** Roslyn компилирует лямбду в обычный `static`-метод (на кэшированном синглтоне `<>c.<>9` или напрямую как `static`), `Target` не удерживает экземпляр `IEndpoint` и никакие внешние ссылки.
3. **Принудительная явность DI:** все зависимости эндпоинта обязаны приходить через параметры (`[FromServices]`) на каждый запрос — невозможно случайно сломать lifetime `Scoped` / `Transient` сервисов.
4. **Статически кэшируемые делегаты в фильтрах и предикатах:** выражения вида `static raw => ...` в `HttpQueryValidationRules` и `static registration => ...` в `GetReadinessEndpoint` гарантированно создают ровно **1 делегат на всё время жизни процесса** (0 аллокаций в Gen 0 на горячем пути).

> **Важно:** обращаться из `static`-лямбды к `const` и `static readonly` полям (например, `ReadyTag`, `EndpointTags.Products`) **разрешено** — они не захватываются в замыкание. Единственное место, где `static` намеренно не ставится — замыкания фабрик, которые **осознанно** захватывают предвычисленное startup-состояние один раз при старте (например, `parameterIndex`, `validator` и `results` внутри `AddEndpointFilterFactory` в [`ValidationEndpointFilterExtensions.cs`](Filters/ValidationEndpointFilterExtensions.cs) — там захват происходит ровно 1 раз при старте приложения, чтобы на каждом запросе делать `O(1)` доступ без DI-поиска).

### 3. Kestrel Dual-Port: почему HTTP/1.1 и gRPC HTTP/2 без TLS нельзя совмещать на одном порту
Внутри Kubernetes TLS обычно терминируется на Ingress Controller или Service Mesh (Istio/Linkerd), а межсервисный трафик `Order → Catalog` идёт по HTTP/2 cleartext (**h2c**).
- Чтобы один порт мог одновременно принимать HTTP/1.1 и HTTP/2, требуется расширение **ALPN (Application-Layer Protocol Negotiation)** внутри TLS-рукопожатия.
- Без TLS ALPN не существует! Если в Kestrel выставить `HttpProtocols.Http1AndHttp2` на cleartext-порту, сервер принудительно откатится в HTTP/1.1, и gRPC-клиент получит ошибку протокола.
- Поэтому в [`Program.cs`](Program.cs) настроены 2 явных слушателя: `8080` (`HttpProtocols.Http1`) для REST + Multipart + Health Probes и `8081` (`HttpProtocols.Http2`) для gRPC `CatalogQuoteService`.

### 4. Zero-Disk / Zero-LOH загрузка изображений: `MultipartReader` + `PooledChunkedReadStream` vs `IFormFile`
В Kubernetes-манифесте [`k8s/deployment-api.yaml`](../../k8s/deployment-api.yaml) включён строгий SecurityContext **`readOnlyRootFilesystem: true`**:
- Стандартный ASP.NET Core `IFormFile` буферизует файлы > 64 КБ во временный файл на диск в `/tmp` (`FileBufferingReadStream`), что без `emptyDir` немедленно падает с `IOException: Read-only file system`, а в памяти создаёт лишнюю нагрузку на диск.
- При этом для S3/MinIO (`PutObjectRequest.Headers.ContentLength` с `UseChunkEncoding = false`) и для доменного `ImageSizeBytes` нам нужно знать **точный размер файловой части** внутри `multipart/form-data` (общий `HttpRequest.ContentLength` включает заголовки и boundary, поэтому он больше самого файла!).
- **Решение в [`ImageUploadReader.cs`](Http/ImageUploadReader.cs) + [`PooledChunkedReadStream.cs`](Http/PooledChunkedReadStream.cs):**
  - Вся потоковая логика чтения HTTP-тела вынесена из эндпоинта [`UpsertProductImageEndpoint.cs`](Endpoints/Images/UpsertProductImageEndpoint.cs) в специализированный `Singleton` адаптер `ImageUploadReader`, оставляя сам эндпоинт в ~15 строк.
  - `MultipartReader` читает файловую секцию потоково прямо из сетевых буферов `System.IO.Pipelines` Kestrel (**0 байт на диск**).
  - Данные складываются в сегменты по **32 КБ**, арендованные из **`ArrayPool<byte>.Shared`** (32 КБ строго меньше порога **85 КБ LOH**, поэтому даже 5 МБ файл даёт **0 аллокаций в Large Object Heap**!).
  - Как только счётчик превышает `ImageSizeBytes.MaxBytes` (5 МБ), чтение мгновенно обрывается с `413 PRODUCT_IMAGE_TOO_LARGE`, а все арендованные сегменты возвращаются в `ArrayPool` в блоке `finally` / `Dispose`.
  - Для прямых бинарных загрузок (`Content-Type: image/jpeg|png|webp` с точным `Content-Length`) `request.Body` передаётся в MinIO напрямую вообще без промежуточных сегментов!

### 5. Маппинг доменных ошибок в HTTP и gRPC

| `DomainError.Type` / `Code` | HTTP-статус (`CatalogHttpResults`) | gRPC `StatusCode` (`CatalogQuoteGrpcService`) |
|---|---|---|
| `Validation` | `400 Bad Request` (`422` для структуры JSON/query) | `InvalidArgument` |
| `NotFound` | `404 Not Found` | `NotFound` |
| `Conflict` (напр. `CHECKOUT_QUOTE_PRODUCT_HIDDEN`) | `409 Conflict` | `FailedPrecondition` |
| `Forbidden` | `403 Forbidden` | `PermissionDenied` |
| `Unauthorized` | `401 Unauthorized` | `Unauthenticated` |
| `IDENTITY_UNAVAILABLE` | `503 Service Unavailable` | `Unavailable` |
| Необработанное исключение | `500 INTERNAL_SERVER_ERROR` | `Internal` (`"internal_server_error"`) |
| Отмена клиента (`RequestAborted` / `CancellationToken`) | `context.Abort()` (без 500 в логах!) | `Cancelled` (`"request_cancelled"`) |

---

## Карта паттернов хоста

| Паттерн | Где реализован в коде | Зачем нужен |
|---|---|---|
| **Vertical Slice REPR (`1 сценарий = своя папка` + Scrutor)** | `Endpoints/<Feature>/<Action>/*Endpoint.cs` + `*Request.cs` + `*RequestValidator.cs` | Endpoint, Request (`ToCommand`/`ToQuery`) и FluentValidation-валидатор живут рядом; сам маршрут занимает 2–5 строк без бизнес-логики. |
| **Zero-Alloc FluentValidation Filter (`EndpointFilterFactory`)** | `Filters/ValidationEndpointFilterExtensions.cs`, `*RequestValidator.cs` | Вычисляет индекс параметра и `Singleton IValidator<T>` один раз при старте; O(1) проверка HTTP-контракта (422) до входа в эндпоинт. |
| **Stack-Bound `[AsParameters]` (`readonly record struct`)** | `*Request.cs` в каждом Vertical Slice | Привязывает route/query-параметры без аллокаций DTO в куче и преобразует их в команды/запросы через `ToQuery()` / `ToCommand()`. |
| **Zero-Alloc Auth Binding (`HttpContext.Features` + `BindAsync`)** | `ICatalogActorFeature`, `AuthenticatedActor`, `OptionalActor`, `CatalogBearerHandler` | Кладёт `CatalogActor` в `HttpContext.Features` один раз при проверке JWT; встраивается прямо в `[AsParameters]` без `HttpContext`, `CatalogActorAccessor` и `AsyncLocal`. |
| **Functional Result Matching** | `Http/CatalogResultExtensions.cs` | Лаконичные `MatchOk`, `MatchCreated`, `MatchUnit`, `Match*Page`, `MatchImageMutation` без `if (result.IsFailure)` в каждом маршруте. |
| **Zero-Disk / Zero-LOH Streaming** | `Http/ImageUploadReader.cs`, `Http/PooledChunkedReadStream.cs` | Позволяет принимать `multipart/form-data` до 5 МБ при `readOnlyRootFilesystem: true` без LOH и `/tmp`. |
| **gRPC Interceptor (Cross-Cutting Error Shield)** | `Grpc/CatalogGrpcExceptionInterceptor.cs` | Единая точка экранирования необработанных исключений и маппинга отмены для всех gRPC-сервисов. |
| **Exception Translation Middleware** | `Http/CatalogExceptionMiddleware.cs` | Превращает транспортные и бинарные сбои в стабильные JSON-конверты без утечек стектрейсов. |
| **Correlation / Request Context** | `RequestContextMiddleware` (`ProductsFlow.Observability`) | Пробрасывает `X-Request-ID`, `trace_id` и `span_id` в структурированный scope логов и заголовки ответа. |
| **Separated Health Probes (Liveness vs Readiness)** | `Endpoints/Health/GetLivenessEndpoint.cs`, `GetReadinessEndpoint.cs`, `Health/CatalogReadinessHealthChecks.cs` | Предотвращает K8s Restart Storm при кратковременном сбое БД. |
| **Dual-Mode Strangler Facade** | `Inject.cs` (`AddCatalogApi`) + `CatalogApiExtensions.cs` (`AddCatalogHttpApi`) | Позволяет хосту работать на целевом Polyglot Stack, сохраняя совместимость существующих Postgres-тестов. |

---

## Конструкции C# и внутреннее устройство .NET в этом хосте

1. **`ArrayPool<byte>.Shared` в `PooledChunkedReadStream`:** аренда и гарантированный возврат 32-килобайтных буферов в `try/catch` и `Dispose()` предотвращают аллокации в LOH и сокращают паузы Gen 2 GC при параллельных загрузках фотографий.
2. **`static`-лямбды Minimal API:** исключают случайный захват переменных в display-классы (ошибка компиляции при попытке захватить внешнее состояние).
3. **`options.AddServerHeader = false` в Kestrel:** убирает заголовок `Server: Kestrel` из всех HTTP-ответов (стандарт харденинга безопасности).
4. **`RouteHandlerOptions.ThrowOnBadRequest = true`:** заставляет Minimal API выбрасывать `BadHttpRequestException` при битом JSON / неверном типе query-параметра, чтобы `CatalogExceptionMiddleware` единообразно вернул контрактный `422 VALIDATION_ERROR` с именем поля (`field`).
5. **`[LoggerMessage]` (`CatalogApiLog`) и `CancellationTokenSource.CreateLinkedTokenSource` с `using`:** в readiness health checks связанный CTS ограничивает проверку БД 2 секундами и освобождается через `using`, предотвращая утечку регистраций в родительском токене.

---

## Антипаттерны, которые мы рассмотрели и осознанно НЕ взяли

| Антипаттерн | В чём скрытая опасность | Что используем вместо него |
|---|---|---|
| **`IFormFile` в K8s с `readOnlyRootFilesystem: true`** | Сброс файла > 64 КБ в `/tmp` роняет загрузку с `Read-only file system` и добавляет лишний дисковый I/O. | `MultipartReader` + `PooledChunkedReadStream` (32 КБ на `ArrayPool<byte>.Shared`). |
| **Один порт `Http1AndHttp2` без TLS** | Без ALPN gRPC-трафик на cleartext-порту не согласовывается и падает. | Явные порты Kestrel: `8080` (`Http1`) и `8081` (`Http2` h2c). |
| **Проверка БД внутри `/health/live`** | Кратковременный сбой SQL Server вызывает `CrashLoopBackOff` всех подов API одновременно. | `/health/live` — без зависимостей; проверки БД — только в `/health/ready` (`ReadyTag`). |
| **Запуск `Database.MigrateAsync()` при старте `Host.Api`** | Гонка DDL-блокировок между параллельными подами при rolling-update. | Выделенный `Host.Migrator` (Kubernetes Pre-Deploy Job). |
| **Доверие роли из JWT claims без обращения к `Identity`** | Разжалованный или заблокированный админ сохраняет права до истечения TTL токена. | `CatalogBearerHandler` берёт только `sub`; права проверяет `ProductAuthorizer` в HTTP и gRPC. |
| **Логирование 500 на `OperationCanceledException`, когда клиент закрыл вкладку** | Засоряет алерты и Sentry ложными ошибками сервера при штатной отмене запроса. | `catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)` → `context.Abort()` / `StatusCode.Cancelled`. |
