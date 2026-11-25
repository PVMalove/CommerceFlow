# ProductsFlow.Order.Host.Api — HTTP API хост микросервиса Order

Веб-хост ASP.NET Core (`.NET 10 LTS`, `mcr.microsoft.com/dotnet/aspnet:10.0`, порт `:8080`, `AddServerHeader = false`). Построен на **Minimal API + REPR (`IEndpoint` + `Scrutor`)** с нулевыми контроллерами MVC и нулевым использованием `IHttpContextAccessor`.

## Структура слоя

```text
ProductsFlow.Order.Host.Api/
├── Program.cs                                     # Kestrel (:8080, HTTP/1.1, без Server-заголовка) -> AddOrderApi -> MapOrderApi
├── Inject.cs                                      # Composition Root: Application (Checkout/Cart/Orders) + Postgres + CatalogClient + Kafka + Auth + OTel
├── OrderApiOptions.cs                             # Валидируемые параметры хоста (ValidateDataAnnotations + ValidateOnStart)
├── Authentication/
│   ├── OrderBearerHandler.cs                      # Проверка Bearer JWT (Keycloak OIDC / Identity JWKS), запись IOrderActorFeature
│   ├── IOrderActorFeature.cs                      # O(1) хранение (Actor, BearerToken) в HttpContext.Features
│   ├── OrderActorAccessor.cs                      # Статическое извлечение участника без IHttpContextAccessor
│   └── AuthenticatedOrderActor.cs                 # readonly record struct + BindAsync (0 аллокаций Task!)
├── Filters/
│   └── ValidationEndpointFilterExtensions.cs      # WithRequestValidation<TRequest>() через AddEndpointFilterFactory (O(1) на запрос)
├── Http/
│   ├── OrderHttpResults.cs                        # Единые конверты ApiResponse<T> / ErrorResponse, безопасный InvalidRequest (422)
│   ├── OrderResultExtensions.cs                   # MatchOk / MatchCreated / MatchUnit
│   ├── OrderExceptionMiddleware.cs                # Безопасный 422 / 4xx / 500 без утечки стеков и токенов
│   └── OrderApiLog.cs                             # LoggerMessage.Define EventId 7001
├── Health/
│   └── OrderPostgresReadinessHealthCheck.cs       # Проверка доступности PostgreSQL с тегом "ready"
└── Endpoints/                                     # 9 модульных REPR IEndpoint (авто-сканируются через Scrutor)
    ├── Health/                                    # GET /health/live, GET /health/ready
    ├── Cart/                                      # GET /api/v1/cart, POST /api/v1/cart/lines, PUT/DELETE /api/v1/cart/lines/{cartLineId}
    └── Orders/                                    # POST /api/v1/orders/checkout, GET /api/v1/orders/{orderId}, POST /api/v1/orders/{orderId}/cancel
```

## Карта HTTP-маршрутов (9 `IEndpoint`)

| Метод и путь | Эндпоинт | Авторизация | Валидация / Статусы |
|---|---|---|---|
| `GET /health/live` | `GetLivenessEndpoint` | `AllowAnonymous` | `200 OK` (0 сетевых вызовов, защита от Restart Storm) |
| `GET /health/ready` | `GetReadinessEndpoint` | `AllowAnonymous` | `200 OK` / `503` (только тег `"ready"` → PostgreSQL) |
| `GET /api/v1/cart` | `GetCartEndpoint` | Bearer JWT | `200 OK` (`ApiResponse<CartView>`), `401` |
| `POST /api/v1/cart/lines` | `AddCartLineEndpoint` | Bearer JWT | `WithRequestValidation`, `200 OK`, `401`, `409`, `422` |
| `PUT /api/v1/cart/lines/{cartLineId}` | `UpdateCartLineQuantityEndpoint` | Bearer JWT | `WithRequestValidation`, `200 OK`, `401`, `404`, `409`, `422` |
| `DELETE /api/v1/cart/lines/{cartLineId}` | `RemoveCartLineEndpoint` | Bearer JWT | `200 OK` (`data: null`), `401`, `404`, `409`, `422` |
| `POST /api/v1/orders/checkout` | `CheckoutEndpoint` | Bearer JWT + `Idempotency-Key` | `WithRequestValidation`, `201 Created`, `401`, `409`, `422`, `503` |
| `GET /api/v1/orders/{orderId}` | `GetOrderEndpoint` | Bearer JWT (Owner/Admin) | `200 OK`, `401`, `403`, `404`, `422` |
| `POST /api/v1/orders/{orderId}/cancel` | `CancelOrderEndpoint` | Bearer JWT (Owner/Admin) | `200 OK`, `401`, `403`, `404`, `409` (Pivot), `422` |

## Ключевые инженерные решения .NET 10

1. **Zero-allocation `AuthenticatedOrderActor` вместо `IHttpContextAccessor`:**
   - `OrderBearerHandler` один раз проверяет JWT и кладёт `(Actor, BearerToken)` в `HttpContext.Features` (`IOrderActorFeature`).
   - Параметр эндпоинта `AuthenticatedOrderActor` (`readonly record struct`) реализует `static ValueTask<AuthenticatedOrderActor> BindAsync(HttpContext)` — скомпилированный Minimal API делегат вызывает его напрямую без `AsyncLocal<T>` (запрет `IHttpContextAccessor` закреплён в `OrderArchitectureTests.HostApiDoesNotUseIHttpContextAccessor`).
2. **O(1)-фильтр валидации через `AddEndpointFilterFactory`:**
   - `WithRequestValidation<TRequest>()` вычисляет индекс параметра и резолвит `Singleton` `IValidator<TRequest>` **один раз при старте маршрута** — на горячем пути 0 рефлексии, 0 LINQ и мгновенный `422 VALIDATION_ERROR` до входа в Application и PostgreSQL.
3. **Единый `snake_case` JSON-контракт и безопасный `BadHttpRequestException`:**
   - `JsonNamingPolicy.SnakeCaseLower` + `JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower)` сериализуют статусы (`"pending"`, `"cancelled"`) и этапы саги (`"awaiting_reservation"`) консистентно с БД.
   - `RouteHandlerOptions.ThrowOnBadRequest = true` + `OrderExceptionMiddleware` превращают битые GUID маршрута (`orderId`, `cartLineId`) и неверные типы JSON в структурированный `422 VALIDATION_ERROR` без утечки текста исключений.
4. **Изоляция хоста и наблюдаемость:**
   - `Host.Api` не запускает миграции БД, не запускает `OrderSagaTimeoutWorker` и не регистрирует `PostgresSagaOutboxPublisher` (использует единый `NpgsqlDataSource` из `Order.Persistence.Postgres`).
   - Подключён `AddProductsFlowWebObservability` с метриками `OrderApplicationMetrics.MeterName` (`order.cqrs.requests`, `order.cqrs.duration_ms`), OTLP gRPC и локальным `/metrics`.
