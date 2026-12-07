# Питч о работе в лизинговой ERP и 15 слов-крючков

Готовый рассказ о коммерческом опыте в лизинговой компании, карта из 15 технических крючков и структурированный разбор каждого крючка по схеме: механика под капотом, кейс в лизинге, компромисс и отказ узла.

## 1. Рассказ о работе в лизинговой компании (готовый питч)

> «Следующий большой этап: развитие корпоративной ERP-системы в лизинговой компании. Там я отвечал за бизнес-логику договоров, расчёты и проверку контрагентов, а также за поэтапный перенос функциональности из legacy на VB6 в современный **ASP.NET Core Web API** с применением **DDD**, **Clean Architecture** и **CQRS**.
>
> Наружу кабинет менеджера работал через **BFF** и версионированный REST API с **Redis** для сессий и кэша. Внутри сервисы общались по **gRPC** с авторизацией через **Keycloak Token Exchange** и барьерами устойчивости: **Rate Limiting**, **Bulkhead** и **Circuit Breaker**.
>
> Асинхронные потоки мы разделили по задачам. Оркестрация команд оформления сделки шла через **RabbitMQ** и **MassTransit Saga**, а публикация статусных событий для аналитики и доски договоров работала через **Apache Kafka**.
>
> В части данных и надёжности могу подробно разобрать три инженерные задачи:
> 1. Защиту оформления сделки от дублей и гонок в **PostgreSQL** через трёхфазный сценарий, **Transactional Outbox / Inbox** и сагу.
> 2. Хранение истории цен и каталога техники в **MS SQL Server** поверх **Event Sourcing**, устранение проблемы **N+1** и оптимизацию **T-SQL**.
> 3. Внедрение сквозной наблюдаемости на стеке **Grafana** (OpenTelemetry, Prometheus, Loki, Tempo) и автоматизацию тестирования на **xUnit** и **Testcontainers** в CI/CD».

> **Главная ошибка:** набросать в питче громкие технологии (Kafka, gRPC, Event Sourcing, Redis) и посыпаться на первом уточняющем вопросе про отказ узла или компромисс. За каждым из 15 крючков ниже должны стоять конкретная механика под капотом, измеримый кейс и честная цена решения.

## 2. Карта 15 слов-крючков

| № | Крючок в питче | Подробный конспект в Базе знаний |
| --- | --- | --- |
| 1 | Миграция с VB6 на .NET Core / .NET 10 (Strangler Fig) | `migration-strangler-fig-shadow-run.md` |
| 2 | ASP.NET Core Web API, REST, BFF и версионирование | `security-keycloak-token-exchange-middleware.md` |
| 3 | DDD, Clean Architecture и SOLID | `ddd-grpc-redis-testing-cicd.md` |
| 4 | CQRS и Event Sourcing | `databases-postgresql-vacuum-sharding-mssql.md` |
| 5 | Keycloak Token Exchange (RFC 8693) и OIDC PKCE | `security-keycloak-token-exchange-middleware.md` |
| 6 | gRPC, Protobuf и Service Discovery в Kubernetes | `ddd-grpc-redis-testing-cicd.md` |
| 7 | PostgreSQL: MVCC, блокировки, частичные индексы и 3-фазный сценарий | `saga-checkout-optimistic-concurrency.md` |
| 8 | MS SQL Server: T-SQL, RCSI, N+1, покрывающие индексы, EF Core vs Dapper | `databases-postgresql-vacuum-sharding-mssql.md` |
| 9 | Transactional Outbox / Inbox и Leased Outbox | `outbox-inbox-idempotency-brokers.md` |
| 10 | RabbitMQ, MassTransit и Saga (оркестрация и Pivot) | `saga-checkout-optimistic-concurrency.md` |
| 11 | Apache Kafka (партиции, ключи, Consumer Groups, коммит оффсетов) | `outbox-inbox-idempotency-brokers.md` |
| 12 | Redis: Cache-Aside, Single-Flight, Pub/Sub + WebSocket | `ddd-grpc-redis-testing-cicd.md` |
| 13 | Отказоустойчивость: Rate Limiter, Bulkhead, Circuit Breaker, Retry Budget | `resilience-rate-limiter-bulkhead-circuit-breaker.md` |
| 14 | Наблюдаемость: OpenTelemetry, Prometheus, Loki, Tempo (стек Grafana) | `observability-opentelemetry-grafana-stack.md` |
| 15 | Тестирование и поставка: xUnit, Testcontainers, k6, Jenkins, GitOps | `ddd-grpc-redis-testing-cicd.md` |

## 3. Теоретический разбор по каждому крючку

### 3.1. Миграция с VB6 на .NET (.NET Core / .NET 10, Strangler Fig)

- **Механика под капотом.** Классический .NET Framework жёстко привязан к Windows, IIS и COM-компонентам. Современный .NET представляет собой модульный кроссплатформенный рантайм с сервером Kestrel, типами без аллокаций (`Span<T>`), оптимизированным GC (Server GC + DATAS) и встроенным DI-контейнером. Legacy-систему переносят по паттерну **Strangler Fig**: перед монолитом ставят фасад и жёстко фиксируют контракты (форматы данных, ошибки, банковское округление `MidpointRounding`, високосные даты).
- **Как применялось в лизинге.** Мы выносили расчёт графиков платежей, начисление пеней и скоринг контрагентов из VB6 в C#-сервисы. Параллельный расчёт (shadow-сверку) гоняли на реальных договорах до сходимости «в копейку», временно сохраняя адаптер совместимости.
- **Компромисс и отказ.** Двойной прогон удваивает вычислительные расходы и заставляет поддерживать временные адаптеры между COM/VB6 и новыми сервисами.

### 3.2. ASP.NET Core Web API, REST, BFF и версионирование

- **Механика под капотом.** HTTP-запрос проходит конвейер Middleware по порядку: `ForwardedHeaders`, `ExceptionHandler`, `Auth`, `RateLimiter`, `Routing`, `Endpoint`. Любой middleware может выполнить short-circuit. Несовместимые breaking changes выносят в новые версии маршрутов (от `v1` к `v2`), а опциональные поля сохраняют обратную совместимость. Паттерн **BFF (Backend for Frontend)** изолирует Web-сессии (cookie и CSRF), агрегирует ответы и фильтрует внутренние ошибки по белому списку.
- **Как применялось в лизинге.** Через BFF и версионированный REST API работал кабинет менеджера: черновики, согласование и подтверждение сделки с оптимистичной проверкой `expectedVersion`.
- **Компромисс и отказ.** BFF добавляет лишний сетевой хоп и требует отдельной поддержки и деплоя под каждый тип клиента.

### 3.3. DDD, Clean Architecture и SOLID

- **Механика под капотом.** В DDD Bounded Context задаёт границы модели, а агрегат определяет границу одной локальной ACID-транзакции. Кросс-агрегатные инварианты согласуют через саги или ограничения БД. Clean Architecture направляет зависимости строго внутрь: от `Infrastructure` к `Application` и далее к `Domain`. Опция `ValidateOnBuild` (проверить зависимости при сборке контейнера: OnBuild фиксирует принцип fail-fast на старте, а не при первом запросе) ловит Captive Dependency, `Scrutor` подключает декораторы, `FluentValidation` проверяет команды, а доменные методы возвращают `Result` вместо тяжёлых исключений.
- **Как применялось в лизинге.** Мы разделили агрегат Сделки (финансовые условия, график) и агрегат Резерва (инвариант `1 VIN = 1 активная бронь`), убрав гонку двух менеджеров за один автомобиль. Расчётные профили графиков подключались через `Strategy` (OCP и LSP).
- **Компромисс и отказ.** Разделение агрегатов исключает одну общую SQL-транзакцию и требует распределённых компенсаций.

### 3.4. CQRS и Event Sourcing

- **Механика под капотом.** CQRS разделяет команды (проверка инвариантов, транзакционная запись) и запросы (быстрое чтение из денормализованных проекций) и работает даже без Event Sourcing. Event Sourcing заменяет хранение текущего снимка append-only журналом событий с оптимистической блокировкой по `expected_version` (версия корзины: монотонный счётчик для оптимистической проверки, что состав корзины не изменился до Checkout). Snapshots ускоряют гидратацию длинных потоков.
- **Как применялось в лизинге.** Доска договоров и каталог читали денормализованные проекции. Историю цен и комплектаций техники хранили через Event Sourcing в MS SQL Server с проекциями в PostgreSQL и OpenSearch. При подтверждении сделки сервис всегда перепроверял цену у владельца каталога.
- **Компромисс и отказ.** Проекции неизбежно дают eventual consistency, а схемы старых событий требуют эволюции (upcasting).

### 3.5. Безопасность: Keycloak, OIDC PKCE и Token Exchange (RFC 8693)

- **Механика под капотом.** Браузер проходит вход через OIDC Authorization Code и PKCE (S256) на уровне BFF. BFF хранит зашифрованную сессию (`AES-256-GCM`) в Redis и выдаёт браузеру cookie `HttpOnly; Secure; SameSite=Lax`, не пуская JWT в JavaScript. Между сервисами работает Keycloak Token Exchange: сервис обменивает входящий токен на новый с узкой аудиторией (`audience`), закрывая атаку Confused Deputy. Токен подтверждает AuthN, а права на конкретный `DealId` (идентификатор сделки или брони: явное имя сущности перед Id предотвращает перепутывание двух Guid-параметров местами) проверяет целевой сервис.
- **Как применялось в лизинге.** В цепочке вызовов от BFF к Deal API и Catalog API токены обменивались через Single-Flight кэш по SHA-256 хешу. При увольнении сотрудника система чистила сессии в Redis и сбрасывала кэш прав через PostgreSQL `LISTEN/NOTIFY`.
- **Компромисс и отказ.** Частый Token Exchange нагружает Keycloak, поэтому обязателен локальный кэш валидации и обмена токенов.

### 3.6. gRPC, Protobuf и Service Discovery в Kubernetes

- **Механика под капотом.** gRPC обеспечивает бинарную сериализацию Protobuf поверх HTTP/2 с мультиплексированием и сквозным пробросом `Deadline` и `CancellationToken` (токен отмены: разделение на `Source`, который командует отменой, и `Token`, который только слушает сигнал, защищает вызывающий код). Удалённые поля в `.proto` объявляют через `reserved`. В Kubernetes L4 ClusterIP приклеивает долгоживущее HTTP/2-соединение к одному Pod, поэтому нужна L7-балансировка (Envoy или Service Mesh) либо клиентская балансировка через Headless Service.
- **Как применялось в лизинге.** Сервис сделок вызывал каталог синхронно (`GetCheckoutQuotesBatch`) с жёстким deadline и структурированными ошибками `google.rpc.Status` (стандартный контейнер богатых ошибок в gRPC, аналог RFC 9457 для HTTP: передаёт машиночитаемые детали вместо произвольных строк).
- **Компромисс и отказ.** Отлаживать бинарный трафик сложнее, чем JSON, а без L7 или клиентской балансировки TCP-сессии залипают на одном инстансе.

### 3.7. PostgreSQL: MVCC, блокировки, частичные индексы и 3-фазный сценарий

- **Механика под капотом.** MVCC версионирует строки и не блокирует чтение записью. При `Read Committed` инварианты защищают условным `UPDATE ... WHERE version = @v`, блокировками `SELECT ... FOR UPDATE` (в едином порядке ID против deadlock) или частичными уникальными индексами. По закону Литтла удержание SQL-транзакции на время сетевого I/O (150 мс вместо 3 мс) увеличивает занятость пула в 50 раз.
- **Как применялось в лизинге.** Подтверждение сделки разбили на три фазы: чтение черновика, gRPC-запрос цен вне SQL-транзакции и короткая транзакция с проверкой версии, записью `Idempotency-Key` (HMAC-отпечаток), сделки и Outbox. От двойного резерва защищал частичный уникальный индекс по `asset_id`.
- **Компромисс и отказ.** При параллельной правке второй клиент получает `409 Conflict`, а право на актив оформляется асинхронно через сагу.

### 3.8. MS SQL Server: T-SQL, RCSI, EF Core vs Dapper, покрывающие индексы

- **Механика под капотом.** Диагностика строится на Actual Execution Plan, `SET STATISTICS IO, TIME ON`, расхождении Estimated и Actual rows (parameter sniffing и статистика) и поиске `Key Lookup`. Покрывающие индексы с `INCLUDE` убирают `Key Lookup`. `RCSI` даёт неблокирующее чтение через `tempdb`, но не защищает от гонки двух записей. EF Core берёт на себя агрегаты и миграции, а Dapper закрывает тяжёлые и пакетные выборки.
- **Как применялось в лизинге.** Мы убрали N+1 при расчёте графика на парк из 30-40 машин, заменив цикл одиночных запросов на пакетный `WHERE id IN (...)` с покрывающим индексом.
- **Компромисс и отказ.** Колонки в `INCLUDE` увеличивают размер индекса и замедляют `INSERT` и `UPDATE`.

### 3.9. Transactional Outbox / Inbox и Leased Outbox

- **Механика под капотом.** Паттерн решает проблему Dual-Write: бизнес-сущность и запись события фиксируются в одной локальной SQL-транзакции. В Leased Outbox воркеры конкурентно забирают пачки через `SELECT ... FOR UPDATE SKIP LOCKED` с `lease_id` (идентификатор и срок временной аренды: суффикс `_until` чётко задаёт верхнюю границу времени владения пачкой), публикуют вне транзакции и пакетно закрывают строки с проверкой `lease_id` (fencing). Поскольку доставка идёт в режиме at-least-once, получатель обновляет таблицу `Inbox` в одной транзакции со своим бизнес-эффектом.
- **Как применялось в лизинге.** Outbox гарантировал запуск саги резервирования при подтверждении сделки. Мы выбрали polling Outbox вместо Debezium CDC ради простоты эксплуатации при допустимом лаге 50-200 мс.
- **Компромисс и отказ.** Остаётся polling-лаг 50-200 мс и обязательное требование идемпотентности ко всем потребителям.

### 3.10. RabbitMQ, MassTransit и Saga

- **Механика под капотом.** RabbitMQ маршрутизирует команды по цепочке `Exchange`, `Binding`, `Queue`. `Publisher Confirms` гарантируют запись в брокер, а `Consumer ACK` подтверждает обработку. Транзиентные сбои уходят в retry (backoff и full jitter), а poison pills отправляются в DLQ. MassTransit Saga ведёт процесс: до точки **Pivot** возможны компенсации, после Pivot работает только forward-recovery.
- **Как применялось в лизинге.** Сага оркестрировала договор по шагам: резерв техники, сверка аванса, фиксация сделки (`[Pivot]`), выдача актива. Поздний аванс после отмены резерва уходил на ручную сверку или возврат.
- **Компромисс и отказ.** Появляется eventual consistency, усложняется отладка, а все компенсации обязаны быть идемпотентными.

### 3.11. Apache Kafka

- **Механика под капотом.** Kafka хранит распределённый append-only лог с retention и replay. Порядок гарантирован только внутри партиции, поэтому события одной сущности публикуют с ключом `DealId`. Разные Consumer Groups читают топик независимо (1 партиция на 1 консьюмер внутри группы). При `EnableAutoCommit = false` консьюмер коммитит оффсет вручную строго после записи проекции, а от дублей защищает монотонная версия события.
- **Как применялось в лизинге.** Сервис публиковал события `leasing.deal-events.v1` для доски договоров, поиска и аналитики с возможностью пересобрать проекции с нуля.
- **Зачем Kafka и RabbitMQ вместе.** RabbitMQ обслуживает приватные команды саги с точечными retry и DLQ. Kafka хранит публичный поток фактов с replay и высокой пропускной способностью.

### 3.12. Redis: Cache-Aside, Single-Flight, Pub/Sub + WebSocket

- **Механика под капотом.** Однопоточный event loop даёт sub-millisecond latency, а сохранность и память регулируют RDB/AOF и политики eviction. От Cache Stampede защищают **Single-Flight** (один поток идёт в БД, остальные ждут через `.WaitAsync(callerCt)`) и **TTL Jitter**. Redis Pub/Sub рассылает уведомления между подами без хранения истории.
- **Как применялось в лизинге.** Redis держал Web-сессии кабинета, кэш карточек техники и realtime-обновления доски договоров (Pub/Sub в WebSocket). После обрыва связи клиент добирал актуальное состояние по REST.
- **Компромисс и отказ.** Важно использовать `.WaitAsync(callerCt)`, чтобы отмена одного клиента не прервала общую загрузку из БД для остальных ожидающих.

### 3.13. Отказоустойчивость: Rate Limiter, Bulkhead, Circuit Breaker, Retry Budget

- **Механика под капотом.** Защита строится эшелонами:
  - **Rate Limiter** ограничивает входящий RPS (`429`) и в ASP.NET Core стоит строго после `ForwardedHeaders`.
  - **Bulkhead** ограничивает параллелизм к зависимости через `SemaphoreSlim` (облегчённый семафор: суффикс Slim в .NET означает быструю управляемую реализацию внутри одного процесса с поддержкой `WaitAsync`) или `ConcurrencyLimiter`, защищая потоки и пулы.
  - **Circuit Breaker** при превышении доли ошибок размыкает цепь (переходы `Closed`, `Open`, `Half-Open`) и мгновенно отдаёт `503`.
  - **Retry Budget** ограничивает долю повторов (например, 5%) и предотвращает Retry Storm.
- **Как применялось в лизинге.** Мы защитили кабинет от деградации API поставщиков, устранили залипание Half-Open при клиентской отмене и запретили слепые ретраи при таймауте записи резерва (сначала сверка по `reservation_id`).
- **Компромисс и отказ.** В состоянии `Open` часть легитимных запросов получает `503`, зато платформа сохраняет работоспособность.

### 3.14. Стек Grafana: OpenTelemetry, Prometheus, Loki, Tempo

- **Механика под капотом.** Наблюдаемость держится на трёх опорах:
  - **Метрики (Prometheus)** строятся по RED/USE со строгим запретом на `DealId` и `UserId` в лейблах (защита от Cardinality Explosion).
  - **Трейсинг (Tempo + OpenTelemetry)** пробрасывает сквозной W3C `traceparent` (стандартный заголовок W3C для сквозного трейсинга: связывает HTTP, gRPC, SQL, RabbitMQ и Kafka в одно дерево в Tempo и Grafana) через HTTP, gRPC, RabbitMQ и Kafka.
  - **Логи (Loki)** пишутся в структурированном JSON с `trace_id` для перехода к трейсу в один клик.
- **Как применялось в лизинге.** Мы отслеживали p95 подтверждения сделки, возраст записей в Outbox, lag консьюмеров Kafka и DLQ RabbitMQ, сократив диагностику инцидентов до минут.
- **Компромисс и отказ.** Хранить 100% трейсов на высоком RPS дорого, поэтому включают вероятностное или tail-based сэмплирование.

### 3.15. Качество и поставка: xUnit, Testcontainers, k6, Jenkins, K8s, ArgoCD

- **Механика под капотом.** Юнит-тесты работают на xUnit с `TimeProvider` (абстракция времени в .NET 8+, позволяет подменять реальные часы на `FakeTimeProvider` в юнит-тестах без `Thread.Sleep`) и `FakeTimeProvider`. Интеграционные тесты запускают реальные PostgreSQL, MS SQL, RabbitMQ и Redis в Docker через **Testcontainers** вместо EF InMemory. Нагрузку проверяет **k6**. Деплой идёт через GitOps (ArgoCD) с миграциями **Expand & Contract** в PreSync-джобе и без проверки БД в `livenessProbe` (проба живости процесса в Kubernetes: при её провале под убивают и перезапускают, поэтому БД проверяют только в `readinessProbe`).
- **Как применялось в лизинге.** Команда покрыла автотестами конкурентный резерв (`1 машина = 1 активный резерв`), добавила k6-профили для checkout и настроила zero-downtime релизы.
- **Компромисс и отказ.** Testcontainers требуют Docker на CI и идут дольше юнит-тестов, но ловят реальные баги блокировок, индексов и миграций.

## 4. Как это выглядит в БД (пример строк)

Таблица `deals` (PostgreSQL: доменные и технические поля лизинговой сделки с оптимистическим счётчиком `version`):

```sql
-- Сравнение и обновление версии сделки в третьей фазе Checkout (CAS).
-- Если второй менеджер уже изменил черновик, UPDATE затронет 0 строк, и API вернёт 409 Conflict.
UPDATE deals
SET status = 'Confirmed',
    version = version + 1,
    updated_at = NOW()
WHERE id = @dealId
  -- Ожидаемая версия из запроса клиента защищает от перезаписи чужих правок.
  AND version = @expectedVersion
  -- Проверяем допустимый исходный статус, чтобы не подтвердить отменённую сделку.
  AND status = 'AwaitingAdvance'
RETURNING version;
```

| id | deal_no | lessee_name | vin | total_amount | status | version | updated_at |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `7c1a…01` | LS-2026-0412 | ООО «ТрансЛогистик» | `XWE12345678900412` | 9 450 000 ₽ | `Confirmed` | `5` | `2026-12-02 10:15Z` |
| `7c1a…02` | LS-2026-0413 | ООО «СтройПарк» | `Z94CB41BBNR018291` | 6 200 000 ₽ | `AwaitingAdvance` | `3` | `2026-12-02 10:22Z` |
| `7c1a…03` | LS-2026-0414 | ИП Соколов А.В. | `XW8ZZZ5NZMG004512` | 4 800 000 ₽ | `Draft` | `1` | `2026-12-02 10:30Z` |

## 5. Код в проекте ProductsFlow

- [`backend/services/Order/src/Core/ProductsFlow.Order.Application/Checkout/CheckoutCommandHandler.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Core/ProductsFlow.Order.Application/Checkout/CheckoutCommandHandler.cs): трёхфазный сценарий оформления заказа с проверкой версии, `Idempotency-Key` и Outbox.
- [`backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/OrderSagaStateMachine.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/OrderSagaStateMachine.cs): оркестратор MassTransit Saga, компенсации и контроль гонок поздних ответов.
- [`backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Program.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Program.cs): BFF-периметр с Redis-сессиями, Rate Limiting, Bulkhead и строгим порядком Middleware.
- [`backend/libs/ProductsFlow.Persistence.SqlServer/EventSourcing/SqlServerEventStore.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Persistence.SqlServer/EventSourcing/SqlServerEventStore.cs): Event Store на MS SQL Server с оптимистической проверкой `expected_version`.
- [`backend/observability/grafana/productsflow-highload-slo-dashboard.json`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/observability/grafana/productsflow-highload-slo-dashboard.json): дашборд сквозной наблюдаемости и SLO в Grafana.

## 6. Развёрнутый рассказ для интервью (~5 минут)

> **1. Бизнес-контекст и миграция из legacy (~1 мин).**
> «На последнем проекте я развивал корпоративную ERP-платформу в лизинговой компании. Я отвечал за бизнес-логику договоров, расчёты графиков, проверку контрагентов и поэтапный перенос критичных модулей из legacy на VB6 в современный ASP.NET Core с DDD, Clean Architecture и CQRS. Вместо рискованного Big Bang переписывания мы шли по паттерну Strangler Fig: ставили фасад, фиксировали контракты и гоняли параллельную shadow-сверку на реальных договорах до сходимости «в копейку», включая тонкости `MidpointRounding` и календаря праздников».
>
> **2. Периметр BFF, безопасность и внутренний транспорт (~1 мин).**
> «Наружу кабинет менеджера работал через BFF и версионированный REST API. Авторизация шла по OIDC Authorization Code и PKCE, зашифрованные сессии (`AES-256-GCM`) и кэш жили в Redis, а браузер получал только защищённую `HttpOnly` cookie без утечки JWT в JS. Внутри кластера сервисы общались по gRPC с жёсткими deadline и **Keycloak Token Exchange (RFC 8693)**, чтобы каждый сервис принимал токен только со своей узкой аудиторией. На границе и между сервисами стоял эшелон устойчивости: Rate Limiting (`ForwardedHeaders` строго до `RateLimiter`), Bulkhead, Circuit Breaker и Retry Budget».
>
> **3. Разделение асинхронных потоков: RabbitMQ и Kafka (~1 мин).**
> «Асинхронные потоки мы разделили по семантике. Приватные команды оркестрации сделки шли через **RabbitMQ и MassTransit Saga**, потому что там нужны точечная маршрутизация, retry-лестница и DLQ. Публичные статусные события для витрин, доски договоров, поиска и аналитики уходили в **Apache Kafka** с партиционированием по `deal_id` и возможностью `replay` независимыми Consumer Groups».
>
> **4. Две главные задачи по данным: PostgreSQL и MS SQL Server (~1 мин).**
> «По данным у нас было две опоры. В **PostgreSQL** мы защитили оформление сделки от дублей и гонок через трёхфазный Checkout (вынесли gRPC-котировки из SQL-транзакции по закону Литтла), `Idempotency-Key` (ключ идемпотентности: защищает от дублей при ретраях, а суффикс `_v2` в `fingerprint_v2` позволяет бесшовно мигрировать алгоритм хеширования) с HMAC-отпечатком, **Leased Outbox** (`FOR UPDATE SKIP LOCKED`), Transactional Inbox и частичный уникальный индекс `UNIQUE (vin) WHERE status = 'Active'`. В **MS SQL Server** мы вели историю цен и комплектаций техники поверх **Event Sourcing** с `PK (stream_id, version)` и снимками, а также убрали N+1 на парках из 30-40 машин через пакетный `WHERE id IN (...)` и покрывающий индекс с `INCLUDE` под RCSI».
>
> **5. Наблюдаемость, тесты и поставка (~1 мин).**
> «Чтобы безопасно развивать платформу, мы внедрили сквозную наблюдаемость на стеке **Grafana** (OpenTelemetry с W3C `traceparent`, Prometheus с низкокардинальными метриками, Loki с `trace_id` и Tempo с tail-based sampling). Тестирование автоматизировали на **xUnit и Testcontainers** (реальные БД и брокеры вместо InMemory) с нагрузочными прогонами **k6** и zero-downtime миграциями Expand & Contract в CI/CD».

## 7. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `Strangler Fig` + `VB6` | «Как именно вы доказывали бизнесу, что новый C#-расчёт не расходится со старым?» | Запустили Shadow Run и автоматический Diff Engine с целевой метрикой `shadow_mismatches_total == 0` и явным `MidpointRounding.AwayFromZero` (подробнее в `migration-strangler-fig-shadow-run.md`). |
| `RabbitMQ` + `Kafka` | «Зачем тащить два брокера в один проект: разве нельзя всё сделать на одной Kafka?» | Можно, но RabbitMQ удобнее для командных очередей, MassTransit Saga и точечного retry/DLQ, а Kafka лучше подходит для публичного replay-лога и независимых витрин (подробнее в `outbox-inbox-idempotency-brokers.md`). |
| `Трёхфазный Checkout` | «Как устроены фазы и что будет, если два менеджера одновременно жмут Подтвердить?» | Проверка `expected_version` (оптимистическая блокировка) вернёт `409 Conflict` второму, а на разные сделки за один VIN сработает частичный уникальный индекс (подробнее в `saga-checkout-optimistic-concurrency.md`). |
| `Event Sourcing` в MS SQL | «Как вы эволюционировали схемы старых событий и не тормозили чтение длинных потоков?» | Snapshots каждые 50-100 событий, слой Upcasting (преобразование v1 в v2 при чтении) и асинхронные CQRS Read Models (подробнее в `databases-postgresql-vacuum-sharding-mssql.md`). |
| `Keycloak Token Exchange` | «Не кладёт ли обмен токенов на каждый хоп сам Keycloak под нагрузкой?» | Нет: мы ставим локальный Single-Flight кэш обменов по `SHA-256(token)+aud` с TTL чуть меньше жизни токена и проверяем подписи локально по JWKS (подробнее в `security-keycloak-token-exchange-middleware.md`). |
