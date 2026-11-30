# ProductsFlow — Highload Microservices E-Commerce Platform (.NET 10)

**ProductsFlow** — полнофункциональная высоконагруженная микросервисная e-commerce платформа на **.NET 10 LTS**, спроектированная под профиль распродаж до **20 000 RPS** на внешнем периметре.

Проект объединяет в одном репозитории боевую распределённую архитектуру — **6 активных микросервисов**, **19 изолированных `.NET 10` хостов** (6 API + 13 фоновых воркеров) и 5 одноразовых миграторов, **7 физически изолированных контейнеров PostgreSQL 18**, **MS SQL Server 2022**, **MongoDB 8.0**, **OpenSearch 2.18**, **Redis 8.2**, **MinIO S3**, **Apache Kafka 3.9**, **RabbitMQ 4.1**, **Keycloak 26.1**, полноценный **LGTM-стек наблюдаемости** (OTel Collector, Prometheus, Loki, Tempo, 5 дашбордов Grafana), групповую оркестрацию (**Docker Compose / Kubernetes / Kustomize / Helm / ArgoCD**), **Jenkins CI/CD** с визуальным графом пайплайнов и нагрузочный контур **Grafana k6**.

> **Границы активного контура:** активно работают и покрыты тестами **6 сервисов** — `Storefront` (BFF), `Identity`, `Catalog`, `Order`, `Inventory` и `Support`. Седьмой сервис — `Payment` — намеренно оставлен на паузе (доменный и инфраструктурный каркас сохранён в репозитории, но исключён из runtime-оркестрации).

---

## Содержание

1. [Архитектура и сквозные бизнес-потоки](#1-архитектура-и-сквозные-бизнес-потоки)
2. [Подробный разбор микросервисов](#2-подробный-разбор-микросервисов)
3. [Технологический стек и обоснование выбора](#3-технологический-стек-и-обоснование-выбора)
4. [Применяемые архитектурные и инженерные подходы](#4-применяемые-архитектурные-и-инженерные-подходы)
5. [Групповая оркестрация: Docker Compose, Kubernetes, ArgoCD и Jenkins](#5-групповая-оркестрация-docker-compose-kubernetes-argocd-и-jenkins)
6. [Наблюдаемость (LGTM) и результаты нагрузочного тестирования (k6 + CLR)](#6-наблюдаемость-lgtm-и-результаты-нагрузочного-тестирования-k6--clr)
7. [Быстрый старт и рабочие команды](#7-быстрый-старт-и-рабочие-команды)
8. [Структура репозитория и карта документации](#8-структура-репозитория-и-карта-документации)

---

## 1. Архитектура и сквозные бизнес-потоки

```mermaid
flowchart TB
    Clients["Web (HttpOnly Cookie + CSRF)<br/>iOS (Bearer JWT)"] --> SF["Storefront BFF (:8080)<br/>Redis AES-256-GCM Sessions · Rate Limit"]

    SF -->|"gRPC h2c + OIDC Token Exchange V2"| ID["Identity API (:5001)<br/>+ 2 Workers"]
    SF -->|"gRPC h2c"| CAT["Catalog API (:5002)<br/>+ 4 Workers"]
    SF -->|"gRPC h2c"| ORD["Order API (:5003)<br/>+ 2 Workers"]

    Clients -.->|"Web Panel / Telegram Webhook"| SUP["Support API (:5005) + Web (:5006)<br/>+ 2..3 Workers"]
    ORD -->|"gRPC / HTTP Authoritative Quote"| CAT
    ORD <-->|"MassTransit Saga (RabbitMQ)"| INV["Inventory API (:5004)<br/>+ 3 Workers"]
    ID -->|"RabbitMQ (HMAC-SHA256 Proof)"| CAT
    ID -->|"RabbitMQ (User Deactivated)"| SUP

    subgraph Data["Polyglot Persistence (Database-per-Service)"]
        PG["7× PostgreSQL 18<br/>identity · catalog_read · orders · order_saga<br/>inventory (8 hash partitions) · support · keycloak"]
        MSSQL["MS SQL Server 2022<br/>Catalog Event Store (RCSI)"]
        MONGO["MongoDB 8.0<br/>Inventory Read-Model"]
        OS["OpenSearch 2.18<br/>Catalog Full-Text Search"]
        REDIS["Redis 8.2<br/>BFF Sessions · Stampede Lease Cache · Support Streams"]
        S3["MinIO S3<br/>Product Chunks · Support Audio"]
    end

    subgraph Messaging["Event Streaming, Brokers & IAM"]
        KAFKA["Apache Kafka 3.9 (KRaft)"]
        RMQ["RabbitMQ 4.1"]
        KC["Keycloak 26.1 (OIDC / JWKS HTTPS)"]
    end

    subgraph Obs["LGTM Observability"]
        OTEL["OTel Collector 0.118"] --> PROM["Prometheus 3.1"]
        OTEL --> LOKI["Loki 3.3"]
        OTEL --> TEMPO["Tempo 2.7"]
        PROM & LOKI & TEMPO --> GRAF["Grafana 11.5 (5 Dashboards)"]
    end

    ID & CAT & ORD & INV & SUP --- Data
    ID & CAT & ORD & INV & SUP --- Messaging
    SF & ID & CAT & ORD & INV & SUP -.->|"OTLP gRPC :4317"| OTEL
```

### Как работают ключевые сквозные сценарии

1. **Чтение витрины и полнотекстовый поиск (`Web / iOS → Storefront → Catalog`):**
   Клиент обращается исключительно к единому внешнему периметру `Storefront` (`/api/web/v1/*` или `/api/ios/v1/*`). Storefront проксирует запрос в `Catalog` по внутреннему **gRPC `h2c`** (HTTP/2 cleartext без лишнего JSON-парсинга и TLS-оверхеда внутри доверенного периметра). Внутри `Catalog` чтения карточек обслуживаются из денормализованной проекции **PostgreSQL** (`catalog_read`), а полнотекстовый поиск — из **OpenSearch**. Перед обоими хранилищами стоит межрепличный кэш **Redis** с защитой от *Cache Stampede* (атомарный Lua-токен аренды + TTL jitter) и раздельными бюджетами конкурентности, которые при пиковой перегрузке возвращают управляемый `503` вместо каскадного падения БД.

2. **Аутентификация и Zero-Trust проброс идентичности (`Keycloak → Storefront → Services`):**
   - **Web-клиенты** никогда не получают access/refresh JWT в `localStorage`: OIDC Authorization Code Flow завершается в `Storefront`, токены шифруются ключом **AES-256-GCM** и сохраняются в **Redis**, а браузер получает только `HttpOnly / SameSite` cookie-сессию.
   - **iOS-клиенты** работают с Bearer JWT, выпущенным `Keycloak 26.1` (RS256, проверка по кэшируемому JWKS).
   - При межсервисных вызовах (например, `Order → Catalog` для получения авторитетной цены) используется **RFC 8693 Standard Token Exchange V2**: вызывающий сервис обменивает токен пользователя на узкоспециализированный токен с нужной аудиторией (`audience`), сохраняя субъект пользователя и идентификатор вызывающего сервиса без переиспользования «широких» токенов.

3. **Оформление заказа и распределённая Saga (`Storefront → Order ↔ Catalog / Inventory`):**
   При `checkout` сервис `Order` проверяет идемпотентность по отпечатку корзины (*checkout fingerprint*), запрашивает у `Catalog` авторитетные цены и доступность товара (*checkout quote*), затем в **одной ACID-транзакции** в `order-db` сохраняет заказ и записывает старт саги через MassTransit Outbox. `order-saga-worker` (отдельная БД `order-saga-db`) отправляет команду резервирования в `Inventory` через RabbitMQ.
   `inventory-saga-worker` присоединяет доменные изменения к транзакции транспортного `inventory_inbox`, блокирует строки остатков строго в каноническом порядке `product_id` (исключая взаимные блокировки при пересекающихся корзинах), допускает частичную доступность, атомарно пишет полный снимок остатков с монотонной `version` в `outbox_messages` и возвращает ответ саге. Если оплата не завершается в срок, фоновый **TTL-sweep** автоматически освобождает просроченные резервы через `FOR UPDATE SKIP LOCKED` и возвращает остаток в продажу.

4. **Деактивация пользователя и согласованность владельцев (`Identity → Catalog / Support / Keycloak`):**
   При деактивации учётной записи `Identity` в одной транзакции сохраняет статус, аудит и событие в `outbox_messages`. `identity-keycloak-worker` асинхронно отзывает активные сессии в Keycloak, а `identity-outbox-worker` публикует в RabbitMQ событие с криптографическим подтверждением **HMAC-SHA256** (`DeactivationProofKey`). `catalog-owner-worker` обновляет версионированную проекцию владельца (скрывая товары деактивированного продавца на витрине), а `Support` выполняет обезличивание персональных данных в обращениях.

---

## 2. Подробный разбор микросервисов

### 2.1. `Storefront` — единый внешний BFF-периметр
**Назначение:** единственная точка входа в платформу для пользовательских приложений. В production-профиле **только** `storefront-api` имеет внешний открытый порт — все остальные API, базы данных и брокеры полностью скрыты во внутренней сети.
- **Хосты:** `storefront-api` (полностью stateless, горизонтально масштабируется через HPA).
- **Раздельные контракты клиентов:** `/api/web/v1/*` (cookie-сессии с AES-256-GCM шифрованием в Redis, CORS, CSRF) и `/api/ios/v1/*` (Bearer JWT, компактные мобильные контракты).
- **Обогащение и агрегация:** объединяет данные корзины из `Order` с актуальными карточками из `Catalog` и профилем из `Identity` по gRPC `h2c`, защищает бэкенды встроенным Rate Limiter и HTTP-кэшированием (`ETag`, `Cache-Control`).
- **Документация:** [`backend/services/Storefront/README.md`](backend/services/Storefront/README.md) · [`docs/architecture/bff-spec.md`](docs/architecture/bff-spec.md).

### 2.2. `Identity` — учётные записи, роли и жизненный цикл пользователей
**Назначение:** авторитетный источник данных о пользователях, ролях, активности учётной записи, профиле и политиках деактивации.
- **Хосты (Bulkhead):**
  - `identity-api` (HTTP `:5001` + gRPC `:8081`) — управление профилем, валидация полномочий (`/api/v1/users/me`), административные переходы статуса.
  - `identity-outbox-worker` — надёжная публикация событий жизненного цикла пользователей из PostgreSQL Outbox в RabbitMQ с HMAC-SHA256 доказательством деактивации.
  - `identity-keycloak-worker` — синхронизация отзывов токенов и принудительное завершение сессий в Keycloak.
  - `identity-migrator` — одноразовый K8s PreSync / `--rm` мигратор.
- **Хранилища:** собственная БД `identity-db` (PostgreSQL 18) + выделенная БД `keycloak-db` (PostgreSQL 18) для `Keycloak 26.1`.
- **Документация:** [`backend/services/Identity/README.md`](backend/services/Identity/README.md).

### 2.3. `Catalog` — Event Sourcing, курсорная витрина и полнотекстовый поиск
**Назначение:** жизненный цикл товаров, авторитетные цены и квоты для checkout, медиа-изображения, высоконагруженная курсорная витрина и полнотекстовый поиск.
- **Хосты (Bulkhead — 5 runtime-процессов + мигратор):**
  - `catalog-api` (HTTP `:5002` + gRPC `:8081`) — команды жизненного цикла товара, курсорная витрина (`/api/v1/catalog/cards`), поиск (`/api/v1/products/search`), аудит, авторитетный checkout quote.
  - `catalog-owner-worker` — потребитель событий `Identity` из RabbitMQ с дедупликацией через `IdentityEventInbox` и раздельной версионностью роли и активности (устойчив к доставке событий вне порядка).
  - `catalog-outbox-worker` — публикация событий из MS SQL Outbox (`UPDLOCK, READPAST`) с частичной фиксацией подтверждённого префикса пакета.
  - `catalog-search-worker` — асинхронная индексация карточек в **OpenSearch 2.18**.
  - `catalog-readmodel-worker` — поддержка денормализованной проекции витрины в **PostgreSQL** (`catalog-db`) с фильтрацией только активных товаров активных владельцев.
  - `catalog-migrator` — миграция MS SQL, PostgreSQL, OpenSearch-алиасов и бакета S3.
- **Хранилища:** **MS SQL Server 2022** (Event Store + RCSI для write-потока и версионного контроля конкуренции), **PostgreSQL 18** (`catalog-db` для быстрой курсорной витрины с read-replica и шардированием по `tenant_id`), **OpenSearch 2.18** (полнотекстовый поиск), **Redis 8.2** (кэш поиска и Read-Model с Lua fencing-арендой), **MinIO S3** (чанки изображений).
- **Документация:** [`backend/services/Catalog/README.md`](backend/services/Catalog/README.md) · [`docs/architecture/catalog-highload-spec.md`](docs/architecture/catalog-highload-spec.md).

### 2.4. `Order` — корзина, идемпотентный Checkout и оркестрация Saga
**Назначение:** управление корзиной покупателя, детерминированный идемпотентный checkout, жизненный цикл заказа и координация распределённой транзакции между сервисами.
- **Хосты (Bulkhead):**
  - `order-api` (HTTP `:5003` + gRPC `:8081`) — операции с корзиной, checkout с проверкой fingerprint, чтение истории заказов; интеграция с `Catalog` через типизированный клиент с Token Exchange V2 и защитным лимитом тела ответа.
  - `order-outbox-worker` — публикация доменных событий заказов в **Apache Kafka 3.9**.
  - `order-saga-worker` — оркестратор **MassTransit State Machine** с EF Core Inbox/Outbox, сохраняемыми таймаутами, retry временных ошибок и обработкой поздних компенсаций.
  - `order-migrator` — раздельная миграция `order-db` и `order-saga-db`.
- **Хранилища:** две физически изолированные БД PostgreSQL 18 — `order-db` (корзины, заказы, идемпотентность, доменный outbox) и `order-saga-db` (состояния саги и транспортный Inbox/Outbox MassTransit), чтобы интенсивный поллинг саги не конкурировал с пользовательскими запросами по I/O и блокировкам.
- **Документация:** [`backend/services/Order/README.md`](backend/services/Order/README.md) · [`docs/architecture/order-highload-spec.md`](docs/architecture/order-highload-spec.md).

### 2.5. `Inventory` — авторитетные остатки, резервы и полиглотный Read-Model
**Назначение:** строгий учёт складских остатков с инвариантом `0 <= reserved <= quantity`, конкурентное резервирование горячих SKU, выделение, освобождение и быстрые чтения проекций.
- **Хосты (Bulkhead):**
  - `inventory-api` (HTTP `:5004`) — чтение проекций остатков/резервов из **MongoDB** (с заголовками свежести `X-Inventory-Projection-Version` и `X-Inventory-Projection-Age-Ms` + опциональный `503` при нарушении бюджета свежести `10s`), инициализация нулевого остатка и аудитируемые корректировки в PostgreSQL.
  - `inventory-saga-worker` — обработчик команд саги `Reserve / Allocate / Release` (присоединяется к транзакции MassTransit `inventory_inbox`) + фоновый **TTL-sweep** просроченных резервов (`FOR UPDATE SKIP LOCKED`) + метрики `InventorySagaMetrics`.
  - `inventory-outbox-worker` — ретрансляция полного снимка остатков и событий резервов из PostgreSQL Outbox в **Apache Kafka** с частичной фиксацией префикса и метриками `InventoryOutboxMetrics`.
  - `inventory-readmodel-worker` — консьюмер Kafka (`CooperativeSticky`, `ReadCommitted`, ручной `StoreOffset/Commit`), поддерживающий коллекции `inventory_stock_views` и `inventory_reservation_views` в MongoDB, с разделением poison-pill (`.dlq.v1`) и временных сбоев MongoDB.
  - `inventory-migrator` — применяет `001_initial.sql`, `002_partition_inventory.sql` (8 hash-партиций `inventory_p0..p7`), обратимую `003_highload_versions_and_autovacuum.sql` (`version`, `fillfactor=80`, autovacuum, индексы retention), EF-миграции `inventory_inbox` и индексы MongoDB.
- **Хранилища:** **PostgreSQL 18** (`inventory-db`, Write DB + 8 hash-партиций + опциональная read-replica + детерминированный FNV-1a `InventoryShardRouter`) и **MongoDB 8.0** (Read-Model с `writeConcern: majority` и монотонным watermark-upsert).
- **Документация:** [`backend/services/Inventory/README.md`](backend/services/Inventory/README.md) · [`docs/architecture/inventory-highload-spec.md`](docs/architecture/inventory-highload-spec.md).

### 2.6. `Support` — тикеты поддержки, веб-панель и Telegram
**Назначение:** приём текстовых и голосовых обращений через веб-панель и Telegram, модерация, переписка в реальном времени и обезличивание по событию деактивации из `Identity`.
- **Хосты (Bulkhead):** `support-api` (`:5005`), `support-web` (`:5006`), `support-ticket-worker`, `support-telegram-worker` (Webhook / Polling), `support-migrator`, а также опциональный профиль `voice` (`support-whisper` + `support-voice-worker` для распознавания аудиосообщений из MinIO S3).
- **Хранилища:** `support-db` (PostgreSQL 18), Redis 8.2 (pub/sub-канал доски тикетов `support:board:events`), RabbitMQ 4.1, MinIO S3 (`support-audio`).
- **Документация:** [`backend/services/Support/README.md`](backend/services/Support/README.md).

---

## 3. Технологический стек и обоснование выбора

Управление версиями пакетов централизовано в [`backend/Directory.Packages.props`](backend/Directory.Packages.props), а общие правила компиляции (`net10.0`, `<Nullable>enable</Nullable>`, генерация XML-документации и `-warnaserror` на `CS1591`) закреплены в [`backend/Directory.Build.props`](backend/Directory.Build.props).

### Runtime и язык: `.NET 10 LTS` (C# 14)
Выбран как высокопроизводительный управляемый runtime с предсказуемой латентностью под высокой конкурентностью:
- **Server GC + DATAS (`DOTNET_gcServer=1`, `DOTNET_GCDynamicAdaptationMode=1`):** адаптивная подстройка размера и числа куч под текущую пропускную способность без ручного перерасхода RAM на простое.
- **Жёсткий потолок кучи (`DOTNET_GCHeapHardLimitPercent=0x4B` = 75%):** синхронизирован с cgroups-лимитами контейнеров (512M для API, 384M для воркеров), оставляя 25% под нативную память, стек потоков и сокеты, исключая OOMKill (`exit 137`).
- **Workstation GC (`DOTNET_gcServer=0`) для миграторов:** минимальный footprint для короткоживущих `--rm` / K8s PreSync Job.
- **Zero-Alloc приёмы в горячем пути:** `[LoggerMessage]` (без боксинга аргументов), стековый `TagList` в OpenTelemetry-метриках, ленивый буфер доменных событий (0 аллокаций при восстановлении агрегатов из БД), `BindAsync` для извлечения актора.

### Polyglot Persistence: почему в проекте 6 разных систем хранения
Вместо попытки «натянуть» одну СУБД на все нагрузки каждый тип данных размещён в оптимальном для него движке:
- **7× PostgreSQL 18.0** (`Npgsql 10.0.3`, `EF Core 10.0.0`, `Pandatech.EFCore.PostgresExtensions 7.0.2`, `Dapper 2.1.100`) — основной реляционный движок для ACID-транзакций, строгих `CHECK`-ограничений, строковых блокировок `FOR UPDATE` / `SKIP LOCKED`, hash-партиционирования (`inventory_p0..p7`) и Read-Model витрины Catalog. Физическое разделение на 7 отдельных контейнеров полностью устранило конкуренцию по `shared_buffers`, WAL, autovacuum и пулам соединений (суммарный расход RAM всех 7 инстансов в DEV — всего ~185 MiB).
- **MS SQL Server 2022** (`EF Core SqlServer 10.0.0`) — Event Store для `Catalog` с включённым `RCSI` (Read Committed Snapshot Isolation), фильтрованными индексами Outbox и подсказками `UPDLOCK, READPAST`.
- **MongoDB 8.0** (`MongoDB.Driver 3.14.1`) — документный Read-Model для `Inventory` (`inventory_stock_views` и `inventory_reservation_views` со встроенными строками `lines`), оптимизированный под точечные чтения по `_id` за один сетевой вызов без `JOIN`, с поддержкой `writeConcern: majority` и hashed sharding.
- **OpenSearch 2.18** (`OpenSearch.Client 2.3.0`) — полнотекстовый поиск, фильтрация и фасеты каталога с нулевым влиянием на write-нагрузку Event Store.
- **Redis 8.2** (`StackExchange.Redis 3.4.35`) — высокоскоростное хранилище зашифрованных BFF-сессий, межрепличного кэша Catalog (с атомарными Lua-скриптами аренды от cache stampede) и pub/sub-событий доски Support.
- **MinIO S3** (`AWSSDK.S3 4.1.2`) — объектное хранилище бинарных артефактов (чанки медиатоваров Catalog и аудиосообщения Support), вынесенное за пределы реляционных БД.

### Межсервисный транспорт: gRPC, Apache Kafka и RabbitMQ + MassTransit
Разделение коммуникаций по их природе исключает смешение паттернов:
- **gRPC `h2c` (`Grpc.AspNetCore 2.85.0`, `Google.Protobuf 3.36.2`)** — синхронные внутренние вызовы на горячем пути (`Storefront → Catalog / Order / Identity`, `Order → Catalog`) с бинарной сериализацией Protobuf и мультиплексированием поверх HTTP/2.
- **Apache Kafka 3.9 KRaft (`Confluent.Kafka 2.16.0`)** — долговечный партиционированный журнал доменных событий (`Order`, `Inventory`), обеспечивающий строгий порядок в рамках ключа агрегата (`ProductId` / `OrderId`), возможность replay проекций и явную изоляцию poison-pill в `.dlq.v1`.
- **RabbitMQ 4.1 (`RabbitMQ.Client 7.2.2`) + MassTransit 8.5.12** — командная маршрутизация и оркестрация распределённой саги (`Order ↔ Inventory`), а также публикация с `publisher confirms`, `mandatory routing` и транзакционным EF Core Inbox/Outbox.

### Безопасность, Observability и DevOps
- **Keycloak 26.1 (HTTPS `:8443`) + `System.IdentityModel.Tokens.Jwt 8.23.0`** — централизованный OIDC/JWKS-провайдер и Standard Token Exchange V2.
- **OpenTelemetry 1.21.0 + OTel Collector 0.118 + Prometheus 3.1 + Loki 3.3 + Tempo 2.7 + Grafana 11.5** — единая корреляция метрик, логов и распределённых трейсов по `trace_id` и `request_id` (Exemplars).
- **Docker Compose v2, Kubernetes, Kustomize, Helm, ArgoCD, Jenkins LTS (JDK 21), xUnit 2.9.3, Testcontainers 4.17.0, Grafana k6** — сквозной цикл от локальной разработки и модульных/интеграционных тестов до воспроизводимого нагрузочного SLO Quality Gate и GitOps-доставки.

---

## 4. Применяемые архитектурные и инженерные подходы

### 4.1. Clean Architecture, DDD и Architecture Guardrails
Каждый микросервис организован строго в три зоны (`src/Core`, `src/Infrastructure`, `src/Hosts`):
- **Ядро (`Domain`)** зависит только от `ProductsFlow.Kernel.Domain`. Агрегаты наследуют `Entity<TId>`, создаются и изменяются через фабричные методы, возвращающие `Result<T, DomainError>` (`CSharpFunctionalExtensions 3.7.0`), инварианты выражены в Value Objects (`ProductId`, `OrderId`, `PositiveQuantity`, `Money` и др.) и Smart Enums. Текущее время всегда передаётся явно через `TimeProvider` — скрытые вызовы `DateTime.UtcNow` запрещены.
- **Автоматические архитектурные тесты** в каждом сервисе проверяют на каждом запуске `dotnet test`: отсутствие циклических и межсервисных ссылок, отсутствие `Microsoft.AspNetCore` в воркерах и миграторах, изоляцию ReadModel-воркеров от Write DB и чистоту доменного слоя.

### 4.2. CQRS без MediatR (`Scrutor`) и REPR Minimal API
Вместо MediatR используется лёгкий самописный интерфейс `ICommandHandler` / `IQueryHandler` с автоматическим декорированием через **`Scrutor 7.0.0`**:
1. **Logging Decorator** — структурированный лог выполнения команды/запроса и времени отклика.
2. **Metrics Decorator** — запись OpenTelemetry счётчиков и гистограмм по имени обработчика и исходу.
3. **Validation Decorator** — запуск `Singleton IValidator<T>` (`FluentValidation 12.1.1`) до входа в бизнес-логику.
4. **Handler** — чистая прикладная логика.

HTTP-слой построен по паттерну **REPR** (Request-Endpoint-Response): каждый маршрут — отдельный компактный класс `IEndpoint`, регистрируемый автоматически через `Scrutor`. Валидаторы и бизнес-правила не дублируются в HTTP-слое; ошибки домена централизованно преобразуются в единый JSON-конверт (`snake_case`).

### 4.3. Event Sourcing, полиглотный CQRS и закрытие разрывов проекций
- В **Catalog** источником истины является поток событий агрегата `Product` в MS SQL Server 2022 (`RCSI`), из которого строятся независимые проекции для курсорной витрины (PostgreSQL) и поиска (OpenSearch).
- В **Inventory** write-модель хранится в партиционированном PostgreSQL, а чтения обслуживаются из MongoDB. Для исключения рассинхронизации проекций при резервировании и освобождении (`inventory-highload-spec.md §4`) введена **монотонная версия агрегата** (`version bigint` в `inventory` и `reservations`), не зависящая от последовательности `outbox_id`, номера шарда или часов сервера. Каждая мутация (`CreateZero`, `Adjust`, `Reserve`, `Release`) атомарно публикует полный снимок `(quantity, reserved, projection_version)`. В `MongoInventoryReadModelStore` выполняется условный watermark-upsert (`projection_version < incoming`), а при конкурентном `DuplicateKey (E11000)` документ перечитывается и при необходимости обновляется повторно, чтобы свежая версия никогда не была отброшена.

### 4.4. Transactional Outbox / Inbox, Saga и Bulkhead Isolation
- **Атомарность бизнес-данных и событий:** все сервисы сохраняют бизнес-изменения, аудит и исходящие события в `outbox_messages` в рамках одной транзакции БД (включая `savepoint`-обработку ожидаемых дубликатов).
- **Устойчивый Outbox Relay:** воркеры захватывают пакеты через `FOR UPDATE SKIP LOCKED` (PostgreSQL) / `UPDLOCK, READPAST` (MS SQL), используют экспоненциальный backoff до 5 минут и выполняют **частичную фиксацию уже подтверждённого брокером префикса** при обрыве посреди пакета (сокращая дублирование и время удержания блокировок). Для быстрой фоновой очистки подтверждённых записей созданы фильтрованные индексы `WHERE published_at IS NOT NULL`.
- **Классификация ошибок Kafka:** в `InventoryKafkaEventProcessor` невалидный конверт или битый payload (`InventoryInvalidPayloadException`, `JsonException`, `FormatException`) немедленно отправляются в `.dlq.v1` с фиксацией offset (не блокируя партицию), тогда как временный сбой MongoDB пробрасывается без продвижения offset до восстановления зависимости.
- **Bulkhead Isolation:** каждый воркер (`outbox`, `saga`, `owner`, `search`, `readmodel`, `keycloak`, `ticket`, `telegram`, `voice`) вынесен в отдельный процесс и контейнер. Всплеск очереди поиска OpenSearch или ребалансировка Kafka не могут исчерпать ThreadPool или память API-хостов.

### 4.5. Highload-механики, кэширование, БД-тюнинг и готовность к шардированию
В платформе реализованы две комплексные highload-спецификации:
- **Catalog Highload ([`catalog-highload-spec.md`](docs/architecture/catalog-highload-spec.md), 111/111 тестов):**
  - *Защита от Cache Stampede:* межрепличная аренда в Redis с атомарными Lua-скриптами (fencing-токен проверяется при записи и освобождении ключа), TTL jitter в рамках бюджета видимости и signed-URL.
  - *Защита от перегрузки зависимостей:* раздельные семафоры конкурентности для OpenSearch и PostgreSQL Read-Model, возвращающие быстрый управляемый `503` (`CatalogCapacityExceededException`) при насыщении.
  - *Масштабирование чтений:* маршрутизация на PostgreSQL read-replica с фоновым контролем свежести (`ReplicaFreshnessMonitorService`), ограниченным fallback на primary и версионированным шардированием `tenant_id → shard_id` (`CatalogReadModelShardRouter`).
- **Inventory Highload ([`inventory-highload-spec.md`](docs/architecture/inventory-highload-spec.md), 50/50 тестов):**
  - *Тюнинг PostgreSQL 18 (обратимая миграция `003`):* `fillfactor = 80` на всех 8 партициях `inventory_p0..p7` (включает HOT-обновления на горячих SKU без обновления индексов), агрессивный per-table `autovacuum` (`scale_factor = 0.01..0.03`) на `inventory`, `reservations` и `outbox_messages`, фильтрованные индексы retention.
  - *Долговечность и свежесть MongoDB:* `writeConcern: majority` (`journal: true`), `ReadPreference` с ограниченной устарелостью (`≥ 90s`), заголовки `X-Inventory-Projection-Version` / `X-Inventory-Projection-Age-Ms` и опциональный контракт `503 inventory_projection_stale` при превышении бюджета свежести `10s`.
  - *Готовность к HA и шардированию записи:* отдельная строка подключения `ReadOnlyConnectionString` для аудита/отчётов при строгом удержании записи на primary, а также детерминированный `InventoryShardRouter` (FNV-1a 64-bit `product_id → shard_id`, fencing старого writer `IsWritable=false`, детекция межшардовых заказов `RequiresCoordinator`).
- **Устранение лог-шума EF Core:** на всех 19 хостах (в Compose и всех Helm-шаблонах) закреплён `Logging__LogLevel__Microsoft.EntityFrameworkCore.Database.Command=Warning`, что сократило холостые аллокации Gen0 и полностью убрало паразитный поток SQL-логов уровня `Information` в Loki (0 записей под нагрузкой).

### 4.6. Безопасность и production hardening
- **Единый внешний периметр:** в production Compose и Kubernetes наружу открыт только `Storefront` (за TLS reverse-proxy / Ingress); внутренние пространства имён в K8s закрыты Zero-Trust `NetworkPolicies`.
- **Hardening контейнеров (`deploy/docker/prod/*` и Helm):** `read_only: true`, `tmpfs: /tmp:noexec,nosuid`, `cap_drop: [ALL]`, `no-new-privileges:true`, `runAsNonRoot: true`, `seccompProfile: RuntimeDefault`, `stop_grace_period: 30s` (graceful shutdown), ротация JSON-логов, неизменяемые теги образов (`pull_policy: always`).
- **Разделение прав доступа к БД:** отдельные учётные записи для одноразовых миграторов (`DDL`), боевых сервисов (`DML`) и read-реплик (`RO`).

---

## 5. Групповая оркестрация: Docker Compose, Kubernetes, ArgoCD и Jenkins

Изначальный монолитный стек из 41 контейнера в одном проекте был реорганизован в **9 независимых логических групп (+ `10-loadtest`)**, синхронизированных 1-к-1 между Docker Compose, Kubernetes и Jenkins. Полная матрица групп, портов и команд описана в **[`deploy/README.md`](deploy/README.md)**.

### Docker Compose (`deploy/docker/`)
- **8 активных рабочих групп + 2 опциональных:** `01-infra`, `02-observability`, `03-identity`, `04-catalog`, `05-order`, `06-inventory`, `07-support`, `08-storefront`, а также `09-ci` (Jenkins) и `10-loadtest` (k6).
- **Чистые имена контейнеров без суффикса `-1`:** в DEV используется префикс `pf-` (`pf-keycloak`, `pf-catalog-api`, `pf-inventory-db`, `pf-grafana`), в TEST — `pf-test-*` (смещённые порты `:18080`, `:15001–15006`, позволяющие держать DEV и TEST параллельно), в PROD — `pf-prod-*` (`deploy/docker/prod/*`).
- **Единый оркестратор [`stack.sh`](deploy/docker/scripts/stack.sh) и [`bootstrap-group.sh`](deploy/docker/scripts/bootstrap-group.sh):** управляют как всей платформой (`GROUP=all`), так и одной/несколькими группами (`GROUP=infra,identity,catalog`), автоматически создают общую сеть и запускают все `init`/`migrator` задачи с `--rm` (в `docker ps -a` остаётся **0 `Exited`-контейнеров**).

### Kubernetes и ArgoCD (`deploy/k8s/`)
- **9 изолированных Namespaces** (`productsflow-infra`, `productsflow-observability`, `productsflow-identity`, `productsflow-catalog`, `productsflow-order`, `productsflow-inventory`, `productsflow-support`, `productsflow-storefront`, `productsflow-ci`) с межгрупповой матрицей Zero-Trust [`cross-namespace-policies.yaml`](deploy/k8s/network-policies/cross-namespace-policies.yaml).
- **Kustomize-группы и overlays (`dev` / `test` / `prod`):** переиспользуют существующие манифесты `backend/services/*/k8s/*.yaml` без дублирования (+ добавлен standalone-манифест для `Storefront`).
- **GitOps через ArgoCD App-of-Apps (`deploy/k8s/argocd/`):** 9 приложений с упорядоченным деплоем по `sync-wave` (`0` infra/observability → `1` identity → `2` catalog/order/inventory/support → `3` storefront → `4` ci), подключающие 6 Helm-чартов микросервисов.

### Jenkins CI/CD (`deploy/jenkins/`)
- **Автоконфигурация из кода (JCasC + Job DSL):** при запуске `make ci-up` контроллер `pf-jenkins` (лимит **16 ГБ RAM**, JVM `-Xms512m -Xmx14g -XX:+UseG1GC`) автоматически настраивает тёмную тему, компактный CSS [`productsflow-theme.css`](deploy/jenkins/theme/productsflow-theme.css) (`simple-theme-plugin`, уменьшенные 20px-иконки summary) и создаёт дерево папок **`productsFlow/`**:
  - `productsFlow/platform/` → `full-stand-k6` (полный эфемерный CI-стенд + параллельный Readiness Gate + k6 + автоуборка), `k6-loadtest` (быстрый 4-этапный прогон k6 против DEV/TEST), `k8s-deploy` (Helm / Kustomize).
  - `productsFlow/infra/` → `infra`, `observability`.
  - `productsFlow/services/` → `identity`, `catalog`, `order`, `inventory`, `support`, `storefront`.
- **Визуализация пайплайнов:** установлены `pipeline-graph-view`, `pipeline-stage-view`, `ansicolor` и `antisamy-markup-formatter`. Пайплайн `k6-loadtest` рендерит прямо на странице сборки встроенный HTML-дашборд ([`render-k6-card.jq`](deploy/jenkins/theme/render-k6-card.jq)) с 5 KPI-плитками, таблицами проверок (с прогресс-барами), SLO-порогов, задержек по сценариям и ссылками на Grafana.

---

## 6. Наблюдаемость (LGTM) и результаты нагрузочного тестирования (k6 + CLR)

Все **19 `.NET 10` хостов** экспортируют метрики, структурные логи и распределённые трейсы по OTLP gRPC в **OTel Collector → Prometheus / Loki / Tempo → Grafana** (`http://localhost:3000`). Подробная схема SLI/SLO описана в [`backend/observability/README.md`](backend/observability/README.md).

### 5 автоматически провизионируемых дашбордов Grafana (папка `ProductsFlow`)
1. **Fleet Health & Microservices Overview** (`/d/productsflow-fleet-health`) — единая матрица всех 19 хостов: RPS, 4xx/429/5xx, P95, CPU, RAM, GC Gen0/1/2, ThreadPool Queue, Kestrel.
2. **Top Hotspots, Errors & Events** (`/d/productsflow-top-hotspots`) — топ-N медленных маршрутов, ошибок, `.NET`-исключений, метрик CQRS/Cache/OpenSearch/Outbox и категорий логов Loki.
3. **Logs (Loki) & Traces (Tempo) Explorer** (`/d/productsflow-logs-traces`) — централизованный поиск логов с кликабельным переходом по `trace_id` в Tempo.
4. **k6 Load Testing & Capacity** (`/d/productsflow-k6-loadtest`) — клиентские метрики `k6` (VUs, RPS, P99, checks) рядом с серверной нагрузкой Storefront/Catalog/Inventory.
5. **Highload RED / USE & SLO** (`/d/productsflow-highload-slo`) — фокусный SLO-дашборд по выбранному сервису.

### Подтверждённые результаты нагрузочных прогонов и профилирования CLR
Полный отчёт с разбором CPU, Memory, GC (Gen0/1/2/LOH/DATAS), ThreadPool, Lock Contention и инструкциями по `dotnet-counters` / `dotnet-trace` / `dotnet-gcdump` / `dotnet-dump` — в **[`backend/loadtests/LOADTEST_REPORT.md`](backend/loadtests/LOADTEST_REPORT.md)**:

- **Storefront BFF (5-минутный прогон, `25 VUs`, 7 изолированных PostgreSQL 18):**
  - **37 131** запросов (**123.76 RPS**), **0 ошибок `5xx`**, **0 прерванных итераций**.
  - P95 успешных ответов (`expected_response:true`): **`5.10 ms`**; `catalog` P99: **`5.28 ms`** (снизился почти вдвое после перехода с 1 PG на 7 PG); `search` P99: **`5.68 ms`**; `cart_read` P99: **`4.64 ms`**.
  - `.NET 10` CLR: **0 сборок GC Gen2**, **0 элементов в очереди ThreadPool** на всех 19 хостах; суммарный RAM всех 7 контейнеров PostgreSQL 18 — **~185 MiB**.
- **Catalog API (`k6/catalog.js` после внедрения `catalog-highload-spec.md`):**
  - Read-Model список (`/api/v1/catalog/cards`): avg **`2.10 ms`**, P95 **`4.41 ms`**, **P99 = `12.45 ms`** (SLO `< 100 ms`, запас 8×), Redis Read-Model cache hit **`99.3%`**.
  - OpenSearch поиск (`/api/v1/products/search`): avg **`1.77 ms`**, P95 **`4.40 ms`**, **P99 = `18.82 ms`** (SLO `< 200 ms`, запас 10×), Redis Search cache hit **`97.7%`**.
  - Паразитных EF Core SQL-логов уровня `Information` в Loki: **`0`**.
- **Тестовое покрытие highload-контуров (`Release -warnaserror`, 0 warnings):** `Catalog` — **111/111** тестов, `Inventory` — **50/50** тестов, полная сборка `ProductsFlow.sln` — **0 ошибок, 0 предупреждений**.

---

## 7. Быстрый старт и рабочие команды

### Первый запуск DEV-стенда
```bash
# 1. Создать .env и .env.test, сгенерировать dev TLS-сертификат Keycloak и провалидировать
#    все 10 DEV + 10 TEST + 7 PROD Compose-групп и 31 YAML-манифест K8s/Jenkins
make env certs check-all

# 2. Последовательно собрать Docker-образы (защита от OOM BuildKit) и поднять все 8 активных групп (41 контейнер pf-*)
make build
make dev-up
```

### Работа с отдельными группами
```bash
make dev-up-group GROUP=catalog                    # поднять только Catalog (DB + MSSQL + --rm мигратор + API + 4 воркера)
make dev-up-group GROUP=infra,identity,catalog     # поднять минимальный срез под разработку
make build-group GROUP=inventory                   # пересобрать образы только одной группы
make dev-logs-group GROUP=catalog SVC=catalog-api  # логи конкретного сервиса в группе
make dev-down-group GROUP=support                  # остановить одну группу, не трогая остальные
make dev-down                                      # остановить все 8 DEV-групп (тома сохраняются)
```

### Изолированный TEST-стенд, Jenkins и k6
```bash
# Параллельный тестовый стенд на смещённых портах (:18080, :15001–15006, Grafana :13000)
make test-up
make test-load K6_SCRIPT=catalog.js K6_VUS=25 K6_DURATION=5m
make test-down

# Локальный Jenkins с визуальным Pipeline Graph View и папкой productsFlow/
make ci-up                                         # http://localhost:8092 (admin / productsflow_dev_jenkins)
make ci-down

# Быстрый запуск k6 против DEV из CLI
make loadtest K6_SCRIPT=storefront.js K6_VUS=25 K6_DURATION=5m
```

### Локальная сборка `.NET 10`, тесты и портал документации
```bash
make dotnet-build                                  # сборка всего ProductsFlow.sln в Release (-warnaserror)
make test                                          # быстрые unit / contract / architecture тесты (без Docker)
make test-integration                              # интеграционные тесты Testcontainers (требует Docker)
make site-serve                                    # образовательный портал (41 глава) -> http://localhost:8888
```

---

## 8. Структура репозитория и карта документации

```text
.
├── README.md                                      # Главный обзор платформы (вы здесь)
├── Makefile / Jenkinsfile / .env.*.example        # Единая точка управления DEV / TEST / PROD / CI
├── deploy/                                        # Групповая инфраструктура деплоя (см. deploy/README.md)
│   ├── docker/{groups,prod,scripts}/              # 10 DEV/TEST + 7 PROD групп (pf-*), stack.sh, bootstrap-group.sh
│   ├── k8s/{namespaces,network-policies,groups,argocd,overlays}/
│   └── jenkins/{casc,dsl,pipelines,theme}/        # JCasC, Job DSL (productsFlow/*), визуальные пайплайны и CSS
├── infra/                                         # Конфиги OTel, Prometheus, Loki, Tempo, Grafana, Keycloak, Jenkins Dockerfile
├── docs/
│   ├── architecture/                              # Нагрузочные спецификации (highload-capacity, bff, catalog, inventory, order)
│   ├── education/                                 # 11 инженерных практикумов по архитектуре, БД, шардированию и паттернам
│   └── refactoring/                               # Отчёты P0–P4, Event Sourcing, production rollout checklist
├── site/                                          # Статический портал документации (41 глава, тренажёр, калькулятор нагрузки)
└── backend/
    ├── ProductsFlow.sln                           # Единое решение .NET 10
    ├── Directory.Build.props / Directory.Packages.props
    ├── libs/                                      # Общие библиотеки (Kernel, Contracts, Observability, Security, Persistence, Messaging)
    ├── observability/                             # 5 Grafana-дашбордов и документация SLI/SLO
    ├── loadtests/                                 # k6-сценарии (storefront, catalog, inventory, order, identity, support) + LOADTEST_REPORT.md
    ├── services/                                  # Storefront, Identity, Catalog, Order, Inventory, Support (+ Payment на паузе)
    └── tests/                                     # Межсервисные и общие инфраструктурные тесты
```

### Ключевые документы
- **Групповой деплой (Docker / Kubernetes / ArgoCD / Jenkins):** [`deploy/README.md`](deploy/README.md)
- **Отчёт нагрузочного тестирования и глубокий анализ CLR (CPU/RAM/GC/ThreadPool):** [`backend/loadtests/LOADTEST_REPORT.md`](backend/loadtests/LOADTEST_REPORT.md)
- **Архитектурные и нагрузочные спецификации:** [`highload-capacity-spec.md`](docs/architecture/highload-capacity-spec.md) · [`bff-spec.md`](docs/architecture/bff-spec.md) · [`catalog-highload-spec.md`](docs/architecture/catalog-highload-spec.md) · [`inventory-highload-spec.md`](docs/architecture/inventory-highload-spec.md) · [`order-highload-spec.md`](docs/architecture/order-highload-spec.md)
- **Observability (LGTM + 5 дашбордов):** [`backend/observability/README.md`](backend/observability/README.md)
- **Инженерные практикумы (11 модулей):** [`docs/education/README.md`](docs/education/README.md)
- **Лицензия:** MIT (см. [`LICENSE`](LICENSE))
