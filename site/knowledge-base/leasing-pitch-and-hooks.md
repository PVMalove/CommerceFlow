# Питч о работе в лизинговой ERP и 15 слов-крючков

Готовый рассказ о коммерческом опыте в лизинговой компании, карта из 15 технических крючков и структурированный разбор каждого крючка по схеме **механика под капотом → кейс в лизинге → компромисс / отказ узла**.

## 1. Рассказ о работе в лизинговой компании (готовый питч)

> «Следующий важный этап — развитие корпоративной ERP-системы в лизинговой компании. Там я отвечал за бизнес-логику договоров, расчёты и проверку контрагентов, а также за поэтапный перенос функциональности из legacy на VB6 в современный **ASP.NET Core Web API** с применением **DDD**, **Clean Architecture** и **CQRS**.
>
> Наружу кабинет менеджера работал через **BFF** и версионированный REST API с использованием **Redis** для сессий и кэша. Внутри сервисы взаимодействовали по **gRPC** с авторизацией через **Keycloak Token Exchange**, а также барьерами устойчивости — **Rate Limiting**, **Bulkhead** и **Circuit Breaker**.
>
> Для асинхронного взаимодействия мы разделили потоки: оркестрация команд оформления сделки шла через **RabbitMQ** и **MassTransit Saga**, а публикация статусных событий для аналитики и доски договоров — через **Apache Kafka**.
>
> В части данных и надёжности могу подробно разобрать три ключевые инженерные задачи:
> 1. Защиту оформления сделки от дублей и гонок в **PostgreSQL** через трёхфазный сценарий, **Transactional Outbox / Inbox** и сагу;
> 2. Хранение истории цен и каталога техники в **MS SQL Server** поверх **Event Sourcing**, а также устранение проблемы **N+1** и оптимизацию **T-SQL**;
> 3. Внедрение сквозной наблюдаемости на базе стека **Grafana** (OpenTelemetry, Prometheus, Loki, Tempo) и автоматизацию тестирования на **xUnit** и **Testcontainers** в CI/CD».

## 2. Карта 15 слов-крючков

| № | Крючок в питче | Подробный конспект в Базе знаний |
| --- | --- | --- |
| 1 | VB6 → .NET Core / .NET 10 (Миграция и Strangler Fig) | `migration-strangler-fig-shadow-run.md` |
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

- **Механика под капотом.** Классический .NET Framework жёстко привязан к Windows, IIS и COM-компонентам, тогда как современный .NET — модульный кроссплатформенный рантайм с веб-сервером Kestrel, структурами без аллокаций (`Span<T>`), оптимизированным GC (Server GC + DATAS) и встроенным DI-контейнером. Перенос legacy реализуется по паттерну **Strangler Fig**: вокруг монолита выстраивается фасад, фиксируются контракты (форматы данных, ошибки, банковское округление `MidpointRounding`, високосные даты).
- **Как применялось в лизинге.** Расчёт графиков платежей, начисления пеней и скоринг контрагентов выносили из VB6 в C#-сервисы. Запускали параллельный расчёт (shadow-сверку) на реальных договорах до сходимости «в копейку», временно сохраняя адаптер совместимости.
- **Компромисс / отказ.** Двойной прогон удваивает вычислительные расходы и требует временной поддержки адаптеров между COM/VB6 и новыми сервисами.

### 3.2. ASP.NET Core Web API, REST, BFF и версионирование

- **Механика под капотом.** HTTP-запрос проходит конвейер Middleware (`ForwardedHeaders → ExceptionHandler → Auth → RateLimiter → Routing → Endpoint`). Любой middleware может выполнить short-circuit. Несовместимые breaking changes выносятся в новые версии маршрутов (`v1 → v2`), опциональные поля сохраняют обратную совместимость. Паттерн **BFF (Backend for Frontend)** изолирует Web-сессии (cookie + CSRF), агрегирует ответы и фильтрует внутренние ошибки по белому списку.
- **Как применялось в лизинге.** Через BFF и версионированный REST API работал кабинет менеджера (черновики, согласование, подтверждение сделки с оптимистичной проверкой `expectedVersion`).
- **Компромисс / отказ.** BFF добавляет дополнительный сетевой хоп и требует отдельной поддержки и деплоя под каждый тип клиента.

### 3.3. DDD, Clean Architecture и SOLID

- **Механика под капотом.** В DDD Bounded Context задаёт границы модели, а агрегат определяет границу одной локальной ACID-транзакции; кросс-агрегатные инварианты согласуются через саги или ограничения БД. Clean Architecture направляет зависимости строго внутрь: `Infrastructure → Application → Domain`. В .NET опция `ValidateOnBuild` (проверить зависимости при сборке контейнера — OnBuild фиксирует принцип fail-fast на старте, а не при первом запросе) защищает от Captive Dependency, `Scrutor` регистрирует декораторы, `FluentValidation` валидирует команды, а доменные методы возвращают `Result` вместо тяжёлых исключений.
- **Как применялось в лизинге.** Разделили агрегат Сделки (финансовые условия, график) и агрегат Резерва (инвариант `1 VIN = 1 активная бронь`), исключив гонку двух менеджеров за один автомобиль. Расчётные профили графиков подключались через `Strategy` (OCP и LSP).
- **Компромисс / отказ.** Разделение агрегатов исключает одну монолитную SQL-транзакцию и требует распределённых компенсаций.

### 3.4. CQRS и Event Sourcing

- **Механика под капотом.** CQRS разделяет команды (проверка инвариантов, транзакционная запись) и запросы (быстрое чтение из денормализованных проекций) и может работать без Event Sourcing. Event Sourcing заменяет хранение текущего снимка append-only журналом событий с оптимистической блокировкой по `expected_version` (версия корзины — монотонный счётчик для оптимистической проверки, что состав корзины не изменился до Checkout); snapshots ускоряют гидратацию длинных потоков.
- **Как применялось в лизинге.** Доска договоров и каталог читали денормализованные проекции. История цен и комплектаций техники велась через Event Sourcing в MS SQL Server с проекциями в PostgreSQL и OpenSearch; при подтверждении сделки цена перепроверялась у владельца каталога.
- **Компромисс / отказ.** Неизбежная eventual consistency проекций и необходимость эволюции схем событий (upcasting).

### 3.5. Безопасность: Keycloak, OIDC PKCE и Token Exchange (RFC 8693)

- **Механика под капотом.** Браузер авторизуется через OIDC Authorization Code + PKCE (S256) на уровне BFF. BFF хранит зашифрованную сессию (`AES-256-GCM`) в Redis и выдаёт браузеру cookie `HttpOnly; Secure; SameSite=Lax`, не допуская JWT в JavaScript. Между сервисами работает Keycloak Token Exchange: входящий токен обменивается на новый с узкой аудиторией (`audience`), предотвращая атаку Confused Deputy. Токен подтверждает AuthN, а права на конкретный `DealId` (идентификатор сделки/брони — явное имя сущности перед Id предотвращает перепутывание двух Guid-параметров местами) проверяет целевой сервис.
- **Как применялось в лизинге.** В цепочке `BFF → Deal API → Catalog API` токены обменивались через Single-Flight кэш по SHA-256 хешу. При увольнении сотрудника чистились сессии в Redis и сбрасывался кэш прав через PostgreSQL `LISTEN/NOTIFY`.
- **Компромисс / отказ.** Частый Token Exchange нагружает Keycloak, поэтому обязателен локальный кэш валидации и обмена токенов.

### 3.6. gRPC, Protobuf и Service Discovery в Kubernetes

- **Механика под капотом.** gRPC даёт бинарную сериализацию Protobuf поверх HTTP/2 с мультиплексированием и сквозным пробросом `Deadline`/`CancellationToken` (токен отмены — разделение на Source (кто командует отменой) и Token (кто только слушает сигнал) защищает вызывающий код). Удалённые поля в `.proto` объявляются как `reserved`. В Kubernetes L4 ClusterIP замыкает долгоживущее HTTP/2-соединение на один Pod — требуется L7-балансировка (Envoy/Service Mesh) либо клиентская балансировка через Headless Service.
- **Как применялось в лизинге.** Синхронные вызовы `Deal → Catalog` (`GetCheckoutQuotesBatch`) с жёстким deadline и структурированными ошибками `google.rpc.Status` (единый стандарт ответа об ошибке (RFC 9457) — машиночитаемый JSON вместо произвольных строк).
- **Компромисс / отказ.** Сложнее отладка бинарного трафика по сравнению с JSON и риск залипания TCP-сессий на одном инстансе без L7/клиентской балансировки.

### 3.7. PostgreSQL: MVCC, блокировки, частичные индексы и 3-фазный сценарий

- **Механика под капотом.** MVCC версионирует строки, не блокируя чтение записью. При `Read Committed` инварианты защищают условным `UPDATE ... WHERE version = @v`, блокировками `SELECT ... FOR UPDATE` (в едином порядке ID против deadlock) или частичными уникальными индексами. По закону Литтла удержание SQL-транзакции на время сетевого I/O (150 мс вместо 3 мс) увеличивает утилизацию пула в 50 раз.
- **Как применялось в лизинге.** Подтверждение сделки разбили на 3 фазы: 1) чтение черновика; 2) gRPC-запрос цен вне SQL-транзакции; 3) короткая транзакция с проверкой версии, записью `Idempotency-Key` (HMAC-отпечаток), сделки и Outbox. От двойного резерва защищал частичный уникальный индекс по `asset_id`.
- **Компромисс / отказ.** При параллельной правке клиент получает `409 Conflict`, а право на актив оформляется асинхронно через сагу.

### 3.8. MS SQL Server: T-SQL, RCSI, EF Core vs Dapper, покрывающие индексы

- **Механика под капотом.** Диагностика строится на Actual Execution Plan, `SET STATISTICS IO, TIME ON`, расхождении Estimated vs Actual rows (parameter sniffing / статистика) и поиске `Key Lookup`. Покрывающие индексы (`INCLUDE`) убирают `Key Lookup`. `RCSI` обеспечивает неблокирующее чтение через `tempdb`, но не защищает от гонки двух записей. EF Core — для агрегатов и миграций, Dapper — для тяжёлых и пакетных выборок.
- **Как применялось в лизинге.** Устранили N+1 при расчёте графика на парк из 30–40 машин: цикл одиночных запросов заменили на пакетный `WHERE id IN (...)` с покрывающим индексом.
- **Компромисс / отказ.** Колонки в `INCLUDE` увеличивают размер индекса и замедляют `INSERT`/`UPDATE`.

### 3.9. Transactional Outbox / Inbox и Leased Outbox

- **Механика под капотом.** Решает проблему Dual-Write: бизнес-сущность и запись события фиксируются в одной локальной SQL-транзакции. В Leased Outbox воркеры конкурентно забирают пачки через `SELECT ... FOR UPDATE SKIP LOCKED` с `lease_id` (идентификатор/срок временной аренды — суффикс _until чётко задаёт верхнюю границу времени владения пачкой), публикуют вне транзакции и пакетно закрывают с проверкой `lease_id` (fencing). Поскольку доставка at-least-once, получатель ведёт таблицу `Inbox` в одной транзакции со своим эффектом.
- **Как применялось в лизинге.** Гарантированный запуск саги резервирования при подтверждении сделки; выбрали polling Outbox вместо Debezium CDC ради простоты эксплуатации при допустимом лаге 50–200 мс.
- **Компромисс / отказ.** Polling-лаг 50–200 мс и обязательная идемпотентность всех потребителей.

### 3.10. RabbitMQ, MassTransit и Saga

- **Механика под капотом.** RabbitMQ маршрутизирует команды через `Exchange → Binding → Queue`. `Publisher Confirms` гарантируют запись в брокер, `Consumer ACK` — успешную обработку. Транзиентные сбои идут в retry (backoff + full jitter), poison pills — в DLQ. MassTransit Saga ведёт процесс: до точки **Pivot** возможны компенсации, после Pivot — только forward-recovery.
- **Как применялось в лизинге.** Оркестрация договора: `Резерв техники → Сверка аванса → Фиксация сделки [Pivot] → Выдача актива`. Поздний аванс после отмены резерва уходил на ручную сверку / возврат.
- **Компромисс / отказ.** Eventual consistency, сложнее отладка, требования идемпотентности ко всем компенсациям.

### 3.11. Apache Kafka

- **Механика под капотом.** Распределённый append-only лог с retention и replay. Порядок гарантирован только внутри партиции — события одной сущности публикуются с ключом `DealId`. Разные Consumer Groups читают топик независимо (1 партиция = 1 консьюмер внутри группы). `EnableAutoCommit = false`, ручной коммит после записи проекции, защита от дублей — монотонной версией события.
- **Как применялось в лизинге.** Публикация событий `leasing.deal-events.v1` для доски договоров, поиска и аналитики с возможностью пересборки проекций с нуля.
- **Зачем Kafka + RabbitMQ вместе.** RabbitMQ — для приватных команд саги с точечными retry и DLQ; Kafka — для публичного потока фактов с replay и высокой пропускной способностью.

### 3.12. Redis: Cache-Aside, Single-Flight, Pub/Sub + WebSocket

- **Механика под капотом.** Однопоточный event loop, sub-millisecond latency, RDB/AOF, политики eviction. От Cache Stampede защищают **Single-Flight** (один поток идёт в БД, остальные ждут через `.WaitAsync(callerCt)`) и **TTL Jitter**. Redis Pub/Sub рассылает уведомления между подами без хранения истории.
- **Как применялось в лизинге.** Web-сессии кабинета, кэш карточек техники и realtime-обновления доски договоров (Pub/Sub → WebSocket; при обрыве связи клиент добирает состояние по REST).
- **Компромисс / отказ.** Критично использовать `.WaitAsync(callerCt)`, чтобы отмена одного клиента не роняла общую загрузку из БД для остальных ожидающих.

### 3.13. Отказоустойчивость: Rate Limiter, Bulkhead, Circuit Breaker, Retry Budget

- **Механика под капотом.** Эшелонированная защита:
  - **Rate Limiter** — ограничивает входящий RPS (`429`), в ASP.NET Core стоит строго после `ForwardedHeaders`.
  - **Bulkhead** — ограничивает параллелизм к зависимости (`SemaphoreSlim` (облегчённый семафор — суффикс Slim в .NET означает быструю управляемую реализацию внутри одного процесса с поддержкой WaitAsync) / `ConcurrencyLimiter`), защищая ресурсы и пулы.
  - **Circuit Breaker** — при превышении доли ошибок размыкает цепь (`Closed → Open → Half-Open`), мгновенно отдавая `503`.
  - **Retry Budget** — ограничивает долю повторов (например, 5%), предотвращая Retry Storm.
- **Как применялось в лизинге.** Защита кабинета от деградации API поставщиков, устранение залипания Half-Open при клиентской отмене, запрет слепых ретраев при таймауте записи резерва (сначала сверка по `reservation_id`).
- **Компромисс / отказ.** В `Open` часть легитимных запросов получает `503`, зато вся платформа сохраняет работоспособность.

### 3.14. Стек Grafana: OpenTelemetry, Prometheus, Loki, Tempo

- **Механика под капотом.** Три столпа наблюдаемости:
  - **Метрики (Prometheus)** — RED/USE, строгий запрет на `DealId`/`UserId` в лейблах (защита от Cardinality Explosion).
  - **Трейсинг (Tempo + OpenTelemetry)** — сквозной W3C `traceparent` (стандартный заголовок W3C для сквозного трейсинга — связывает HTTP, gRPC, SQL, RabbitMQ и Kafka в одно дерево в Tempo/Grafana) через HTTP, gRPC, RabbitMQ и Kafka.
  - **Логи (Loki)** — структурированный JSON с `trace_id` для перехода в один клик к трейсу.
- **Как применялось в лизинге.** Отслеживали p95 подтверждения сделки, возраст записей в Outbox, lag консьюмеров Kafka и DLQ RabbitMQ, сократив диагностику инцидентов до минут.
- **Компромисс / отказ.** 100% трейсов на высоком RPS дорого — настраивается вероятностное или tail-based сэмплирование.

### 3.15. Качество и поставка: xUnit, Testcontainers, k6, Jenkins, K8s, ArgoCD

- **Механика под капотом.** Юнит-тесты на xUnit + `TimeProvider` (абстракция времени в .NET 8+ — позволяет подменять реальные часы на FakeTimeProvider в юнит-тестах без Thread.Sleep)/`FakeTimeProvider`. Интеграционные тесты на **Testcontainers** (реальные PostgreSQL, MS SQL, RabbitMQ, Redis в Docker вместо EF InMemory). Нагрузочные тесты на **k6**. Деплой через GitOps (ArgoCD), миграции **Expand & Contract** в PreSync-джобе, отсутствие проверки БД в `livenessProbe` (проба живости процесса в Kubernetes — при её провале под убивают и перезапускают, поэтому БД проверяют только в readinessProbe).
- **Как применялось в лизинге.** Автотесты конкурентного резерва (`1 машина = 1 активный резерв`), k6-профили для checkout и zero-downtime релизы.
- **Компромисс / отказ.** Testcontainers требуют Docker на CI и идут дольше юнит-тестов, но защищают от реальных багов блокировок, индексов и миграций.

## 4. Как это выглядит в БД (пример строк)

Таблица `deals` (PostgreSQL — ключевые технические и доменные поля лизинговой сделки):

| id | deal_no | lessee_name | vin | total_amount | status | version | updated_at |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `7c1a…01` | LS-2026-0412 | ООО «ТрансЛогистик» | `XWE12345678900412` | 9 450 000 ₽ | `Confirmed` | `5` | `2026-12-02 10:15Z` |
| `7c1a…02` | LS-2026-0413 | ООО «СтройПарк» | `Z94CB41BBNR018291` | 6 200 000 ₽ | `AwaitingAdvance` | `3` | `2026-12-02 10:22Z` |
| `7c1a…03` | LS-2026-0414 | ИП Соколов А.В. | `XW8ZZZ5NZMG004512` | 4 800 000 ₽ | `Draft` | `1` | `2026-12-02 10:30Z` |

## 5. Код в проекте ProductsFlow

- [`backend/services/Order/src/Core/ProductsFlow.Order.Application/Checkout/CheckoutCommandHandler.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Core/ProductsFlow.Order.Application/Checkout/CheckoutCommandHandler.cs) — трёхфазный сценарий оформления заказа с проверкой версии, `Idempotency-Key` и Outbox.
- [`backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/OrderSagaStateMachine.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/OrderSagaStateMachine.cs) — оркестратор MassTransit Saga, компенсации и контроль гонок поздних ответов.
- [`backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Program.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Program.cs) — BFF-периметр с Redis-сессиями, Rate Limiting, Bulkhead и строгим порядком Middleware.
- [`backend/libs/ProductsFlow.Persistence.SqlServer/EventSourcing/SqlServerEventStore.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Persistence.SqlServer/EventSourcing/SqlServerEventStore.cs) — Event Store на MS SQL Server с оптимистической проверкой `expected_version`.
- [`backend/observability/grafana/productsflow-highload-slo-dashboard.json`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/observability/grafana/productsflow-highload-slo-dashboard.json) — дашборд сквозной наблюдаемости и SLO в Grafana.

## 6. Развёрнутый рассказ для интервью (~5 минут)

> **1. Бизнес-контекст и миграция из legacy (~1 мин).**
> «На последнем проекте я развивал корпоративную ERP-платформу в лизинговой компании — отвечал за бизнес-логику договоров, расчёты графиков и проверку контрагентов, а также за поэтапный перенос критичных модулей из legacy на VB6 в современный ASP.NET Core с DDD, Clean Architecture и CQRS. Вместо рискованного Big Bang переписывания мы шли по паттерну Strangler Fig: ставили фасад, фиксировали контракты и гоняли параллельную shadow-сверку на реальных договорах до сходимости «в копейку» (включая тонкости `MidpointRounding` и календаря праздников)».
>
> **2. Периметр BFF, безопасность и внутренний транспорт (~1 мин).**
> «Наружу кабинет менеджера работал через BFF и версионированный REST API: авторизация шла по OIDC Authorization Code + PKCE, зашифрованные сессии (`AES-256-GCM`) и кэш жили в Redis, а браузер получал только защищённую `HttpOnly` cookie без утечки JWT в JS. Внутри кластера сервисы общались по gRPC с жёсткими deadline и **Keycloak Token Exchange (RFC 8693)**, чтобы каждый сервис получал токен только со своей узкой аудиторией. На границе и между сервисами стоял эшелон устойчивости: Rate Limiting (`ForwardedHeaders` строго до `RateLimiter`), Bulkhead, Circuit Breaker и Retry Budget».
>
> **3. Разделение асинхронных потоков: RabbitMQ vs Kafka (~1 мин).**
> «Асинхронные потоки мы осознанно разделили по семантике. Приватные команды оркестрации сделки шли через **RabbitMQ и MassTransit Saga**, потому что там нужны точечная маршрутизация, retry-лестница и DLQ. А публичные статусные события для витрин, доски договоров, поиска и аналитики публиковались в **Apache Kafka** с партиционированием по `deal_id` и возможностью `replay` независимыми Consumer Groups».
>
> **4. Две ключевые задачи по данным: PostgreSQL и MS SQL Server (~1 мин).**
> «По данным у нас были две главные инженерные опоры. В **PostgreSQL** мы защитили оформление сделки от дублей и гонок через трёхфазный Checkout (вынос gRPC-котировок из SQL-транзакции по закону Литтла), `Idempotency-Key` (ключ идемпотентности — защищает от дублей при ретраях; суффикс _v2 в fingerprint_v2 позволяет бесшовно мигрировать алгоритм хеширования) с HMAC-отпечатком, **Leased Outbox** (`FOR UPDATE SKIP LOCKED`), Transactional Inbox и частичный уникальный индекс `UNIQUE (vin) WHERE status = 'Active'`. А в **MS SQL Server** мы вели историю цен и комплектаций техники поверх **Event Sourcing** с `PK (stream_id, version)` и снимками, плюс устранили N+1 на парках из 30–40 машин пакетным `WHERE id IN (...)` и покрывающим индексом с `INCLUDE` под RCSI».
>
> **5. Наблюдаемость, тесты и поставка (~1 мин).**
> «Чтобы безопасно развивать всё это, мы внедрили сквозную наблюдаемость на стеке **Grafana** (OpenTelemetry с W3C `traceparent`, Prometheus с низкокардинальными метриками, Loki с `trace_id` и Tempo с tail-based sampling) и автоматизировали тестирование на **xUnit + Testcontainers** (реальные БД и брокеры вместо InMemory) с нагрузочными прогонами **k6** и zero-downtime миграциями Expand & Contract в CI/CD».

## 7. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `Strangler Fig` + `VB6` | «Как именно вы доказывали бизнесу, что новый C#-расчёт не расходится со старым?» | Shadow Run + автоматический Diff Engine с метрикой `shadow_mismatches_total == 0` и фиксацией `MidpointRounding.AwayFromZero`. Подробнее → `migration-strangler-fig-shadow-run.md`. |
| `RabbitMQ` + `Kafka` | «Зачем тащить два брокера в один проект — разве нельзя всё сделать на одной Kafka?» | Можно, но RabbitMQ нативнее для командных очередей, MassTransit Saga и точечного retry/DLQ, а Kafka — для публичного replay-лога и независимых витрин. Подробнее → `outbox-inbox-idempotency-brokers.md`. |
| `Трёхфазный Checkout` | «Как устроены фазы и что будет, если два менеджера одновременно жмут Подтвердить?» | Проверка `expected_version` (оптимистическая блокировка) даёт `409 Conflict` второму, а на разные сделки за один VIN срабатывает частичный уникальный индекс. Подробнее → `saga-checkout-optimistic-concurrency.md`. |
| `Event Sourcing` в MS SQL | «Как вы эволюционировали схемы старых событий и не тормозили чтение длинных потоков?» | Snapshots каждые 50–100 событий + слой Upcasting (v1 → v2 при чтении) + асинхронные CQRS Read Models. Подробнее → `databases-postgresql-vacuum-sharding-mssql.md`. |
| `Keycloak Token Exchange` | «Не кладёт ли обмен токенов на каждый хоп сам Keycloak под нагрузкой?» | Нет — локальный Single-Flight кэш обменов по `SHA-256(token)+aud` с TTL чуть меньше жизни токена + локальная проверка JWKS. Подробнее → `security-keycloak-token-exchange-middleware.md`. |
