# ProductsFlow.Order.Host.Api — HTTP API хост микросервиса Order

Веб-хост ASP.NET Core (`mcr.microsoft.com/dotnet/aspnet:10.0`, порт `:8080`).

## Возможности
- **Composition Root (`Inject.cs`):** объединяет `Order.Application`, `Order.Persistence.Postgres`, `Order.CatalogClient`, `Order.Messaging.Kafka`, `MassTransitCheckoutTransactionFactory`, проверку JWT (Keycloak OIDC либо legacy Identity JWKS), модульные `IEndpoint` через `Scrutor`, `FluentValidation`, `RequestContextMiddleware` и `OrderExceptionMiddleware`.
- **Наблюдаемость:** `AddProductsFlowWebObservability` (OTLP gRPC + локальный Prometheus `GET /metrics` только внутри кластера) и `HostOptions.ShutdownTimeout = 20s`.
- **Health Probes:** `/health/live` (0 сетевых вызовов) и `/health/ready` (проверка PostgreSQL через `OrderPostgresReadinessHealthCheck` с тегом `"ready"`).
- **Изоляция:** не запускает миграции БД, не запускает `OrderSagaTimeoutWorker` и не содержит `IHttpContextAccessor`.
