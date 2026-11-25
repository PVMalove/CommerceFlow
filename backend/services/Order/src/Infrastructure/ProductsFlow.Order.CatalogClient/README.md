# ProductsFlow.Order.CatalogClient — Типизированный HTTP-клиент Catalog

Изолированный адаптер запросов к сервису `Catalog` для получения авторитетных цен при `Checkout` (`src/Infrastructure/ProductsFlow.Order.CatalogClient`).

## Особенности реализации
- `OrderCatalogClientOptions` (секция `OrderCatalogClient`): строгая валидация абсолютного HTTP(S) `BaseAddress` без `UserInfo`, `Query` и `Fragment`, `TimeoutSeconds`, `MaxResponseContentBufferBytes` (по умолчанию 64 КБ), `PooledConnectionLifetimeSeconds` (по умолчанию 120 с для обновления DNS в Kubernetes через `SocketsHttpHandler`).
- `HttpCheckoutQuoteProvider : ICheckoutQuoteProvider` — запрашивает `/api/v1/products/{product_id}/quote?quantity=...`, пробрасывает Bearer-токен покупателя на конкретный запрос (без логирования токена/cookies), отключает редиректы и при любых сбоях транспорта/валидации возвращает единую ошибку `CATALOG_UNAVAILABLE`.
- Регистрация: `Inject.AddOrderCatalogClient(...)`.
