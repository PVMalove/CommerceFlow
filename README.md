# ProductsFlow (.NET 10 Highload Microservices Platform)

Микросервисная e-commerce платформа на **.NET 10** с единым BFF-периметром (`Storefront`), Bulkhead-изоляцией фоновых воркеров, честным **Database-per-Service** (7 изолированных контейнеров PostgreSQL 18 + MS SQL Server 2022 + MongoDB 8 + OpenSearch 2.18 + Redis 8.2 + MinIO S3), полноценным LGTM-стеком наблюдаемости, многосредовым Docker Compose (`dev` / `test` / `prod`), CI/CD в Jenkins и нагрузочным тестированием `k6`.

> **Статус сервисов:** активно развиваются и полностью работают **6 сервисов** (`Storefront`, `Identity`, `Catalog`, `Order`, `Inventory`, `Support`). Сервис `Payment` намеренно оставлен на паузе.

---

## Быстрый старт (Групповой Docker Compose / Kubernetes / Jenkins + Makefile)

Платформа разделена на **9 логических групп (+ `10-loadtest`)**, синхронизированных 1-к-1 между **Docker Compose** (`deploy/docker/`), **Kubernetes Namespaces + Kustomize + ArgoCD** (`deploy/k8s/`) и **Jenkins JCasC + Job DSL** (`deploy/jenkins/`). Подробная матрица групп, правила именования, команды и верификация описаны в [`deploy/README.md`](deploy/README.md):

- **Имена Docker-контейнеров без суффикса `-1`:** `pf-<service>` (`pf-keycloak`, `pf-catalog-api`, `pf-catalog-db`, `pf-grafana` и т.д.; в `test` — `pf-test-*`, в `prod` — `pf-prod-*`).
- **Группы Docker Compose (проекты) и Kubernetes Namespaces:** `productsflow-infra`, `productsflow-observability`, `productsflow-identity`, `productsflow-catalog`, `productsflow-order`, `productsflow-inventory`, `productsflow-support`, `productsflow-storefront`, `productsflow-ci` (+ одноразовый `productsflow-loadtest`).
- **Папки Jenkins UI (автопровизионинг через JCasC + Job DSL):** `productsFlow/platform`, `productsFlow/infra`, `productsFlow/services`.
- Все одноразовые `init` и `migrator` задачи запускаются через [`deploy/docker/scripts/bootstrap-group.sh`](deploy/docker/scripts/bootstrap-group.sh) с `--rm` и **автоматически удаляются** сразу после отработки.

| Окружение | Файлы и оркестратор | Порты | Команды |
| :--- | :--- | :--- | :--- |
| **DEV** (локальная разработка) | `deploy/docker/groups/01..10.compose.yml` + `.env` | Storefront `:8080`, APIs `:5001–5006`, 7× PostgreSQL `:5432–5438`, Grafana `:3000`, Jenkins `:8090` | `make dev-up`, `make dev-up-group GROUP=catalog`, `make dev-down-group GROUP=catalog`, `make ci-up` |
| **TEST** (изолированный стенд + `k6`) | `deploy/docker/groups/01..10.compose.yml` + `.env.test` | Смещённые порты: Storefront `:18080`, APIs `:15001–15006`, 7× PG `:15432–15438`, Grafana `:13000` (параллельно с DEV) | `make test-up`, `make test-up-group GROUP=infra,identity,catalog`, `make test-load K6_DURATION=5m K6_VUS=25`, `make test-down` |
| **PROD** (hardened production) | `deploy/docker/prod/03..09.prod.yml` + `.env.prod` | Внешний порт открыт **только** у Storefront (`read_only: true`, `cap_drop: [ALL]`, лимиты CPU/RAM, immutable images) | `make prod-check`, `make prod-migrate`, `make prod-up`, `make prod-up-group GROUP=catalog` |
| **Kubernetes / ArgoCD** | `deploy/k8s/{namespaces,network-policies,groups,argocd,overlays}` | 9 изолированных Namespaces `productsflow-*`, Cross-Namespace NetworkPolicies, App-of-Apps с `sync-wave` 0..4 | `make k8s-check`, `make k8s-apply-group GROUP=catalog ENV=dev` |

```bash
# 1. Создать .env / .env.test, dev TLS-сертификаты Keycloak и провалидировать все 17 Compose-групп + K8s/Jenkins YAML
make env certs check-all

# 2. Собрать образы (последовательно, без OOM BuildKit) и поднять все 8 активных DEV-групп (41 контейнер `pf-*`)
make build
make dev-up

# Или поднять / перезапустить только выбранную группу:
make dev-up-group GROUP=catalog
make dev-logs-group GROUP=catalog SVC=catalog-api

# 3. Запустить нагрузочный тест k6 (метрики стримятся в Prometheus/Grafana)
make loadtest K6_DURATION=5m K6_VUS=25
```

---

## Изолированные БД (Database-per-Service) и Polyglot Persistence

В [`docker-compose.infra.yml`](docker-compose.infra.yml) каждый сервис владеет **собственным контейнером PostgreSQL 18** и отдельным томом:

| Владелец | PostgreSQL 18 контейнер | БД (`POSTGRES_DB`) | DEV / TEST порт | Дополнительные хранилища |
| :--- | :--- | :--- | :---: | :--- |
| **Identity** | `identity-db` | `identity` | `5432` / `15432` | Keycloak 26 (HTTPS `:8443`), RabbitMQ |
| **Catalog** | `catalog-db` | `catalog_read` | `5433` / `15433` | MS SQL Server 2022 (Event Store + RCSI), OpenSearch 2.18, Redis 8.2, MinIO S3 |
| **Order** | `order-db` | `orders` | `5434` / `15434` | Kafka 3.9 (KRaft) |
| **Order Saga** | `order-saga-db` | `order_saga` | `5435` / `15435` | RabbitMQ (MassTransit Saga) |
| **Inventory** | `inventory-db` | `inventory` | `5436` / `15436` | MongoDB 8.0 (CQRS Read-Model), Kafka 3.9, RabbitMQ |
| **Support** | `support-db` | `support` | `5437` / `15437` | Redis 8.2 (Streams/Realtime), RabbitMQ, MinIO S3, опц. Whisper |
| **Keycloak** | `keycloak-db` | `keycloak` | `5438` / `15438` | — |
| **Storefront (BFF)** | — (stateless) | — | `:8080` / `:18080` | Redis 8.2 (AES-256-GCM сессии + кэш витрины), gRPC `h2c` к API |

---

## Observability (LGTM-стек + 5 дашбордов Grafana)

Все 19 `.NET 10` хостов (6 API + 13 Bulkhead-воркеров) отправляют метрики, логи и трейсы по OTLP gRPC в **OpenTelemetry Collector → Prometheus / Loki / Tempo → Grafana** (`http://localhost:3000`). Подробнее — в [`backend/observability/README.md`](backend/observability/README.md).

Автоматически провизионируемые дашборды (папка **ProductsFlow**):
1. **Fleet Health & Microservices Overview** (`http://localhost:3000/d/productsflow-fleet-health`) — единая матрица всех 19 хостов: RPS, 4xx/429/5xx, P95, CPU, RAM, GC, ThreadPool, Kestrel.
2. **Top Hotspots, Errors & Events** (`http://localhost:3000/d/productsflow-top-hotspots`) — Топ-N маршрутов, ошибок, `.NET`-исключений, CQRS/OpenSearch/Cache/Outbox-метрик, Tempo-спанов и категорий логов Loki.
3. **Logs (Loki) & Traces (Tempo) Explorer** (`http://localhost:3000/d/productsflow-logs-traces`) — централизованный поиск логов с кликабельным переходом по `trace_id` в Tempo.
4. **k6 Load Testing & Capacity** (`http://localhost:3000/d/productsflow-k6-loadtest`) — клиентские метрики `k6` (VUs, RPS, P99, checks) рядом с серверной нагрузкой Storefront/Catalog.
5. **Highload RED / USE & SLO** (`http://localhost:3000/d/productsflow-highload-slo`) — фокусный SLO-дашборд по выбранному сервису.

---

## Нагрузочное тестирование (`k6`) и CI/CD (`Jenkinsfile`)

- **Актуальный отчёт по прогонам и CLR-профилированию (CPU, Memory, GC, ThreadPool):** [`backend/loadtests/LOADTEST_REPORT.md`](backend/loadtests/LOADTEST_REPORT.md) (3 прогона Storefront, включая 5-минутный тест `25 VUs` на 7 изолированных PostgreSQL: **37 131** запросов @ **123.76 RPS**, **0 `5xx`**, `expected_response:true` P95 **5.10 ms**, GC Gen2 = **0**, ThreadPool Queue = **0**, суммарный RAM всех 7 PostgreSQL **~185 MiB**; плюс прямой прогон `k6/catalog.js` после внедрения highload-контура Catalog: `list` P99 **12.45 ms**, `search` P99 **18.82 ms**, Read-Model cache hit **99.3%**, EF Core SQL `Information` logs = **0**).
- **Масштабирование Catalog Highload:** [`docs/architecture/catalog-highload-spec.md`](docs/architecture/catalog-highload-spec.md) — реализованы частичная фиксация Outbox + фильтрованные индексы MS SQL, обратимая миграция `autovacuum` PostgreSQL Read-Model, `EF Core=Warning`, межрепличная аренда Redis (Lua fencing-токены + бюджеты конкурентности с `503`) для поиска и Read-Model, read-реплики с контролем свежести и версионированное шардирование `tenant_id → shard_id` (`111/111` юнит-тестов).
- **CI/CD пайплайн:** корневой [`Jenkinsfile`](Jenkinsfile) поддерживает режимы `TARGET_ENV=test|dev|prod` (сборка, `.NET 10` unit/arch тесты, `helm lint`, эфемерный test-стенд с автоудалением init/migrator, k6 SLO Gate и гарантированная очистка `down -v`). Локальный Jenkins Controller поднимается через `make dev-up-ci` / `make prod-up-ci`.
- **Образовательный портал документации (41 глава, тренажёр, глоссарий, калькулятор нагрузки):** исходники в `site/`, локальный предпросмотр через `make site-serve` (`http://localhost:8888`), автодеплой в GitHub Pages настроен в `.github/workflows/pages.yml`.

---

## Структура репозитория

```text
.
├── deploy/
│   ├── docker/{groups,prod,scripts}/   # 10 DEV/TEST + 7 PROD групп (`pf-*`), stack.sh, bootstrap-group.sh
│   ├── k8s/{namespaces,network-policies,groups,argocd,overlays}/  # 9 K8s Namespaces + App-of-Apps
│   └── jenkins/{casc,dsl,pipelines}/   # JCasC, Job DSL (`productsFlow/*`) и групповые Jenkinsfile
├── Makefile / Jenkinsfile
├── infra/                    # OTel, Prometheus, Loki, Tempo, Grafana, Keycloak, Jenkins Dockerfile
├── site/                     # Статический портал документации (41 глава)
├── docs/                     # Архитектурные спецификации и ADR
└── backend/
    ├── ProductsFlow.sln
    ├── libs/                 # общие библиотеки (Kernel, Observability, Security, Contracts)
    ├── observability/        # 5 Grafana-дашбордов и документация SLI/SLO
    ├── loadtests/            # k6-сценарии + LOADTEST_REPORT.md
    ├── services/             # Storefront, Identity, Catalog, Order, Inventory, Support (+ Payment на паузе)
    └── tests/                # общие и межсервисные тесты
```

---

## Исторические заметки переноса (C# / .NET 10)

Первоначальный источник переноса: локальный `/home/malove/Projects/Code/Python/ProductsFlow`, ветка `integration/order-service`, коммит `eacc743d420b86aded9b7db2a22deafaa03bb118` (issue #363).

Сервисы не ссылаются на проекты других сервисов; общие библиотеки не зависят от сервисов. Внутри доменных проектов типы распределены по назначению: `Aggregates`, `Entities`, `ValueObjects`, `DomainEvents`, `Repositories` и другим папкам. Каждый публичный тип размещается в отдельном файле с соответствующим именем; приватные поля именуются в camelCase без префикса `_`. Пространства имён отражают назначение папок.

## Состояние переноса

В решении присутствуют доменные библиотеки всех шести сервисов и частично перенесённые общие библиотеки:

- Identity: пользователь, проверка email и пароля, события жизненного цикла.
- Catalog: товар, видимость, проверка доступности для checkout, снимки событий; добавлены EF Core-репозитории, аудит, изображения, проекция владельцев и курсорная витрина.
- Support: тикеты, сообщения, переходы статуса и анонимизация.
- Inventory: остатки, резервирование, allocation и события резерва.
- Payment: авторизация, void, capture и сверка неизвестного результата.
- Order: корзина, отпечаток checkout, переходы саги и событие завершения.

Агрегаты можно восстановить из снимка состояния без повторного создания событий. Определены интерфейсы репозиториев и Unit of Work. Для событий добавлены метаданные и формирование payload; перенесённые инфраструктурные адаптеры сохраняют их в outbox вместе с бизнес-данными.

Для операций Inventory, Payment, Catalog, Support, корзины Order и валидации и переходов Identity используется `CSharpFunctionalExtensions` 3.7.0 с `DomainError`; самописный контейнер `Result` удалён. Прочие части ещё используют исключения или `bool`.

Перенос `backend/libs` начат: Kernel.Platform содержит пагинацию, HTTP-конверты, модели inbox/outbox, команды, логику повторов и описание топологии. Добавлены адаптеры RabbitMQ (создание топологии, подтверждаемая публикация событий и команд, потребитель команд) и PostgreSQL (захват и обновление outbox, запись событий и атомарный inbox). Проверки на изолированных контейнерах подтверждают маршрутизацию, publisher confirms, откат, `SKIP LOCKED`, дедупликацию inbox, повтор и DLQ для потребителя команд, передачу trace context и путь PostgreSQL → RabbitMQ. В Observability есть middleware контекста запросов; в TestSupport — фабрики Testcontainers и fake Unit of Work.

Полный перенос общих библиотек не завершён: ещё нужны потребители событий и их подключение к сервисам, миграции и подключение адаптеров к остальным сервисам, метрики, трассировка, форматтеры и полноценные инфраструктурные фикстуры. Описанные тесты не подтверждают поведение всей системы.

В инфраструктуре Identity, Inventory, Payment и Order добавлены PostgreSQL-репозитории и Unit of Work. Для новых отдельных баз этих сервисов подготовлены одноразовые SQL-скрипты `Migrations/001_initial.sql`; автоматического механизма версионирования и миграции существующих баз пока нет. Identity сохраняет аудит и доменные события в той же транзакции, Inventory блокирует остатки и резервы и сохраняет аудит/outbox вместе с мутацией, Payment хранит авторизации и идемпотентные ключи. Order сохраняет корзины, заказы, ключи идемпотентности и историю саги, записывает и публикует команды через отдельный outbox и поддерживает транзакционную дедупликацию входящих событий. Репозитории Identity, Inventory, Payment и Order, а также общий inbox/outbox работают через EF Core без SQL-строк в прикладном коде. Блокировки строк и пропуск занятых записей задаются LINQ-расширениями `ForUpdate` и `LockBehavior.SkipLocked` пакета `Pandatech.EFCore.PostgresExtensions`. Ожидаемые дубликаты обрабатываются по имени ограничения через savepoint EF Core; остальные ошибки БД распространяются вызывающей стороне. Составные операции сохраняют бизнес-данные, аудит и события под общим savepoint. Конфигурации сущностей EF Core вынесены в отдельные классы `Persistence/Configurations` и подключаются через `OrderDbContext`. Модель EF Core пока не описывает всю схему: создание и миграция базы через EF Core не настроены. Регистрация зависимостей доступна через `AddOrderInfrastructure`: фабрика создаёт отдельную DI-область и транзакцию для каждого unit of work, а репозитории используют общий контекст внутри неё. Для outbox необходимо отдельно зарегистрировать `ICommandPublisher`. Детерминированный Mock PSP доступен только при явно заданном непроизводственном окружении.

**Перенос доменного слоя ещё не завершён.** C#-реализация пока использует исключения или `bool` в ряде мест, где источник возвращает `Result` со структурированными ошибками; каталог ошибок и все value object/контракты kernel ещё не перенесены полностью. Совместимость всех ошибок и wire-контрактов с исходным проектом не подтверждена. Тесты проверяют выбранные сценарии, а не полное соответствие Python-версии. Дополнительные требования открытой задачи #363, которые отсутствуют в исходной реализации, также не считаются реализованными.

Добавлены прикладной слой и HTTP API Catalog, application-обработчик checkout Order. Прикладные слои остальных сервисов, их API и общий механизм миграций остаются в переносе. Для отдельного MassTransit-оркестратора Order добавлены worker и собственные EF-миграции; запуск из checkout подключён через общую транзакцию; подключён Inventory Worker, адаптер Payment ещё требуется. Репозитории Catalog подключены к HTTP API; подключение репозиториев остальных сервисов к API и worker-процессам ещё требуется. Снимки и интерфейсы сами по себе не обеспечивают атомарность, идемпотентность и устойчивость саги.

## Проверка

```bash
dotnet test backend/ProductsFlow.sln -c Release
# Отдельный набор с Docker (PostgreSQL и RabbitMQ), вне основного solution:
dotnet test backend/tests/ProductsFlow.Infrastructure.IntegrationTests -c Release
```

Исходный проект распространяется под лицензией MIT; см. LICENSE.

Архитектурные ориентиры из локального `dx3mirror`: отдельный контекст для сервиса, классы конфигураций сущностей и регистрация репозиториев внутри инфраструктурного проекта (Warehouse, DDD-Example, EventSourcingExample). В Payment добавлены `PaymentDbContext`, конфигурация авторизации и `AddPaymentInfrastructure`; фабрика unit of work создаёт отдельную DI-область на транзакцию. Чтение, создание и обновление авторизаций выполняются через EF Core; повторная вставка восстанавливает транзакцию через savepoint, а блокировка выражена LINQ-расширением `ForUpdate`. Схемой по-прежнему управляют одноразовые SQL-скрипты для новых баз; EF-миграции не настроены.

Стиль доменного слоя: агрегаты инкапсулируют изменения и допустимые переходы; создание проходит через фабрики, объекты-значения выражают инварианты, коллекции открываются только для чтения. Новые типы и методы документируются XML-комментариями на русском с описанием бизнес-ограничений и идемпотентности; реализации контрактов используют `inheritdoc`. В новых проектах саги и контрактов включены генерация XML и проверка отсутствующей публичной документации (CS1591). XML-документация добавлена к объявленным публичным и защищённым членам существующих C#-файлов, включая контракты и тесты. При документировании проверяется неизменность остальных строк файлов.

Для новой MassTransit-саги Order добавлены отдельные контракты, worker, EF Core repository/inbox/outbox, сохраняемые таймауты, retry временных ошибок и обработка поздних компенсаций. Настройка и границы интеграции описаны в `backend/services/Order/README.md`. Checkout сохраняет старт саги через MassTransit outbox в одной транзакции с заказом. Сага не подключена к старым envelope и не обновляет агрегат Order автоматически.

Ошибки создаются именованными фабриками рядом с агрегатами и объектами-значениями: например, `ProductErrors.AlreadyActive()` и `UserErrors.UserDeactivated()`. Фабрики используют категории `DomainError.Validation`, `DomainError.Conflict`, `DomainError.NotFound` и другие; прямой конструктор закрыт для вызывающего кода. Существующие коды, сообщения и форматы сериализации сохранены. `Cart`, `Order`, `OrderLine` и `ReservationLine` создаются фабриками с результатом `Result<T, DomainError>`; восстановление агрегатов остаётся отдельной доверенной операцией. SQL пока остаётся в начальных скриптах схемы и интеграционных фикстурах, которые независимо проверяют записи БД.

Инфраструктура Catalog регистрируется через `AddCatalogInfrastructure`: отдельная DI-область и транзакция на `ICatalogUnitOfWorkFactory.BeginAsync`, экземпляры `ICatalogCursorCodec`, `IProductListQuery`, репозиториев и внедряемые часы `TimeProvider`. Инициатор аудита и trace context передаются фабрике явно. Новые прикладные и инфраструктурные сервисы Catalog создаются через DI; статическими остаются доменные фабрики ошибок и стандартные extension-методы регистрации.

Catalog использует EF-миграцию `InitialCatalog` для новой отдельной базы, включая таблицы inbox/outbox; ручной SQL отсутствует и в новой миграции, и в новых тестах Catalog. Витрина показывает только активные товары известных активных владельцев. Навигация newest/price_asc/price_desc использует пару значения сортировки и UUID; формат курсоров совместим с Python. Версионированная проекция владельца отвергает повторные и устаревшие события, а изменения изображений сериализуются блокировкой товара. Аудит сохраняется после удаления товара. Обработчик событий Identity подключён отдельным `ProductsFlow.Catalog.Worker`; загрузка файлов в S3 и поисковый индекс Catalog ещё не подключены.

Миграция новой базы Catalog:

```bash
PRODUCTSFLOW_CATALOG_CONNECTION='<строка подключения>' dotnet ef database update --project backend/services/Catalog/src/ProductsFlow.Catalog.Infrastructure
```

Строка подключения не хранится в репозитории. Перенос данных существующей Python-базы в эту схему не реализован.

Прикладной слой Catalog дополнен командами жизненного цикла товара, запросами карточки и аудита, авторитетным checkout quote и проверкой владельца/администратора через `IIdentityGateway`. Обработчики регистрируются `AddCatalogApplication`; HTTP-адаптер Identity подключается через `AddCatalogIdentityClient`. Перенесённые бизнес-отказы возвращаются через `Result`, сохраняя коды Python-контрактов. Денежное округление checkout проверяется отдельно на половинах копейки и границах диапазона.

Стиль XML-документации: многострочный `<summary>`, атрибуты `name="..."` и `cref="..."` без пробелов вокруг `=`, ссылки на типы через `<see cref="..."/>`, на параметры — через `<paramref name="..."/>`. Для асинхронных методов `<returns>` описывает задачу и её результат. Форматирование существующих XML-комментариев проверено отдельно на неизменность строк кода.

HTTP-адаптер Identity для Catalog перенесён: типизированный клиент через DI запрашивает `/api/v1/users/me`, понимает исходный JSON с `data` и без него, проверяет поля полномочий и возвращает именованные ошибки. Настроены общий таймаут заголовков/тела, предел ответа 64 КБ, отдельный Authorization для каждого запроса, отключение редиректов/cookies и редактирование секретных заголовков в журналах. Добавлен отдельный тестовый проект Catalog, включая проверки настоящего HTTP-транспорта на локальном Kestrel. Добавлены общий проверяющий JWT/JWKS и запускаемый HTTP API Catalog.

Запускаемый `ProductsFlow.Catalog.Api` сохраняет маршруты жизненного цикла товара, витрины, audit и quote, JSON snake_case и исходные конверты ответа. Подключена общая библиотека `ProductsFlow.Security.Identity` с RS256, проверкой издателя/срока/UUID субъекта, кэшем JWKS и ограничением обновлений неизвестных ключей. Обычный запуск не меняет схему; явный `--migrate` применяет EF-миграции и завершает процесс. Подробные команды запуска и оставшиеся части Catalog описаны в `backend/services/Catalog/README.md`.

Для Catalog добавлен запускаемый worker проекции владельцев: события Identity обрабатываются через общий DI-конвейер RabbitMQ с подтверждаемыми повторами, DLQ и восстановлением соединения. Inbox и владелец сохраняются одной транзакцией EF Core; отдельные версии роли и активности допускают доставку частичных событий вне порядка. Миграция `IdentityEventInbox` добавляет inbox и версии без ручного SQL. Команды запуска и границы реализации приведены в [описании Catalog](backend/services/Catalog/README.md).

Отдельный `ProductsFlow.Catalog.OutboxWorker` публикует сохранённые события через publisher confirms и mandatory routing. Он заранее объявляет durable-очередь поиска, повторяет неподтверждённые отправки с backoff и восстанавливает соединение. Параллельные издатели пропускают занятые строки через EF LINQ `SkipLocked`; новые worker и проверки обходятся без ручного SQL. Поисковый consumer и S3 остаются следующими частями переноса.

HTTP-клиент авторитетных цен для Order реализован через `AddOrderCatalogClient` и `ICheckoutQuoteProvider`: отдельный bearer покупателя, проверка товара и количества в quote, единый `CATALOG_UNAVAILABLE`, общий таймаут и предел тела 64 КБ, отключённые редиректы/cookies. Клиент проверяется реальным HTTP-транспортом; его подключение к checkout описано в [документации Order](backend/services/Order/README.md).

Введение Event Sourcing начато с Catalog.Product: общие DI-контракты и EF event store, последовательные версии и контроль конкуренции, replay без побочных эффектов, синхронная витрина и общая транзакция истории/аудита/outbox. Для старой C#-базы доступны явный импорт исходного состояния и восстановление проекции. Остальные агрегаты пока сохраняют прежнюю модель хранения. Порядок перехода и ограничения описаны в [документации Event Sourcing](docs/refactoring/event-sourcing.md).

Inventory дополнен прикладными сценариями корректировки, резервирования, выделения и освобождения. Репозитории переведены на DI и общий scoped-контекст; Unit of Work создаётся фабрикой, а обработчик сообщения может присоединить его к внешней транзакции inbox. Повторы и конкурирующая вставка одного резерва проверяются на PostgreSQL. Структура, регистрация и границы переноса описаны в [Inventory](backend/services/Inventory/README.md).

Inventory Worker обрабатывает складские команды MassTransit в общей транзакции с inbox/outbox. Порядок применения миграции и запуска описан в [Inventory](backend/services/Inventory/README.md).

Support принимает текстовые и голосовые обращения через веб-панель и Telegram. В C# перенесены история, переписка, модерация и обезличивание по событию Identity. Импорт Python-базы, границы слоёв и запуск описаны в [Support](backend/services/Support/README.md).
