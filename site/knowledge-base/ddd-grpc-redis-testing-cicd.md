# Архитектура, gRPC, Redis и поставка: DDD, HTTP/2 в K8s, Single-Flight и Testcontainers

Конспект разбирает четыре платформенные опоры микросервисов на .NET: границы агрегатов в DDD и Clean Architecture, балансировку gRPC поверх HTTP/2 в Kubernetes, защиту кэша и realtime в Redis, а также тестирование (Testcontainers, `TimeProvider` (абстракция времени в .NET 8+, позволяет подменять реальные часы на `FakeTimeProvider` в юнит-тестах без `Thread.Sleep`), k6) и Zero-Downtime поставку через Kubernetes и ArgoCD.

## 1. DDD, Clean Architecture и SOLID

**Bounded Context** задаёт границы доменной модели и ответственности сервиса. **Агрегат** определяет границу строго одной локальной ACID-транзакции. **Clean Architecture** направляет зависимости внутрь (от `Infrastructure` к `Application` и далее к `Domain`), изолируя бизнес-правила от баз данных, транспорта и фреймворков.

### Механика под капотом

- Внутри транзакции одного агрегата действует immediate consistency. Правила между разными агрегатами или сервисами поддерживают асинхронно (саги, eventual consistency) либо ограничениями БД (например, частичным уникальным индексом).
- Штатные доменные отказы (нет прав, неверный статус, актив уже забронирован) сервис возвращает через паттерн `Result<T, Error>`. Код избегает `throw` и не тратит ресурсы на сборку stack trace.
- Флаги `ValidateOnBuild = true` и `ValidateScopes = true` проверяют граф DI на старте приложения. Они сразу ловят **Captive Dependency**, когда `Singleton` захватывает `Scoped`-зависимость вроде `DbContext` (в highload для него часто используют пулируемую фабрику `AddDbContextPool`, которая переиспользует инстансы контекста и экономит аллокации Gen0).
- Декораторы через `Scrutor` оборачивают `ICommandHandler<TCommand>` (обработчик команды CQRS: разделение `ICommandHandler` для записи и `IQueryHandler` для чтения позволяет вешать разные цепочки декораторов). Логирование, кэширование и валидация `FluentValidation` подключаются без нарушения SRP и OCP.

### Кейс в лизинге и компромисс

Мы разделили **Сделку** (`Deal`: условия, график, статусы) и **Резерв** (`AssetReservation`: инвариант «1 VIN равен 1 активной брони») на два независимых агрегата. Менеджеры параллельно готовили черновики предложений и не блокировали таблицу активов. Профили графиков платежей (аннуитет, убывающий, сезонный) подключались через паттерн `Strategy` (OCP/LSP).

Цена этого разделения: если подтверждение договора падает, сервис снимает бронь актива компенсирующей командой через Outbox и Saga.

## 2. gRPC, Protobuf и Service Discovery в Kubernetes

gRPC поверх Protobuf задаёт бинарный строго типизированный контракт. Протокол мультиплексирует стримы внутри одного TCP-соединения HTTP/2 и пробрасывает `Deadline` сквозь всю цепочку вызовов.

### Проблема балансировки HTTP/2 в Kubernetes

Стандартный Kubernetes Service **`ClusterIP`** работает на транспортном уровне **L4** (iptables или IPVS) и распределяет только *новые TCP-соединения*. HTTP/2 удерживает одно долгоживущее TCP-соединение, поэтому тысячи gRPC-вызовов прилипают к одному Pod и игнорируют горизонтальное масштабирование (HPA).

| Подход | Механика | Компромисс |
| --- | --- | --- |
| **L7-балансировка** (Envoy, Ingress, Service Mesh) | Прокси разбирает HTTP/2-фреймы и направляет каждый RPC-стрим на разные поды. | Работает для клиентов на любых языках, но добавляет сетевой hop и усложняет инфраструктуру. |
| **Headless Service (`clusterIP: None`) + клиентский Round-Robin** | `Grpc.Net.Client` резолвит `dns:///catalog-service:50051`, получает IP всех подов и распределяет стримы без прокси. | Даёт минимальную задержку, но требует поддержки балансировки в каждом клиенте. |

### Эволюция контрактов и кейс

- При удалении полей из `.proto` их номера и имена помечают директивами `reserved 2, 7; reserved "old_field";`. Иначе повторное использование тега сломает бинарную сериализацию старых клиентов.
- Структурированные ошибки переносят через `google.rpc.Status` (стандартный контейнер богатых ошибок в gRPC, аналог RFC 9457 для HTTP). Поле `Status.Details` передаёт машиночитаемые детали валидации и конфликтов цен.
- В лизинге сервис сделок вызывал каталог батч-методом `GetCheckoutQuotesBatch` с `Deadline = 2.0s`. При деградации каталога дедлайн обрывал цепочку и защищал ресурсы Kestrel.

## 3. Redis: Cache-Aside, Single-Flight и Pub/Sub + WebSocket

Redis обрабатывает команды на однопоточном Event Loop (`epoll`/`kqueue`) и отдаёт данные из RAM за субмиллисекунды. Стабильность кэша держится на защите от **Cache Stampede**, правильной политике eviction и персистентности, а также на режиме Fail-Open для витрины.

### Механика защиты кэша

- **Cache Stampede и Single-Flight.** Когда истекает TTL горячей карточки, сотни потоков одновременно промахиваются мимо кэша и бьют в БД. Паттерн **Single-Flight** на базе `ConcurrentDictionary` (потокобезопасный словарь, защищает бакеты при конкурентных записях, но фабрика `GetOrAdd` может вызваться дважды без `Lazy`) и `SemaphoreSlim(1, 1)` пропускает в БД один поток, а остальные ждут его результат.
- **Ловушка `CancellationToken`** (токен отмены: разделение на `Source`, который командует отменой, и `Token`, который только слушает сигнал, защищает вызывающий код). Ожидающие потоки обязаны вызывать `.WaitAsync(callerCt)`, чтобы отмена одного клиента не прерывала общую загрузку из БД для остальных.
- **TTL Jitter.** К базовому TTL (например, 10 минут) сервис добавляет случайную дельту `±60 сек`, чтобы тысячи ключей не протухали одновременно.
- **Персистентность и eviction.** Для кэша выбирают `allkeys-lru` или `volatile-lru`, а для сессий задают `noeviction`. На диск Redis сбрасывает данные через снапшоты RDB (`fork()`) и журнал AOF (`appendfsync everysec`).
- **Pub/Sub + WebSocket.** Redis Pub/Sub рассылает события между подами Kestrel, а поды отправляют обновления клиентам по WebSocket. Pub/Sub не хранит историю, поэтому после обрыва связи клиент добирает актуальную карточку через REST.

> **Главная ошибка:** передать `CancellationToken` первого HTTP-запроса напрямую в общую задачу загрузки БД внутри Single-Flight. Если первый клиент закроет вкладку через 100 мс, он отменит запрос для всех 50 ожидающих потоков. Запускайте общую загрузку со своим таймаутом, а на клиентский токен вешайте только ожидание `.WaitAsync(callerCt)`.

```csharp
// Single-Flight: склеиваем одновременные промахи кэша по одному ключу в один запрос к БД.
public async Task<AssetCard> GetOrLoadAsync(string key, CancellationToken callerCt)
{
    // GetOrAdd может вызвать фабрику дважды при гонке, поэтому оборачиваем задачу в Lazy.
    // Загрузку запускаем с независимым таймаутом, чтобы отмена одного клиента не уронила запрос для остальных.
    var lazyTask = _inflight.GetOrAdd(
        key,
        _ => new Lazy<Task<AssetCard>>(() => LoadWithOwnTimeoutAsync(key)));

    try
    {
        // WaitAsync отвязывает только конкретного вызывающего при его отмене,
        // оставляя общую фоновую загрузку живой для остальных ожидающих потоков.
        return await lazyTask.Value.WaitAsync(callerCt);
    }
    finally
    {
        // Убираем ключ после завершения, только если в словаре лежит именно наша запись Lazy.
        if (lazyTask.IsValueCreated && lazyTask.Value.IsCompleted)
        {
            _inflight.TryRemove(new KeyValuePair<string, Lazy<Task<AssetCard>>>(key, lazyTask));
        }
    }
}

private async Task<AssetCard> LoadWithOwnTimeoutAsync(string key)
{
    // Общий бюджет времени на поход в БД не зависит от жизненного цикла первого HTTP-запроса.
    using var dbTimeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
    return await _repository.LoadAsync(key, dbTimeoutCts.Token);
}
```

### Кейс и поведение при отказе Redis

В лизинге Redis хранил зашифрованные Web-сессии (`AES-256-GCM`), кэш карточек техники и события обновления доски договоров. При падении Redis витрина каталога переходит в режим **Fail-Open** и читает БД под защитой Single-Flight. Подтверждение сделки кэшу никогда не доверяет и всегда перепроверяет цену и версию в СУБД.

## 4. Качество и поставка: xUnit, Testcontainers, k6 и Kubernetes / ArgoCD

Надёжный цикл поставки заменяет хрупкие InMemory-заглушки реальными контейнерами **Testcontainers**, детерминированным временем через `TimeProvider`, нагрузочными гейтами **k6** и Zero-Downtime релизами через GitOps.

### Тестирование

- **Testcontainers против EF Core `UseInMemoryDatabase()`.** InMemory-провайдер не эмулирует уровни изоляции, внешние ключи, `FOR UPDATE SKIP LOCKED`, сырой SQL и частичные уникальные индексы (`WHERE status = 'Active'`). Пакеты `Testcontainers.PostgreSql` и `Testcontainers.MsSql` поднимают настоящие Docker-контейнеры и проверяют реальные гонки и миграции.
- **Управление временем (`TimeProvider` и `FakeTimeProvider`).** В .NET 8+ вместо `DateTime.UtcNow` в домен передают `TimeProvider`. В xUnit-тестах вызов `fakeTimeProvider.Advance(TimeSpan.FromHours(25))` мгновенно проверяет истечение 24-часового таймаута резерва.
- **Нагрузочные тесты `k6`.** Сценарии контролируют p95/p99, поведение ThreadPool и GC на целевом RPS как quality gate в Jenkins.

### Kubernetes Probes, Graceful Shutdown и миграции БД

> **Главная ошибка:** добавить проверку внешней БД или брокера в `livenessProbe` (проба живости процесса в Kubernetes: при её провале под убивают и перезапускают). Кратковременный failover базы убьёт все живые поды, загонит кластер в `CrashLoopBackOff` и создаст шторм холодных рестартов. Внешние зависимости проверяют только в `readinessProbe` (проба готовности в Kubernetes: при её провале под временно снимают с трафика без перезапуска контейнера).

- **Graceful Shutdown.** Хук `preStop: sleep 5` даёт Ingress и kube-proxy время убрать Pod из Endpoints до того, как Kestrel получит `SIGTERM` (сигнал штатного завершения процесса в Linux и Kubernetes) и закроет сокеты.
- **Миграции Expand & Contract.** Приложение не накатывает ломающие DDL-скрипты при старте пода. Сначала идёт **Expand** (добавляем nullable-колонку и пишем в обе), затем **Transition** (выполняем бэкфилл старых строк), и только в следующем релизе **Contract** (удаляем старую колонку). Миграцию запускает отдельный `PreSync` Job в ArgoCD до обновления подов.

## 5. Как это выглядит в БД и кэше (пример строк)

Разделённые агрегаты в PostgreSQL (`deals` и `asset_reservations`, таблица активных броней активов) и ключи в Redis:

| Хранилище / Сущность | Ключ / ID | Доменные поля | Технические поля |
| --- | --- | --- | --- |
| PG `deals` | `7c1a…01` | `LS-2026-0412` · 9 450 000 ₽ · `Annuity` | `status = 'Confirmed'`, `version = 4` |
| PG `asset_reservations` | `r-901` | `vin = 'XWE12345678900412'` · КАМАЗ-54901 | `status = 'Active'`, `expires_at = '+24h'` |
| Redis (кэш каталога) | `catalog:asset:XWE…412` | `{ model, price, specs }` | `TTL = 574s` (600s + jitter), `allkeys-lru` |
| Redis (Web-сессия) | `session:9f4b…c2` | `employee = 'a.ivanov'`, `branch = 'MSK-01'` | `AES-256-GCM` ciphertext, `noeviction` |

## 6. Код в проекте ProductsFlow

- [`backend/libs/ProductsFlow.Kernel.Domain/Abstractions/EventSourcedAggregate.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Kernel.Domain/Abstractions/EventSourcedAggregate.cs): базовый агрегат DDD с доменными событиями и проверкой инвариантов.
- [`backend/services/Catalog/src/Core/ProductsFlow.Catalog.Contracts/Grpc/catalog_read.proto`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Core/ProductsFlow.Catalog.Contracts/Grpc/catalog_read.proto): Protobuf-контракт gRPC с жёсткой схемой и батч-запросами котировок.
- [`backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/RedisBffPublicCache.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/RedisBffPublicCache.cs): кэширование витрины в Redis с политикой Fail-Open.
- [`backend/services/Order/tests/ProductsFlow.Order.Infrastructure.Tests/OrderArchitectureTests.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/tests/ProductsFlow.Order.Infrastructure.Tests/OrderArchitectureTests.cs): архитектурные тесты, проверяющие направление зависимостей Clean Architecture в CI.
- [`backend/tests/ProductsFlow.Infrastructure.IntegrationTests/OrderDependencyInjectionIntegrationTests.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/tests/ProductsFlow.Infrastructure.IntegrationTests/OrderDependencyInjectionIntegrationTests.cs): проверка графа DI (`ValidateOnBuild` и `ValidateScopes`) в автотестах.

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. DDD, границы агрегатов и Clean Architecture (~1 мин).**
> «При проектировании сервисов я опираюсь на прагматичный DDD: **один агрегат совпадает с границей одной локальной ACID-транзакции**. В лизинге и в ProductsFlow мы разделили Сделку/Заказ и Резерв актива (VIN или склад). Иначе под нагрузкой они блокировали бы друг друга. Теперь каждый агрегат защищает свои инварианты, а междоменную согласованность обеспечивает сага. Внутри сервиса слои строятся по Clean Architecture (зависимости идут от `Infrastructure` к `Application` и далее к `Domain`). Направление зависимостей автоматически проверяет `OrderArchitectureTests.cs`, граф DI валидируется на старте против Captive Dependency, а ожидаемые бизнес-отказы возвращаются через `Result` и `DomainError` (типизированная ошибка бизнес-домена, возвращается через `Result<T, DomainError>` вместо дорогого `throw Exception`) без раскрутки стека исключениями».
>
> **2. gRPC, Protobuf и балансировка в Kubernetes (~1 мин).**
> «Для синхронных межсервисных вызовов вроде `GetCheckoutQuotesBatch` в `catalog_read.proto` мы используем gRPC поверх HTTP/2. Он даёт строгую схему, компактный бинарный Protobuf и сквозной `Deadline`. Главный подвох gRPC в Kubernetes в том, что **L4 ClusterIP не балансирует HTTP/2**. Долгоживущее TCP-соединение залипает на одном поде, и при скейлинге с 2 до 10 подов трафик продолжает идти на старые 2. Мы решаем это L7-балансировкой (Envoy или Service Mesh) либо клиентским Round-Robin поверх Headless Service (`clusterIP: None`). В эволюции `.proto` мы никогда не переиспользуем номера удалённых полей и обязательно объявляем их через `reserved`».
>
> **3. Redis: Cache Stampede, Fail-Open и Pub/Sub (~1 мин).**
> «Redis закрывает у нас три роли с разными политиками отказа: кэш каталога (`RedisBffPublicCache.cs` с `allkeys-lru` и Fail-Open при падении Redis), зашифрованные веб-сессии BFF (`noeviction`) и лёгкую доставку обновлений доски через Pub/Sub в WebSocket. Чтобы истечение горячего ключа не вызвало Cache Stampede, мы добавляем случайный jitter к TTL и ставим Single-Flight (`SearchSingleFlightCoordinator.cs`) с обязательным `.WaitAsync(callerCt)`. Так отмена одного нетерпеливого клиента не оборвёт общий запрос в БД для остальных 50 ожидающих. Поскольку Pub/Sub работает по принципу fire-and-forget, после реконнекта WebSocket клиент всегда добирает дельту по REST».
>
> **4. Тестирование на Testcontainers и `TimeProvider` (~1 мин).**
> «Я не использую EF Core InMemory для проверки репозиториев и транзакций. Он не проверяет частичные уникальные индексы, `FOR UPDATE SKIP LOCKED`, изоляцию MVCC и реальный SQL. Пирамида тестов выглядит так: быстрые юнит-тесты на xUnit с `TimeProvider` и `FakeTimeProvider` для детерминированных таймаутов, архитектурные и DI-тесты, а для БД, Outbox и MassTransit Saga мы запускаем интеграционные тесты на **Testcontainers** в Docker и нагрузочные сценарии **k6** перед релизом».
>
> **5. Kubernetes и Zero-Downtime CI/CD (~1 мин).**
> «В поставке действуют три жёстких правила. Во-первых, мы никогда не проверяем БД в `livenessProbe`, а выносим зависимости в `readinessProbe`, иначе краткий failover базы уронит кластер в `CrashLoopBackOff`. Во-вторых, мы ставим `preStop: sleep 5` для чистого дренажа трафика перед `SIGTERM`. В-третьих, миграции БД катим строго по паттерну **Expand & Contract** отдельным `PreSync`-шагом в GitOps/ArgoCD».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `Single-Flight` + `CancellationToken` | «Что будет, если первый клиент, запустивший общую задачу в Single-Flight, отменил свой HTTP-запрос?» | Фоновый запрос в БД или поиск использует собственный токен с таймаутом (или отменяется, когда отменились *все* подписчики). Каждый клиент ждёт через `sharedTask.WaitAsync(callerCt)`. |
| `gRPC` Headless Service | «Если клиент делает Round-Robin через DNS Headless Service, как он узнает о новых подах при автоскейлинге?» | В .NET gRPC настраиваем `DnsResolverFactory` с периодическим интервалом обновления (например, 30 с) или переходим на xDS и L7-прокси Envoy. |
| `Redis` `noeviction` vs `allkeys-lru` | «Зачем разделять инстансы и политики Redis для кэша и для сессий?» | Если сессии и кэш лежат в одном инстансе с `allkeys-lru`, всплеск кэша начнёт молча вытеснять активные сессии и вызовет массовый разлогин пользователей. |
| `Testcontainers` в CI | «Не слишком ли медленно крутить Testcontainers на каждом PR?» | Контейнер PostgreSQL или RabbitMQ поднимается один раз на коллекцию тестов через `ICollectionFixture`, а `Respawn` мгновенно очищает таблицы между тестами. Весь прогон укладывается в секунды. |
| `Expand & Contract` | «Приведи конкретный пример переименования колонки без даунтайма» | Релиз 1: добавить новую колонку, писать в обе и выполнить бэкфилл старых строк. Релиз 2: переключить чтение на новую и прекратить запись в старую. Релиз 3: удалить старую колонку. |
