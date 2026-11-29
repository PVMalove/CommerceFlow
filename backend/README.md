# Backend ProductsFlow (.NET) — Памятка и архитектурные подсказки

Этот файл — корневая шпаргалка по правилам, структуре и инженерным стандартам всей серверной части **ProductsFlow** (микросервисы `Catalog`, `Identity`, `Inventory`, `Order`, `Payment`, `Support` и общие библиотеки `libs/`).

> Сквозной интерактивный справочник с разбором внутренностей .NET (стек, куча, GC, JIT, многопоточность):
> [`_learning-catalog-dotnet/handbook.html`](../_learning-catalog-dotnet/handbook.html).  
> Учебный GitHub Pages сайт (`github.io`) по всей архитектуре и highload-практике ProductsFlow:
> [`site/index.html`](../site/index.html) (автодеплой через [`.github/workflows/pages.yml`](../.github/workflows/pages.yml)).

---

## 1. Карта директории `backend/`

```text
backend/
├── README.md                        # Ты здесь: общие правила и подсказки для всех сервисов
├── ProductsFlow.sln                 # Общее решение
├── global.json                      # Фиксация .NET SDK 10.0.403 (LTS, rollForward: latestPatch)
├── Directory.Build.props            # Единые свойства сборки: net10.0, Nullable, ImplicitUsings, CS1591
├── Directory.Packages.props         # Central Package Management (CPM + Transitive Pinning против CVE)
├── libs/                            # Платформенные библиотеки (НЕ зависят от конкретных сервисов!)
│   ├── ProductsFlow.Contracts.Grpc/         # Общий money.proto и wire-кодек google.rpc.Status (ErrorInfo + BadRequest)
│   ├── ProductsFlow.Kernel.Domain/          # DomainError, IDomainEvent, EventSourcedAggregate, Enumeration (Smart Enum)
│   ├── ProductsFlow.Kernel.Platform/        # CQRS-контракты, мост FluentValidation (Application), BFF-конверты, Cursor, Outbox/Inbox + Retention, EventSourcing, HTTP Resilience (Circuit Breaker + Backoff)
│   ├── ProductsFlow.Order.Contracts/        # Внешние wire-контракты распределённой саги Order <-> Inventory <-> Payment
│   ├── ProductsFlow.Persistence.Postgres/   # EF Core / Outbox (SKIP LOCKED) + Retention Pruner / Inbox / EventStore / SAVEPOINT для PostgreSQL
│   ├── ProductsFlow.Persistence.SqlServer/  # EF Core / Outbox (UPDLOCK, READPAST) + Retention Pruner / Inbox / EventStore для MS SQL Server (Catalog)
│   ├── ProductsFlow.Messaging.Kafka/        # Идемпотентный продюсер, DLQ, заголовки и OTel-спаны для Apache Kafka (Order, Inventory)
│   ├── ProductsFlow.Messaging.RabbitMq/     # Топология, publisher confirms, retry-лестница, DLQ (Catalog, Identity, Support)
│   ├── ProductsFlow.Security.Identity/      # Верификация JWT по OIDC/JWKS (Keycloak + legacy Identity)
│   ├── ProductsFlow.Observability.Core/     # OpenTelemetry (Traces/Metrics/Logs OTLP gRPC + JSON Console) + OutboxRetentionCleanupService + ShutdownTimeout для worker/job-хостов (dotnet/runtime:10.0)
│   ├── ProductsFlow.Observability/          # Веб-наблюдаемость (ASP.NET Core, /metrics, RequestContextMiddleware) + WebHardening (ForwardedHeaders, Brotli/Gzip, дифференцированный Rate Limiting, HTTP ETag/Cache-Control)
│   └── ProductsFlow.TestSupport/            # Testcontainers фабрики (MS SQL Server, PostgreSQL, RabbitMQ, Redis) для интеграционных тестов
├── loadtests/k6/                    # Нагрузочные сценарии k6 (smoke/load/stress) и SLO-гейты для 5 сервисов и Storefront
├── observability/                   # Единый Grafana RED/USE + SLO дашборд и документация по PrometheusRule
├── services/                        # Независимые микросервисы (НЕ ссылаются на проекты друг друга! 5 из 6 перенесены + Storefront, Payment на паузе)
│   ├── Storefront/                  # [Витрина Web/iOS] 1 хост (`storefront-api`): /api/web/v1 (OIDC PKCE + __Host-pf_session + CSRF) и /api/ios/v1 (Bearer JWT), gRPC, Redis, Keycloak Token Exchange V2
│   ├── Catalog/                     # [Перенесён — эталон] 6 хостов: MS SQL Server (ES) + PostgreSQL Read-Model + OpenSearch + Redis + MinIO + RabbitMQ + gRPC CatalogReadService (:8081)
│   ├── Order/                       # [Перенесён] 4 хоста: PostgreSQL (primary + read-replica) + MassTransit Saga + Apache Kafka + gRPC OrderCustomerService (:8081) + batch gRPC CatalogClient
│   ├── Inventory/                   # [Перенесён] 5 хостов: PostgreSQL (Write DB) + MongoDB (Read-Model) + Apache Kafka + MassTransit Saga
│   ├── Identity/                    # [Перенесён] 4 хоста: PostgreSQL (primary + read-replica + LISTEN/NOTIFY cache invalidation) + Keycloak Admin + RabbitMQ + gRPC IdentityProfileService (:8081)
│   ├── Support/                     # [Перенесён] 5 хостов: PostgreSQL (primary + read-replica + Webhook queue) + MinIO + Whisper + Redis + RabbitMQ + Telegram
│   └── Payment/                     # [На паузе] Ожидает переноса на 3-зонную архитектуру (PostgreSQL + PSP)
└── tests/                           # Межсервисные и общие инфраструктурные тесты
```

---

## 2. Типовая структура микросервиса (эталон `Catalog`)

Каждый микросервис делится на **3 зоны** (`Core/`, `Infrastructure/`, `Hosts/`):

```text
services/<Service>/
├── README.md                                        # Контракты сервиса, запуск, переменные окружения
├── Dockerfile                                       # Multi-stage сборка 6 образов хостов (--target)
├── k8s/                                             # Базовые манифесты Kubernetes (Deployment/Service/Ingress/Job) + README.md
├── helm/                                            # Helm chart + ArgoCD Applications (dev/prod, PreSync миграции) + README.md
├── ci/                                              # Jenkinsfile (Declarative Pipeline) + README.md
├── src/
│   ├── Core/
│   │   ├── ProductsFlow.<Service>.Domain/           # Чистый домен (0 инфраструктурных NuGet)
│   │   ├── ProductsFlow.<Service>.Contracts/        # Внешние wire-контракты: AMQP Events, gRPC .proto, HTTP DTO
│   │   └── ProductsFlow.<Service>.Application/      # CQRS-сценарии (Handlers), порты (интерфейсы), валидация
│   ├── Infrastructure/
│   │   ├── ProductsFlow.<Service>.Persistence.<Db>/ # EF Core DbContext, Configurations, Migrations, Repositories
│   │   ├── ProductsFlow.<Service>.ReadModel.<Db>/   # (если нужен) Выделенная Read-Model БД (Catalog: PostgreSQL + Dapper; Inventory: MongoDB NoSQL)
│   │   ├── ProductsFlow.<Service>.Search/           # (если нужен) OpenSearch + Redis Cache Decorator
│   │   ├── ProductsFlow.<Service>.Storage/          # (если нужен) MinIO / S3 клиент + presigned URLs
│   │   └── ProductsFlow.<Service>.IdentityClient/   # (если нужен) Typed HttpClient к Identity
│   └── Hosts/                                       # Независимые хосты (свой ThreadPool, GC и HPA в Kubernetes)
│       ├── ProductsFlow.<Service>.Host.Api/         # HTTP/1.1 :8080 (IEndpoint + MultipartReader) + gRPC HTTP/2 :8081
│       ├── ProductsFlow.<Service>.Host.Migrator/    # Отдельный K8s Job: миграции БД, bootstrap S3, zero-downtime reindex
│       ├── ProductsFlow.<Service>.Host.OwnerWorker/ # RabbitMQ user.*.v1 → owner_read_model (write DB)
│       ├── ProductsFlow.<Service>.Host.OutboxWorker/# Outbox Poller → RabbitMQ (publisher confirms)
│       ├── ProductsFlow.<Service>.Host.SearchWorker/# RabbitMQ product.*.v2 + user.*.v1 → OpenSearch
│       └── ProductsFlow.<Service>.Host.ReadModelWorker/ # RabbitMQ (4 сервиса) → PostgreSQL Read-Model БД
└── tests/
    ├── ProductsFlow.<Service>.Domain.Tests/
    ├── ProductsFlow.<Service>.Application.Tests/
    └── ProductsFlow.<Service>.Integration.Tests/
```

### Жёсткие правила зависимостей (Dependency Inversion)
1. **`Domain`** зависит только от `ProductsFlow.Kernel.Domain` (и `CSharpFunctionalExtensions`). Никаких ссылок на EF Core, ASP.NET Core, RabbitMQ, JSON, gRPC или DI.
2. **`Contracts`** НЕ ссылается на `Domain`. Это чистый внешний wire-контракт (AMQP-события, `.proto` для gRPC, публичные DTO), который могут безопасно подключать другие сервисы (например, `Order` → `Catalog.Contracts`).
3. **`Application`** ссылается только на `Domain`, `Contracts` и `Kernel.Platform`. **Никогда не ссылается на `Infrastructure`!** Все внешние зависимости объявляются через интерфейсы-порты.
4. **`Infrastructure.*`** ссылается на `Application` и `Domain` и реализует их порты.
5. **`Hosts/*`** — Composition Root. Только здесь собираются DI-регистрации через `Inject.cs` и маппятся эндпоинты/консьюмеры.
6. **Между сервисами** запрещены ссылки на чужие `Domain`, `Application`, `Infrastructure` и `DbContext`. Интеграция — только через `*.Contracts` (AMQP / gRPC / HTTP).

---

## 3. Единые правила кода и именования

### 3.1. Асинхронность (`Async`) и `CancellationToken`

| Сценарий | Суффикс `Async` | Сигнатура `CancellationToken` | Пример |
| --- | --- | --- | --- |
| Репозитории, клиенты, I/O-сервисы | **Обязателен** (`*Async`) | Последний, **`= default`** | `GetByIdAsync(ProductId id, CancellationToken cancellationToken = default)` |
| CQRS Handlers (`ICommandHandler`, `IQueryHandler`) | **Без `Async`** (`Handle`) | Последний, **обязательный** (без `= default`) | `Handle(CreateProductCommand command, CancellationToken cancellationToken)` |
| MassTransit / RabbitMQ Consumers | **Без `Async`** (`Consume`) | По контракту транспорта | `Consume(ConsumeContext<...> context)` |
| HTTP Endpoints / Controllers / gRPC | **Без `Async`** | Из `HttpContext.RequestAborted` / `ServerCallContext.CancellationToken` | `CreateProduct(...)`, `GetById(...)` |

> **Запрещено сокращать `CancellationToken` до `ct`!** Всегда используй полное имя `cancellationToken`.

### 3.2. Стиль и организация файлов
- **1 публичный тип = 1 файл** с точным совпадением имени.
- **File-scoped namespaces**, соответствующие структуре папок.
- **Приватные поля** — `camelCase` **без префикса `_`** (проверяется [`.editorconfig`](../.editorconfig)).
- **Классы по умолчанию `sealed`** — помогает RyuJIT выполнять девиртуализацию и инлайнинг (Dynamic PGO).
- **XML-документация на русском** обязательна для всех `public`/`protected` типов и членов (`CS1591` = ошибка сборки).
- **Ожидаемые бизнес-ошибки** возвращаются через `Result<T, DomainError>` / `UnitResult<DomainError>` и именованные фабрики ошибок (`ProductErrors.AlreadyActive()`), а не через `throw`.

---

## 4. DI, CQRS и Конфигурация

### 4.1. Регистрация зависимостей — файл `Inject.cs`
В каждом слое/адаптере класс DI-регистраций называется **`Inject.cs`** (не `DependencyInjection.cs`):

```csharp
namespace ProductsFlow.Catalog.Application;

/// <summary>
/// Регистрирует прикладные сценарии и сервисы Catalog в DI-контейнере.
/// </summary>
public static class Inject
{
    public static IServiceCollection AddCatalogApplication(this IServiceCollection services)
    {
        // Регистрация конкретных хендлеров и сервисов
        return services;
    }
}
```

### 4.2. CQRS без `MediatR` + декораторы через `Scrutor`
Мы **не используем `MediatR`** внутри микросервисов:
- `ISender.Send(...)` на каждый вызов делает lookup в `ConcurrentDictionary<Type, ...>`, резолвит сервисы через `IServiceProvider` и аллоцирует цепочку делегатов `RequestHandlerDelegate`.
- Вместо этого внедряем явные обработчики (`ICommandHandler<TCommand, TResult>` / `IQueryHandler<TQuery, TResult>` или конкретный `sealed`-класс) напрямую в `IEndpoint` / gRPC-сервис.
- Сквозные задачи (кэширование, логирование, метрики) подключаем декларативно через **`Scrutor`** внутри `Inject.cs`:
  ```csharp
  services.AddScoped<IProductSearch, OpenSearchProductSearch>();
  services.Decorate<IProductSearch, CachedProductSearch>(); // Scrutor: без ручного new и без MediatR!
  ```
  *Под капотом Scrutor* подменяет `ServiceDescriptor` на этапе **старта контейнера** (1 раз при сборке DI!), поэтому в рантайме вызов декоратора стоит ровно столько же, сколько обычный DI-конструктор (0 лишних словарей и рефлексии на HTTP-запрос!).

### 4.3. Конфигурация через `IOptionsMonitor<T>` (Singleton)
Используем `IOptionsMonitor<T>` (а **не** `IOptionsSnapshot<T>`, который перебиндивает конфиг через рефлексию на каждый HTTP-запрос!):

```csharp
// IOptionsMonitor<T> (Singleton): кэширует текущий объект и пересоздаёт его
// только в момент реального изменения файла/секрета. Идеально для hot-reload без штрафа на каждый запрос.
public sealed class CatalogSearchOptions
{
    public const string SectionName = "CatalogSearch";

    [Required, Url]
    public required string OpenSearchUrl { get; init; }

    [Range(1, 3600)]
    public int FirstPageCacheTtlSeconds { get; init; } = 60;
}

// В Inject.cs:
services.AddOptions<CatalogSearchOptions>()
    .BindConfiguration(CatalogSearchOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();
```

### 4.4. Тонкие REPR-эндпоинты и валидация в CQRS-пайплайне `Application`
- **Вся валидация команд и запросов живёт строго в `Core/<Service>.Application`:** `Singleton`-валидаторы `FluentValidation` (`MustBeValueObject` / `WithDomainError` из `ProductsFlow.Kernel.Platform`) автоматически исполняются в `Validation*HandlerDecorator` внутри 3-слойного конвейера `Scrutor` (`Logging → Metrics → Validation → Handler`) — единая точка проверки для HTTP, gRPC, воркеров и тестов.
- **Тонкие `Host.Api` эндпоинты:** каждый `IEndpoint` — `sealed`-класс с единственным методом `MapEndpoint` и inline `static async` лямбдой (без методов `Handle`, без `IHttpContextAccessor`, без `FluentValidation` и `*RequestValidator` в `Host.Api`). Эндпоинт только маппит HTTP-вход в `Command`/`Query`, вызывает `handler.Handle(...)` и переводит `Result` в HTTP-конверт (`400` для `ErrorType.Validation`, `422` для транспортных ошибок привязки JSON/GUID).
- Соблюдение этих правил автоматически контролируется архитектурными тестами (`CatalogArchitectureTests`, `OrderArchitectureTests`, `InventoryArchitectureTests`, `IdentityArchitectureTests`, `SupportArchitectureTests`).

### 4.5. Highload-фундамент платформы (P0–P4)
- **Web Hardening (`ProductsFlow.Observability.Hardening`):** во всех 5 `Host.Api` включены `ForwardedHeadersMiddleware` (`X-Forwarded-For` с доверенными RFC 1918 сетями и `ForwardLimit = 1`), Brotli/Gzip сжатие, глобальный per-IP Rate Limiter и дифференцированные политики (`strict-write`, `search`, `upload`, `webhook`), а также `HttpCacheHeaders` (`Cache-Control`, `ETag`, `304 Not Modified`) на публичных GET-эндпоинтах `Catalog` и `Inventory`.
- **HTTP Resilience (`ProductsFlow.Kernel.Platform.Resilience`):** все межсервисные HTTP-клиенты защищены Circuit Breaker + Exponential Backoff с Full Jitter (`ProductsFlowHttpResilienceHandler`).
- **Read-Replicas (R/W split):** `Identity`, `Order` и `Support` поддерживают опциональную `ReadOnlyConnectionString` с безопасным fallback на primary.
- **Retention/Pruning (`OutboxRetentionCleanupService`):** все outbox-воркеры и `Support.Host.TelegramWorker` периодически батчами (`LIMIT 1000`, `FOR UPDATE SKIP LOCKED` / `ROWLOCK, READPAST`) очищают обработанные записи старше `OutboxRetention:RetentionDays` (по умолчанию 7 дней).
- **Отчёты и Runbook выкатки:** см. `docs/refactoring/` (`highload-refactoring-p0-p1-report.md`, `p2`, `p3`, `p4` и `production-rollout-checklist.md`).

---

## 5. Шпаргалка по памяти, GC и производительности (.NET)

- **Не захватывай переменные в лямбдах hot-path** (Minimal API endpoints, Result→HTTP мапперы): используй `static async (...) => ...` и ветвление `if (result.IsFailure)` вместо делегатов `Match(onSuccess, onFailure)` — экономишь аллокацию `DisplayClass` + `Func<>` в Gen 0 на каждый запрос.
- **Следи за DI-лайфтаймами:** никогда не инжекти `Scoped` (`DbContext`) в `Singleton` (Captive Dependency → утечка в Gen 2); никогда не резолви `IDisposable` `Transient` из root-провайдера.
- **Не держи открытую транзакцию БД на время HTTP-вызова к другому сервису:** за время ожидания сети объекты переживут Gen 0 и попадут в Gen 1/Gen 2, а соединение БД будет простаивать занятым.
- **LOH (>= 85 KB):** загрузку файлов/изображений в MinIO/S3 веди строго через `Stream` / `ArrayPool<byte>`, не читай весь файл в `byte[]` целиком.
- **Отдельные процессы хостов:** API, Workers и Migrator запускаются отдельными процессами/подами — так фоновый всплеск сообщений RabbitMQ не создаёт GC-паузы и ThreadPool starvation для HTTP/gRPC-запросов.

---

## 6. Базовые команды проверки

> Убедись, что в `PATH` используется установленный SDK из `~/.dotnet` (а не системный .NET 8 из `/usr/bin/dotnet`).

```bash
export DOTNET_ROOT="$HOME/.dotnet"
export PATH="$DOTNET_ROOT:$PATH"

# Сборка и юнит-тесты со строгой проверкой XML-документации
dotnet test backend/ProductsFlow.sln -c Release -p:GenerateDocumentationFile=true -warnaserror

# Интеграционные тесты (требуется Docker)
dotnet test backend/tests/ProductsFlow.Infrastructure.IntegrationTests -c Release -p:GenerateDocumentationFile=true -warnaserror
```
