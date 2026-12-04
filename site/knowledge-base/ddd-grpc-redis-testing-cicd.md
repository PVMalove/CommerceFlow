# Архитектура, gRPC, Redis и поставка: DDD, HTTP/2 в K8s, Single-Flight и Testcontainers

Конспект по четырём платформенным опорам микросервисов на .NET: границы агрегатов в DDD и Clean Architecture, особенности балансировки gRPC/HTTP/2 в Kubernetes, защита от Cache Stampede и realtime в Redis, а также тестирование (Testcontainers, `TimeProvider` (абстракция времени в .NET 8+ — позволяет подменять реальные часы на FakeTimeProvider в юнит-тестах без Thread.Sleep), k6) и Zero-Downtime поставка в Kubernetes / ArgoCD.

## 1. DDD, Clean Architecture и SOLID

**Суть.** **Bounded Context** очерчивает границы модели и ответственности сервиса, а **агрегат** задаёт границу строго одной локальной ACID-транзакции. **Clean Architecture** направляет зависимости внутрь (`Infrastructure → Application → Domain`), изолируя бизнес-правила от баз данных, транспорта и фреймворков.

### Механика под капотом

- **Инвариант агрегата.** Внутри одной транзакции агрегата действует immediate consistency. Правила между разными агрегатами или сервисами обеспечиваются асинхронно (саги, eventual consistency) либо ограничениями БД (частичный уникальный индекс).
- **Паттерн `Result` вместо исключений.** Штатные доменные отказы (нет прав, неверный статус, актив уже забронирован) возвращаются через `Result<T, Error>` без аллокации stack trace от `throw`.
- **Hardening DI-контейнера.** Включение `ValidateOnBuild = true` и `ValidateScopes = true` на старте механически ловит **Captive Dependency** (когда `Singleton` захватывает `Scoped`-зависимость вроде `DbContext` (пулируемая фабрика DbContext — Pooled переиспользует инстансы контекста на highload, экономя аллокации Gen0)).
- **Декораторы через `Scrutor`.** Логирование, кэширование и валидация (`FluentValidation`) оборачивают `ICommandHandler<TCommand>` (обработчик команды CQRS — разделение ICommandHandler (запись) и IQueryHandler (чтение) позволяет вешать разные цепочки декораторов) без нарушения SRP и OCP.

### Кейс в лизинге и компромисс

- Разделили **Сделку** (`Deal` — условия, график, статусы) и **Резерв** (`AssetReservation` — инвариант «1 VIN = 1 активная бронь») в два независимых агрегата. Менеджеры могли параллельно готовить черновики предложений без блокировки таблицы активов. Профили графиков платежей (аннуитет, убывающий, сезонный) подключались через `Strategy` (OCP/LSP).
- **Компромисс:** при сбое подтверждения договора бронь актива приходится снимать компенсирующей командой через Outbox/Saga.

## 2. gRPC, Protobuf и Service Discovery в Kubernetes

**Суть.** gRPC поверх Protobuf даёт бинарный строго типизированный контракт с мультиплексированием стримов в одном TCP-соединении HTTP/2 и сквозным пробросом `Deadline`.

### Проблема балансировки HTTP/2 в Kubernetes

Стандартный Kubernetes Service **`ClusterIP`** работает на транспортном уровне **L4** (iptables/IPVS) и балансирует *новые TCP-соединения*. Поскольку HTTP/2 держит одно долгоживущее TCP-соединение, все тысячи gRPC-вызовов прилипают к одному Pod, игнорируя масштабирование (HPA).

**Два рабочих решения:**

| Подход | Механика | Компромисс |
| --- | --- | --- |
| **L7-балансировка** (Envoy / Ingress / Service Mesh) | Прокси разбирает HTTP/2-фреймы и распределяет каждый RPC-стрим по разным подам. | Универсально для полиглотных клиентов, но добавляет hop и инфраструктурную сложность. |
| **Headless Service (`clusterIP: None`) + клиентский Round-Robin** | `Grpc.Net.Client` резолвит `dns:///catalog-service:50051`, получает IP всех подов и сам балансирует стримы без прокси. | Минимум задержки, но балансировка должна поддерживаться в каждом клиенте. |

### Эволюция контрактов и кейс

- **`.proto` совместимость:** удалённые номера и имена полей обязательно помечаются `reserved 2, 7; reserved "old_field";`, чтобы избежать порчи бинарной сериализации.
- **Богатые ошибки:** `google.rpc.Status` (единый стандарт ответа об ошибке (RFC 9457) — машиночитаемый JSON вместо произвольных строк) переносит структурированные детали валидации и конфликтов цен (`Status.Details`).
- **Кейс в лизинге:** пакетный вызов `GetCheckoutQuotesBatch` из сервиса сделок в каталог с `Deadline = 2.0s`. При деградации каталога дедлайн обрывает цепочку, защищая ресурсы Kestrel.

## 3. Redis: Cache-Aside, Single-Flight и Pub/Sub + WebSocket

**Суть.** Redis работает на однопоточном Event Loop (`epoll`/`kqueue`), отдавая данные из RAM за субмиллисекунды. Надёжность строится на защите от **Cache Stampede**, правильном выборе eviction/персистентности и режиме Fail-Open для витрины.

### Механика защиты кэша

- **Cache Stampede и Single-Flight.** При истечении TTL горячей карточки сотни потоков одновременно промахиваются мимо кэша и бьют в БД. Паттерн **Single-Flight** (`ConcurrentDictionary` (потокобезопасный словарь — защищает от порчи бакетов при конкурентных записях (но фабрика GetOrAdd может вызваться дважды без Lazy!)) + `SemaphoreSlim(1, 1)`) пропускает в БД только один поток, а остальные ждут его результат.
- **Ловушка `CancellationToken` (токен отмены — разделение на Source (кто командует отменой) и Token (кто только слушает сигнал) защищает вызывающий код):** ожидающие потоки обязаны использовать `.WaitAsync(callerCt)`, чтобы отмена одного клиента не отменяла общую загрузку в БД для всех остальных.
- **TTL Jitter:** к базовому TTL (например, 10 мин) добавляется случайная дельта (`±60 сек`), чтобы тысячи ключей не протухали синхронно.
- **Персистентность и eviction:** политики `allkeys-lru` / `volatile-lru` для кэша (и `noeviction` для сессий); сброс на диск — снапшоты RDB (`fork()`) + журнал AOF (`appendfsync everysec`).
- **Pub/Sub + WebSocket.** Redis Pub/Sub рассылает обновления между подами Kestrel, которые транслируют их клиентам в WebSocket. Поскольку Pub/Sub не хранит историю, при обрыве связи клиент добирает актуальную карточку по REST.

### Кейс и поведение при отказе Redis

- В лизинге Redis хранил зашифрованные Web-сессии (`AES-256-GCM`), кэш карточек техники и события обновления доски договоров.
- **Отказ Redis:** витрина каталога работает в режиме **Fail-Open** (идёт в БД под защитой Single-Flight), а подтверждение сделки **никогда не доверяет кэшу** и перепроверяет цену и версию в СУБД.

## 4. Качество и поставка: xUnit, Testcontainers, k6 и Kubernetes / ArgoCD

**Суть.** Отказ от ненадёжных InMemory-заглушек в пользу реальных контейнеров **Testcontainers**, детерминированного времени (`TimeProvider`), нагрузочных гейтов **k6** и безопасных Zero-Downtime релизов через GitOps.

### Тестирование

- **Testcontainers vs EF Core `UseInMemoryDatabase()`.** InMemory-провайдер не эмулирует уровни изоляции, внешние ключи, `FOR UPDATE SKIP LOCKED`, сырой SQL и частичные уникальные индексы (`WHERE status = 'Active'`). `Testcontainers.PostgreSql` и `Testcontainers.MsSql` поднимают реальные контейнеры Docker на время тестов, проверяя настоящие гонки и миграции.
- **Управление временем (`TimeProvider` / `FakeTimeProvider`).** В .NET 8+ вместо `DateTime.UtcNow` в домен инжектируется `TimeProvider`. В xUnit-тестах `fakeTimeProvider.Advance(TimeSpan.FromHours(25))` мгновенно проверяет истечение 24-часового таймаута резерва.
- **Нагрузочные тесты `k6`.** Контролируют перцентили p95/p99 и поведение ThreadPool/GC при целевом RPS как quality gate в Jenkins.

### Kubernetes Probes, Graceful Shutdown и миграции БД

- **Правило Probes:** проверку внешней БД или брокера **категорически нельзя** помещать в `livenessProbe` (проба живости процесса в Kubernetes — при её провале под убивают и перезапускают, поэтому БД проверяют только в readinessProbe)! Кратковременный сбой БД вызовет массовый `CrashLoopBackOff` всех подов и шторм рестартов. Зависимости проверяются в `readinessProbe` (убирает под с балансировки трафика).
- **Graceful Shutdown:** хук `preStop: sleep 5` даёт Ingress/kube-proxy время исключить Pod из Endpoints до того, как Kestrel получит `SIGTERM` (стандартный HTTP-заголовок задержки перед повтором — сообщает клиенту точное окно ожидания при 429 Too Many Requests) и закроет сокеты.
- **Миграции Expand & Contract:** БД не меняется ломающим скриптом при старте пода. Сначала **Expand** (добавляем nullable-колонку, пишем в обе), затем **Transition** (бэкфилл), и только в следующем релизе **Contract** (удаление старой). Выполняется отдельным `PreSync` Job в ArgoCD до обновления подов.

## 5. Как это выглядит в БД и кэше (пример строк)

Разделённые агрегаты в PostgreSQL (`deals` + `asset_reservations` (таблица исходящих сообщений (Outbox) — почтовая метафора Outbox/Inbox сразу задаёт направление потока и гарантию доставки)) и ключи в Redis:

| Хранилище / Сущность | Ключ / ID | Доменные поля | Технические поля |
| --- | --- | --- | --- |
| PG `deals` | `7c1a…01` | `LS-2026-0412` · 9 450 000 ₽ · `Annuity` | `status = 'Confirmed'`, `version = 4` |
| PG `asset_reservations` | `r-901` | `vin = 'XWE12345678900412'` · КАМАЗ-54901 | `status = 'Active'`, `expires_at = '+24h'` |
| Redis (кэш каталога) | `catalog:asset:XWE…412` | `{ model, price, specs }` | `TTL = 574s` (600s + jitter), `allkeys-lru` |
| Redis (Web-сессия) | `session:9f4b…c2` | `employee = 'a.ivanov'`, `branch = 'MSK-01'` | `AES-256-GCM` ciphertext, `noeviction` |

## 6. Код в проекте ProductsFlow

- [`backend/libs/ProductsFlow.Kernel.Domain/Abstractions/EventSourcedAggregate.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Kernel.Domain/Abstractions/EventSourcedAggregate.cs) — базовый агрегат DDD с доменными событиями и проверкой инвариантов.
- [`backend/services/Catalog/src/Core/ProductsFlow.Catalog.Contracts/Grpc/catalog_read.proto`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Core/ProductsFlow.Catalog.Contracts/Grpc/catalog_read.proto) — Protobuf-контракт gRPC с жёсткой схемой и батч-запросами котировок.
- [`backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/RedisBffPublicCache.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/RedisBffPublicCache.cs) — кэширование витрины в Redis с политикой Fail-Open.
- [`backend/services/Order/tests/ProductsFlow.Order.Infrastructure.Tests/OrderArchitectureTests.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/tests/ProductsFlow.Order.Infrastructure.Tests/OrderArchitectureTests.cs) — архитектурные тесты, проверяющие направление зависимостей Clean Architecture в CI.
- [`backend/tests/ProductsFlow.Infrastructure.IntegrationTests/OrderDependencyInjectionIntegrationTests.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/tests/ProductsFlow.Infrastructure.IntegrationTests/OrderDependencyInjectionIntegrationTests.cs) — проверка графа DI (`ValidateOnBuild` / `ValidateScopes`) в автотестах.

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. DDD, границы агрегатов и Clean Architecture (~1 мин).**
> «В проектировании сервисов я отталкиваюсь от прагматичного DDD: **один агрегат равен границе одной локальной ACID-транзакции**. Именно поэтому в лизинге и в ProductsFlow мы разделили Сделку/Заказ и Резерв актива (VIN/склад) — иначе при нагрузке они блокировали бы друг друга, а так каждый агрегат отвечает за свои инварианты, а междоменная согласованность идёт через сагу. Внутри сервиса слои подчиняются Clean Architecture (`Infrastructure → Application → Domain`), направление зависимостей проверяется автоматически в `OrderArchitectureTests.cs`, DI валидируется на старте против Captive Dependency, а ожидаемые бизнес-отказы возвращаются через `Result`/`DomainError` (типизированная ошибка бизнес-домена — возвращается через Result<T, DomainError> вместо дорогого throw Exception), не раскручивая стек исключениями».
>
> **2. gRPC, Protobuf и балансировка в Kubernetes (~1 мин).**
> «Для синхронных межсервисных вызовов (например, `GetCheckoutQuotesBatch` в `catalog_read.proto`) мы используем gRPC поверх HTTP/2: строгая схема, компактный бинарный Protobuf и сквозной `Deadline`. Главный подвох gRPC в Kubernetes — **L4 ClusterIP не балансирует HTTP/2**: первое долгоживущее TCP-соединение залипает на одном поде, и при скейлинге с 2 до 10 подов трафик продолжает идти на старые 2. Решаем либо L7-балансировкой (Envoy / Service Mesh), либо клиентским Round-Robin поверх Headless Service (`clusterIP: None`). В эволюции `.proto` никогда не переиспользуем номера удалённых полей — обязательно объявляем их как `reserved`».
>
> **3. Redis: Cache Stampede, Fail-Open и Pub/Sub (~1 мин).**
> «Redis у нас закрывает три роли с разными политиками отказа: кэш каталога (`RedisBffPublicCache.cs` с `allkeys-lru` и Fail-Open при падении Redis), зашифрованные веб-сессии BFF (`noeviction`) и лёгкую доставку обновлений доски через Pub/Sub → WebSocket. Чтобы при протухании горячего ключа не устроить Cache Stampede, добавляем случайный jitter к TTL и ставим Single-Flight (`SearchSingleFlightCoordinator.cs`) с обязательным `.WaitAsync(callerCt)` — чтобы отмена одного нетерпеливого клиента не оборвала общий запрос в БД для остальных 50 ожидающих. А для WebSocket поверх Pub/Sub помним, что Pub/Sub — fire-and-forget, поэтому после реконнекта клиент всегда добирает дельту по REST».
>
> **4. Тестирование на Testcontainers и `TimeProvider` (~1 мин).**
> «Я принципиально не использую EF Core InMemory для проверки репозиториев и транзакций: он не проверяет частичные уникальные индексы, `FOR UPDATE SKIP LOCKED`, изоляцию MVCC и реальный SQL. Пирамиду тестов строим так: быстрые юнит-тесты на xUnit + абстракция `TimeProvider`/`FakeTimeProvider` для детерминированных таймаутов, архитектурные и DI-тесты, а для БД, Outbox и MassTransit Saga — интеграционные тесты на **Testcontainers** в Docker + нагрузочные сценарии **k6** перед релизом».
>
> **5. Kubernetes и Zero-Downtime CI/CD (~1 мин).**
> «В поставке держим три железных правила: никогда не проверять доступность БД в `livenessProbe` (только в `readinessProbe` (проба готовности в Kubernetes — при её провале под временно снимают с трафика без перезапуска контейнера), иначе кратковременный failover БД уронит весь кластер в `CrashLoopBackOff`), добавлять `preStop: sleep 5` для чистого дренажа трафика перед `SIGTERM` и катить миграции БД строго по паттерну **Expand & Contract** отдельным PreSync-шагом GitOps/ArgoCD».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `Single-Flight` + `CancellationToken` | «Что будет, если первый клиент, запустивший общую задачу в Single-Flight, отменил свой HTTP-запрос?» | Фоновый запрос в БД/поиск должен использовать собственный токен с таймаутом (или отменяться, только когда отменились *все* подписчики), а каждый клиент ждёт через `sharedTask.WaitAsync(callerCt)`. |
| `gRPC` Headless Service | «Если клиент делает Round-Robin через DNS Headless Service, как он узнает о новых подах при автоскейлинге?» | В .NET gRPC настраиваем `DnsResolverFactory` с периодическим refresh интервалом (например, 30 с) или переходим на xDS / Envoy L7-прокси. |
| `Redis` `noeviction` vs `allkeys-lru` | «Зачем разделять инстансы/политики Redis для кэша и для сессий?» | Если сессии и кэш лежат в одном инстансе с `allkeys-lru`, наплыв кэша начнёт молча выкидывать активные сессии пользователей (массовый разлогин!). |
| `Testcontainers` в CI | «Не слишком ли медленно крутить Testcontainers на каждом PR?» | Контейнер PostgreSQL/RabbitMQ поднимается один раз на тестовый класс/коллекцию через `ICollectionFixture` + `Respawn` для мгновенной очистки таблиц между тестами — весь прогон занимает секунды. |
| `Expand & Contract` | «Приведи конкретный пример переименования колонки без даунтайма» | Релиз 1: добавить новую колонку + писать в обе + бэкфилл старых строк. Релиз 2: переключить чтение на новую и перестать писать в старую. Релиз 3: удалить старую колонку. |
