# ProductsFlow.TestSupport — Фабрики Testcontainers для интеграционных тестов

Общая тестовая библиотека платформы ProductsFlow. Централизует версионированные образы и фабрики контейнеров [Testcontainers for .NET](https://dotnet.testcontainers.org/) для всех 6 микросервисов (`Catalog`, `Identity`, `Inventory`, `Order`, `Payment`, `Support`).

---

## 1. Состав и образы контейнеров (`Containers/TestInfrastructure.cs`)

| Метод фабрики | Образ (зафиксированный тег) | Назначение |
| --- | --- | --- |
| `TestInfrastructure.MsSql()` | `mcr.microsoft.com/mssql/server:2022-CU16-ubuntu-22.04` | Write DB `Catalog` (`ProductsFlow.Catalog.Persistence.SqlServer`: Event Store, `UPDLOCK, READPAST` Outbox, `decimal(18,2)`) |
| `TestInfrastructure.PostgreSql(database)` | `postgres:18.0` | Выделенная Read-Model БД `Catalog` (`catalog_product_cards` + Dapper + `ON CONFLICT`) и основные БД остальных 5 сервисов |
| `TestInfrastructure.RabbitMq()` | `rabbitmq:4.1-management` | Топология AMQP, publisher confirms, Retry TTL-лестница и DLQ |
| `TestInfrastructure.Redis()` | `redis:8.2-alpine` | Кэш 1-й страницы поиска (`CachedProductSearchReader`) и fail-open проверки |

> **Зафиксированные теги без `:latest`:** пиннинг конкретных версий образов гарантирует воспроизводимость прогонов локально и в Jenkins CI — ночное обновление движка БД не сломает сборку внезапно.

---

## 2. Владение жизненным циклом и паттерн `ICollectionFixture<T>`

`TestInfrastructure.*()` возвращает **незапущенный** контейнер — вызывающая сторона сама управляет `StartAsync()` и `DisposeAsync()`.

### Почему нельзя запускать `MsSqlContainer` в каждом `[Fact]`
Холодный старт `mcr.microsoft.com/mssql/server` занимает 12–25 секунд и ~1 ГБ RAM. Запуск контейнера на каждый тест раздувает сьют из 20 тестов до 7+ минут.

### Рекомендуемый шаблон — `ICollectionFixture<T>` (см. `CatalogPolyglotFixture`)

```csharp
[CollectionDefinition(Name)]
public sealed class CatalogPolyglotCollection : ICollectionFixture<CatalogPolyglotFixture>
{
    public const string Name = "CatalogPolyglot";
}

public sealed class CatalogPolyglotFixture : IAsyncLifetime
{
    private readonly MsSqlContainer msSql = TestInfrastructure.MsSql();
    private readonly PostgreSqlContainer readModelPostgres = TestInfrastructure.PostgreSql("catalog_read_model_tests");

    public async Task InitializeAsync()
    {
        // Параллельный старт двух СУБД сокращает время прогрева до max(T_mssql, T_pg)
        await Task.WhenAll(msSql.StartAsync(), readModelPostgres.StartAsync());
        // Однократное применение EF Core миграций до запуска тестов
    }

    public async Task DisposeAsync()
    {
        await Task.WhenAll(msSql.DisposeAsync().AsTask(), readModelPostgres.DisposeAsync().AsTask());
    }
}
```

- **Изоляция данных между тестами внутри одного контейнера:** каждый тест создаёт сущности с уникальными `Guid` (`ProductId.New()`, `OwnerId.New()`) или отдельную схему/БД — тесты не мешают друг другу и могут идти подряд за миллисекунды.
- **Параллельный прогрев:** `Task.WhenAll(msSql.StartAsync(), postgres.StartAsync())` экономит 5–10 секунд на каждом прогоне сьюта.

---

## 3. Пирамида тестов в ProductsFlow

| Уровень | Где живёт | Docker | Назначение |
| --- | --- | --- | --- |
| **Unit & In-Memory Host Tests** | `services/<S>/tests/*.Tests`, `tests/ProductsFlow.Domains.Tests` | Не нужен | Доменные инварианты, CQRS + `FluentValidation` в `Application`, тонкие Kestrel Minimal API + gRPC, `ValidateOnBuild = true` всех хостов |
| **Architecture Tests** | `{Catalog,Order,Inventory,Identity}ArchitectureTests.cs` | Не нужен | Жёсткие границы сборок Clean Architecture, `sealed`, запрет `FluentValidation` и `Handle` в `Host.Api`, запрет `IHttpContextAccessor` и `Microsoft.AspNetCore` в чистых воркерах |
| **Polyglot Integration Tests** | `tests/ProductsFlow.Infrastructure.IntegrationTests` | Нужен | Реальные SQL-диалекты MS SQL Server (`UPDLOCK, READPAST`, коды `2601/2627`) и PostgreSQL (`ON CONFLICT`, Dapper `timestamptz → DateTimeOffset`), RabbitMQ, Redis |

---

## 4. Команды запуска

```bash
# Быстрые Unit + Architecture тесты + Cobertura coverage (без Docker)
dotnet test backend/ProductsFlow.sln -c Release --collect:"XPlat Code Coverage"

# Интеграционные тесты Catalog (MS SQL Server + PostgreSQL Read-Model, требуется Docker)
dotnet test backend/tests/ProductsFlow.Infrastructure.IntegrationTests -c Release \
  --filter "FullyQualifiedName~CatalogPolyglotPersistenceIntegrationTests"
```
