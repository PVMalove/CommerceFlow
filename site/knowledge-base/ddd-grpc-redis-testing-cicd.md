# Архитектура, gRPC, Redis и поставка: DDD, HTTP/2 в K8s, Single-Flight и Testcontainers

Конспект по четырём платформенным опорам микросервисов на .NET: границы агрегатов в DDD и Clean Architecture, особенности балансировки gRPC/HTTP/2 в Kubernetes, защита от Cache Stampede и realtime в Redis, а также тестирование (Testcontainers, `TimeProvider`, k6) и Zero-Downtime поставка в Kubernetes / ArgoCD.

## 1. DDD, Clean Architecture и SOLID

**Суть.** **Bounded Context** очерчивает границы модели и ответственности сервиса, а **агрегат** задаёт границу строго одной локальной ACID-транзакции. **Clean Architecture** направляет зависимости внутрь (`Infrastructure → Application → Domain`), изолируя бизнес-правила от баз данных, транспорта и фреймворков.

### Механика под капотом

- **Инвариант агрегата.** Внутри одной транзакции агрегата действует immediate consistency. Правила между разными агрегатами или сервисами обеспечиваются асинхронно (саги, eventual consistency) либо ограничениями БД (частичный уникальный индекс).
- **Паттерн `Result` вместо исключений.** Штатные доменные отказы (нет прав, неверный статус, актив уже забронирован) возвращаются через `Result<T, Error>` без аллокации stack trace от `throw`.
- **Hardening DI-контейнера.** Включение `ValidateOnBuild = true` и `ValidateScopes = true` на старте механически ловит **Captive Dependency** (когда `Singleton` захватывает `Scoped`-зависимость вроде `DbContext`).
- **Декораторы через `Scrutor`.** Логирование, кэширование и валидация (`FluentValidation`) оборачивают `ICommandHandler<TCommand>` без нарушения SRP и OCP.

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
- **Богатые ошибки:** `google.rpc.Status` переносит структурированные детали валидации и конфликтов цен (`Status.Details`).
- **Кейс в лизинге:** пакетный вызов `GetCheckoutQuotesBatch` из сервиса сделок в каталог с `Deadline = 2.0s`. При деградации каталога дедлайн обрывает цепочку, защищая ресурсы Kestrel.

## 3. Redis: Cache-Aside, Single-Flight и Pub/Sub + WebSocket

**Суть.** Redis работает на однопоточном Event Loop (`epoll`/`kqueue`), отдавая данные из RAM за субмиллисекунды. Надёжность строится на защите от **Cache Stampede**, правильном выборе eviction/персистентности и режиме Fail-Open для витрины.

### Механика защиты кэша

- **Cache Stampede и Single-Flight.** При истечении TTL горячей карточки сотни потоков одновременно промахиваются мимо кэша и бьют в БД. Паттерн **Single-Flight** (`ConcurrentDictionary` + `SemaphoreSlim(1, 1)`) пропускает в БД только один поток, а остальные ждут его результат.
- **Ловушка `CancellationToken`:** ожидающие потоки обязаны использовать `.WaitAsync(callerCt)`, чтобы отмена одного клиента не отменяла общую загрузку в БД для всех остальных.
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

- **Правило Probes:** проверку внешней БД или брокера **категорически нельзя** помещать в `livenessProbe`! Кратковременный сбой БД вызовет массовый `CrashLoopBackOff` всех подов и шторм рестартов. Зависимости проверяются в `readinessProbe` (убирает под с балансировки трафика).
- **Graceful Shutdown:** хук `preStop: sleep 5` даёт Ingress/kube-proxy время исключить Pod из Endpoints до того, как Kestrel получит `SIGTERM` и закроет сокеты.
- **Миграции Expand & Contract:** БД не меняется ломающим скриптом при старте пода. Сначала **Expand** (добавляем nullable-колонку, пишем в обе), затем **Transition** (бэкфилл), и только в следующем релизе **Contract** (удаление старой). Выполняется отдельным `PreSync` Job в ArgoCD до обновления подов.

## 5. Как это выглядит в БД и кэше (пример строк)

Разделённые агрегаты в PostgreSQL (`deals` + `asset_reservations`) и ключи в Redis:

| Хранилище / Сущность | Ключ / ID | Доменные поля | Технические поля |
| --- | --- | --- | --- |
| PG `deals` | `7c1a…01` | `LS-2026-0412` · 9 450 000 ₽ · `Annuity` | `status = 'Confirmed'`, `version = 4` |
| PG `asset_reservations` | `r-901` | `vin = 'XWE12345678900412'` · КАМАЗ-54901 | `status = 'Active'`, `expires_at = '+24h'` |
| Redis (кэш каталога) | `catalog:asset:XWE…412` | `{ model, price, specs }` | `TTL = 574s` (600s + jitter), `allkeys-lru` |
| Redis (Web-сессия) | `session:9f4b…c2` | `employee = 'a.ivanov'`, `branch = 'MSK-01'` | `AES-256-GCM` ciphertext, `noeviction` |

## Краткий пересказ-ответ для интервью

> «В архитектуре мы опираемся на четыре правила: 1) в **DDD** один агрегат равен одной локальной ACID-транзакции (поэтому Сделка и Резерв VIN разделены), зависимости идут внутрь (`Clean Architecture`), DI проверяется через `ValidateOnBuild`, а штатные отказы возвращаются через `Result`; 2) **gRPC поверх HTTP/2** в Kubernetes залипает на одном Pod за L4 `ClusterIP`, поэтому балансируем его либо через L7 (Envoy), либо клиентским Round-Robin поверх Headless Service (`clusterIP: None`), а удалённые поля `.proto` помечаем `reserved`; 3) в **Redis** гасим Cache Stampede через Single-Flight с обязательным `.WaitAsync(callerCt)` и TTL Jitter, витрину держим в Fail-Open, а WebSocket поверх Pub/Sub страхуем добором по REST; 4) тестируем гонки и миграции на реальных **Testcontainers** (не EF InMemory) с `FakeTimeProvider`, в K8s не кладём БД в `livenessProbe`, делаем `preStop: sleep 5` и выкатываем схемы через **Expand & Contract** в PreSync Job ArgoCD».
