# Фоновые воркеры, хостинг и отказоустойчивость в .NET 10 (на примере ProductsFlow)

> Глубокий разбор теории `IHostedService` / `BackgroundService`, жизненного цикла `Generic Host`, DI-ловушек в воркерах (**Captive Dependency**), паттернов отказоустойчивости (Reconnect Loop, Lease + Budget, Backpressure, Priority Polling, Graceful Shutdown) и полный каталог всех **14 `BackgroundService` + MassTransit-хостов** проекта ProductsFlow.

---

## 1. Зачем выносить фоновую работу в отдельные воркеры?

В новичковых проектах фоновую обработку (публикацию Outbox, чтение RabbitMQ/Kafka, генерацию отчётов, опрос внешних API) часто запускают прямо внутри Web API. Для небольшого монолита это допустимо, но в продакшн-микросервисах приводит к серьёзным проблемам:

| Критерий | Внутри Web API (`Host.Api`) | Отдельный Worker Host (`Host.*Worker`) |
| --- | --- | --- |
| **Изоляция отказов (Blast Radius)** | Пик сообщений в RabbitMQ или утечка памяти в проекции валит HTTP API и роняет p99 | Падение `SearchWorker` или `VoiceWorker` никак не влияет на приём HTTP-запросов |
| **Независимое масштабирование** | Нельзя масштабировать чтение Kafka отдельно от HTTP-трафика (HPA по CPU путает нагрузки) | API масштабируется по HTTP RPS, `OutboxWorker` — по глубине очереди/репликам (например, 2 пода в Helm), `TelegramPollingWorker` — строго 1 инстанс |
| **Принцип наименьших привилегий (Least Privilege)** | Веб-сервер, доступный из интернета, хранит секреты Admin API Keycloak, Whisper, Telegram | Секрет `identity-revocation` (Keycloak Admin REST) и `DeactivationProofKey` есть **только** у `Identity.Host.Worker`; в `Identity.Host.Api` их физически нет |
| **Сетевая поверхность (Zero-Ingress)** | Под принимает входящий трафик через Ingress | Для воркеров вешается Kubernetes `NetworkPolicy` с **запретом любых входящих подключений** (Zero-Ingress) |
| **Размер и безопасность образа** | `dotnet/aspnet:10.0` (тянет ASP.NET Core, Kestrel, Middleware) | `dotnet/runtime:10.0` (нет `Microsoft.AspNetCore.*`, меньше CVE-поверхность, меньше RAM; проверяется Architecture Test!) |

---

## 2. Внутреннее устройство `IHostedService` и `BackgroundService`

### Жизненный цикл Generic Host (`IHost`)

```mermaid
sequenceDiagram
    autonumber
    participant K8s as Kubernetes / OS
    participant Host as .NET Generic Host
    participant HS1 as HostedService #1 (например, IdentitySloMetricsSampler)
    participant HS2 as HostedService #2 (например, IdentityDeactivationWorker)
    participant App as IHostApplicationLifetime

    K8s->>Host: Запуск процесса (Program.Main → host.RunAsync)
    Host->>HS1: StartAsync(startupCt) [последовательно!]
    HS1-->>Host: Возвращает Task (BackgroundService запускает ExecuteAsync)
    Host->>HS2: StartAsync(startupCt) [последовательно!]
    HS2-->>Host: Возвращает Task
    Host->>App: ApplicationStarted.Trigger()

    Note over Host,HS2: Работа приложения (бесконечные циклы, потребление очередей)

    K8s->>Host: SIGTERM (после preStop: sleep 5)
    Host->>App: ApplicationStopping.Trigger()
    Note over Host: По умолчанию HostOptions.ShutdownTimeout = 20s
    Host->>HS2: StopAsync(shutdownCt) [в ОБРАТНОМ порядке!]
    Host->>HS1: StopAsync(shutdownCt)
    HS2-->>Host: Завершил текущий батч / ACK / rollback
    HS1-->>Host: Освободил Meter / таймер
    Host->>App: ApplicationStopped.Trigger()
    Host->>K8s: Exit Code 0
```

### Критическая ловушка `BackgroundService.ExecuteAsync`

Посмотрите, как устроен базовый класс `BackgroundService` в .NET:

```csharp
public virtual Task StartAsync(CancellationToken cancellationToken)
{
    _stoppingCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    _executeTask = ExecuteAsync(_stoppingCts.Token);
    return _executeTask.IsCompleted ? _executeTask : Task.CompletedTask;
}
```

**Опасность #1 — синхронный код до первого `await` блокирует старт ВСЕГО приложения!**
`Host` запускает все `IHostedService.StartAsync` **последовательно**. Если в начале `ExecuteAsync` написать `Thread.Sleep(...)`, синхронный `while (...)`, или долгую синхронную инициализацию до первого реального `await`, метод `ExecuteAsync` не вернёт управление в `StartAsync`, и:
- последующие воркеры вообще не запустятся;
- Kestrel в Web API не начнёт слушать порт (если воркер живёт в API);
- `IHostApplicationLifetime.ApplicationStarted` никогда не сработает, а Kubernetes убьёт под по `startupProbe`!

**Как правильно:**
- Либо сразу делать `await Task.Yield();`, если в начале цикла есть тяжёлая синхронная работа,
- либо первая же операция должна быть действительно асинхронной (`await Task.Delay(...)`, `await connection.OpenAsync(stoppingToken)`).

**Опасность #2 — поведение при необработанном исключении (`BackgroundServiceExceptionBehavior`)**
Начиная с .NET 6+, если `ExecuteAsync` падает с необработанным исключением, **весь хост останавливается** (`BackgroundServiceExceptionBehavior.StopHost` по умолчанию).
- В Kubernetes это **хорошо для фатальных ошибок** (под перезапустится, сработает алерт CrashLoopBackOff, а не «живой зомби-под с мёртвым воркером»).
- Для **транзитных сбоев** (временная недоступность PostgreSQL, RabbitMQ, Keycloak, Telegram) внутри цикла `while (!stoppingToken.IsCancellationRequested)` ставится `try / catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)` с логированием и backoff-задержкой, чтобы воркер сам переподключался, не роняя процесс.

**Опасность #3 — `IHostedLifecycleService` (.NET 8+)**
Помимо `StartAsync` / `StopAsync`, в .NET 8+ появился интерфейс `IHostedLifecycleService` с хуками `StartingAsync`, `StartedAsync`, `StoppingAsync`, `StoppedAsync` — полезно, когда нужно гарантировать прогрев кэша строго **до** открытия Kestrel на приём трафика.

---

## 3. DI-ловушка №1 в воркерах: Captive Dependency

Каждый `IHostedService` / `BackgroundService` регистрируется в DI как **Singleton** (живёт всё время работы процесса).

Что произойдёт, если напрямую внедрить в конструктор воркера **Scoped**-сервис (например, `DbContext`, `IUnitOfWork`, `IUserRepository`)?

```csharp
// ПЛОХО! Captive Dependency — в Development упадёт с InvalidOperationException (ValidateScopes),
// а в Production с выключенной проверкой превратит DbContext в вечный потоконебезопасный синглтон!
public sealed class BrokenWorker(CatalogDbContext db) : BackgroundService { ... }
```

**Последствия Captive Dependency:**
1. `DbContext` не потокобезопасен — параллельные вызовы вызовут `InvalidOperationException` или порчу данных.
2. Change Tracker `DbContext` будет копить тысячи сущностей бесконечно → **утечка памяти (OOMKilled)** и **устаревшие данные** (кэш первого уровня).
3. Соединение или транзакция могут зависнуть навсегда.

### Три правильных паттерна работы с БД из Singleton-воркера в ProductsFlow

1. **`IServiceScopeFactory` — явный scope на каждую итерацию / сообщение** (используется в `SupportVoiceWorker`, `SupportDomainOutboxWorker`, `SupportIdentityDeletionWorker`, `OrderSagaTimeoutWorker`):
   ```csharp
   await using var scope = scopeFactory.CreateAsyncScope();
   var processor = scope.ServiceProvider.GetRequiredService<ISupportOutboxProcessor>();
   await processor.ProcessBatchAsync(stoppingToken);
   ```
   > **Важно:** Используйте именно `CreateAsyncScope()` + `await using`, а не `CreateScope()` + `using`, если внутри scope есть сервисы с `IAsyncDisposable` (например, `DbContext`, `NpgsqlConnection`). Иначе синхронный `Dispose()` выбросит исключение или заблокирует поток.

2. **`IDbContextFactory<TDbContext>` / `AddPooledDbContextFactory`** (используется в `Catalog`):
   Воркер получает потокобезопасную фабрику-синглтон и на каждую операцию создаёт изолированный контекст из пула, сразу возвращая его обратно после `await using`.

3. **Singleton `NpgsqlDataSource` + лёгкие stateless-сервисы** (используется в `Identity`: `IdentityDeactivationWorker`, `KeycloakRevocationWorker`, `IdentitySloMetricsSampler`):
   `NpgsqlDataSource` потокобезопасен и сам управляет пулом подключений; на каждый SQL-запрос вызывается `await using var conn = await dataSource.OpenConnectionAsync(ct);` — нулевой оверхед на DI-scope и мгновенный возврат соединения в пул до любого сетевого вызова.

---

## 4. Полный каталог всех воркеров ProductsFlow

В проекте реализовано **14 классов `BackgroundService`** и **2 специализированных MassTransit-хоста** (плюс консюмеры в `Support.Worker`).

```mermaid
flowchart TB
    subgraph CAT["Catalog (4 отдельных Worker-хоста)"]
        CW1["CatalogOutboxWorker<br/>MS SQL Server Outbox → RabbitMQ"]
        CW2["CatalogOwnerProjectionWorker<br/>RabbitMQ user.* → owner_read_model + HMAC proof"]
        CW3["CatalogReadModelWorker<br/>RabbitMQ product/user/inv/order → PostgreSQL Read-Model"]
        CW4["CatalogSearchWorker<br/>RabbitMQ → OpenSearch (Deny-by-Default)"]
    end

    subgraph ID["Identity (1 Worker-хост + 1 API-sampler)"]
        IW1["IdentityDeactivationWorker<br/>RabbitMQ confirm + Leased Outbox publisher"]
        IW2["KeycloakRevocationWorker<br/>Priority: revocations → reactivations → reconciliations"]
        IW3["IdentitySloMetricsSampler<br/>15s SQL → volatile snapshot → Prometheus"]
    end

    subgraph ORD["Order (2 отдельных Worker-хоста)"]
        OW1["OrderOutboxWorker<br/>PostgreSQL Outbox → Apache Kafka"]
        OW2["OrderSagaTimeoutWorker + OrderSagaStateMachine<br/>Host.SagaWorker (MassTransit + Deadlines)"]
    end

    subgraph INV["Inventory (1 Worker-хост)"]
        INW1["InventoryOrderSagaConsumer<br/>MassTransit: Reserve / Allocate / Release"]
    end

    subgraph SUP["Support (1 Worker-хост: 5 BackgroundService + 3 MassTransit Consumers)"]
        SW1["SupportDomainOutboxWorker"]
        SW2["SupportIdentityDeletionWorker (GDPR)"]
        SW3["SupportVoiceWorker (S3 + Whisper)"]
        SW4["SupportTelegramPollingWorker"]
        SW5["SupportTelegramNotificationWorker"]
        SW6["Consumers: CreateTicket, BoardChanged, DeleteAudio"]
    end
```

### Детальная таблица всех 14 `BackgroundService` и MassTransit-хостов

| Сервис | Хост | Класс воркера | Вход → Выход | Ключевой паттерн надёжности |
| --- | --- | --- | --- | --- |
| **Catalog** | `Host.OutboxWorker` | `CatalogOutboxWorker` | MS SQL Server `outbox_messages` → RabbitMQ | `WITH (UPDLOCK, READPAST, ROWLOCK)` + Publisher Confirms + 2 конкурентных пода в Helm |
| **Catalog** | `Host.OwnerWorker` | `CatalogOwnerProjectionWorker` | RabbitMQ `catalog.user-events` → MS SQL Server `owner_read_model` | Inbox (`processed_identity_events`) + монотонный `last_event_id` + HMAC `OwnerBarrierProof` |
| **Catalog** | `Host.ReadModelWorker` | `CatalogReadModelWorker` | RabbitMQ (`product.*.v2`, `user.*`, `inventory.*`, `order.*`) → PostgreSQL Read-Model | Идемпотентная проекция + ручной `ACK` после commit + delayed retry + DLQ |
| **Catalog** | `Host.SearchWorker` | `CatalogSearchWorker` | RabbitMQ → OpenSearch + `owner_search_state` | Revision-aware индексация + Deny-by-Default при неизвестном статусе владельца |
| **Identity** | `Host.Worker` | `IdentityDeactivationWorker` | RabbitMQ confirm queue ↔ PG + PG `outbox_messages` → RabbitMQ | `AutomaticRecoveryEnabled = false` + явный Reconnect Loop + `IdentityLeasedOutbox` (`batchSize: 16`, `publishTimeout: 2s`) |
| **Identity** | `Host.Worker` | `KeycloakRevocationWorker` | PG (`deactivation`/`reactivation`/`reconciliation`) → Keycloak 26.8 Admin REST | Priority polling (`revocations → reactivations → reconciliations`), `Lease = 60s > Budget = 25s`, `UnconfiguredRevoker` fail-closed |
| **Identity** | `Host.Api` | `IdentitySloMetricsSampler` | PG агрегаты → `volatile IdentitySloSnapshot` → Prometheus | Non-blocking `ObservableGauge`, владение `Meter` с чистым `Dispose`, `[LoggerMessage]` zero-alloc |
| **Order** | `Host.OutboxWorker` | `OrderOutboxWorker` | PG `outbox_messages` → Apache Kafka | `FOR UPDATE SKIP LOCKED`, партиционирование по `OrderId`, `enable.idempotence = true` |
| **Order** | `Host.SagaWorker` | `OrderSagaTimeoutWorker` + `OrderSagaStateMachine` | PG `order_saga` deadlines + MassTransit bus | Таймауты шагов саги через `FOR UPDATE SKIP LOCKED`, `CompensationVersion` |
| **Inventory** | `Inventory.Worker` | `InventoryOrderSagaConsumer` *(MassTransit)* | Брокер команд саги → PG `inventory` + `reservations` | `processed_messages` inbox + детерминированная сортировка `product_id` против deadlock |
| **Support** | `Support.Worker` | `SupportDomainOutboxWorker` | PG `support` outbox → брокер / доменные события | `CreateAsyncScope()`, батчевая публикация |
| **Support** | `Support.Worker` | `SupportIdentityDeletionWorker` | RabbitMQ `user.deleted.v1` → PG `support` + S3 delete queue | GDPR-анонимизация тикетов + постановка задач на удаление аудиофайлов |
| **Support** | `Support.Worker` | `SupportVoiceWorker` | PG voice jobs + MinIO/S3 → Whisper API → PG | Асинхронная расшифровка голосовых без блокировки API и Telegram-вебхуков |
| **Support** | `Support.Worker` | `SupportTelegramPollingWorker` | Telegram Bot API `getUpdates` → PG / тикеты | Long-polling (должен работать в 1 активном экземпляре, чтобы не конфликтовать по `offset`) |
| **Support** | `Support.Worker` | `SupportTelegramNotificationWorker` | PG notification queue → Telegram Bot API | Асинхронная отправка с ретраями и защитой от rate-limit Telegram |
| **Support** | `Support.Worker` | `CreateSupportTicketConsumer`, `SupportBoardChangedConsumer`, `DeleteSupportAudioConsumer` | MassTransit + EF Core Outbox/Inbox → Redis / S3 | Realtime-сигналы доски в Redis + гарантированная очистка приватного S3-бакета |

---

## 5. Шесть главных паттернов отказоустойчивости воркеров

### Паттерн 1. Явный Reconnect Loop вместо скрытого Auto-Recovery

В `IdentityDeactivationWorker` намеренно выставлено **`AutomaticRecoveryEnabled = false`** в клиенте RabbitMQ.

**Почему?**
Встроенный `AutomaticRecoveryEnabled = true` в `RabbitMQ.Client` при сетевом разрыве пересоздаёт соединения и каналы в фоне, часто порождая гонки между старым `Channel` (на котором висит `BasicPublish` или `BasicAck`) и новым восстановленным соединением, а также скрывает реальное состояние топологии.

**Как сделано в `IdentityDeactivationWorker`:**
1. Внешний цикл `while (!stoppingToken.IsCancellationRequested)` открывает свежее соединение и два раздельных канала (`consumerChannel` для чтения подтверждений с `BasicQos(prefetchCount)` и `publishChannel` для Outbox с `PublisherConfirms`).
2. При любом сетевом исключении или событии `ConnectionShutdownAsync` внутренний цикл немедленно прерывается, ресурсы чисто закрываются (`await using`), и после `ReconnectDelay` (например, `2s`) цикл создаёт полностью свежее соединение, заново декларирует топологию и переподписывается.
3. Все неподтверждённые (`unacked`) сообщения RabbitMQ автоматически передоставляет после закрытия канала.

### Паттерн 2. Lease + Budget (Аренда дольше сетевого бюджета)

В `KeycloakRevocationWorker` (и `IdentityLeasedOutbox`) действует жёсткое математическое неравенство:

```text
LeaseDuration (60s)  >>  RequestBudget (25s)  +  DB Commit Overhead (< 1s)
```

```mermaid
sequenceDiagram
    participant W1 as Worker #1
    participant PG as PostgreSQL
    participant KC as Keycloak Admin REST
    participant W2 as Worker #2

    W1->>PG: TX1: Claim (FOR UPDATE SKIP LOCKED)<br/>SET lease_id = L1, next_attempt_at = now + 60s
    Note over W1,PG: Соединение PG возвращено в пул!
    W1->>KC: HTTP с linked CTS (budget = 25s)
    Note over W1: Допустим, W1 завис на GC/сети на 65 секунд!
    W2->>PG: TX2: Claim (next_attempt_at <= now)<br/>SET lease_id = L2, next_attempt_at = now + 60s
    W2->>KC: Успешно отзывает сессии
    W2->>PG: TX3: UPDATE ... WHERE lease_id = L2 (1 row affected!)
    Note over W1: W1 наконец просыпается и пытается записать свой результат
    W1->>PG: TX4: UPDATE ... WHERE lease_id = L1 (0 rows affected!)
    Note over W1: Fencing-токен lease_id предотвратил перезапись!
```

`lease_id` играет роль **Fencing Token**: даже при сетевой паузе (Stop-the-World GC, разрыв TCP) «зомби-воркер» не способен затереть более свежий результат нового владельца аренды.

### Паттерн 3. Priority Polling (Защита критичного трафика от Starvation)

В `KeycloakRevocationWorker` один цикл обслуживает три очереди задач с разным приоритетом:

```csharp
// Псевдокод приоритетного цикла KeycloakRevocationWorker
if (await TryProcessRevocationAsync(ct))    continue; // 1. Высший приоритет: отзыв доступа!
if (await TryProcessReactivationAsync(ct))  continue; // 2. Средний приоритет: реактивация
if (await TryProcessReconciliationAsync(ct)) continue; // 3. Низкий приоритет: фоновая сверка
await Task.Delay(idleDelay, clock, ct);                // Очереди пусты — спим
```

**Зачем это нужно:** если администратор запустил пакетную историческую сверку на 50 000 пользователей (`historical-deactivations`), экстренная деактивация скомпрометированного аккаунта **не будет ждать в конце очереди** — на следующей же итерации она перехватит управление первой!

### Паттерн 4. Backpressure, Prefetch и Batching

Без ограничения входящего потока воркер может выкачать из RabbitMQ 100 000 сообщений в RAM и упасть по OOM:
- **RabbitMQ `BasicQos(prefetchSize: 0, prefetchCount: N, global: false)`:** брокер не отдаст воркеру больше `N` неподтверждённых сообщений одновременно.
- **Outbox `batchSize: 16`:** `IdentityLeasedOutbox` забирает не более 16 сообщений за один claim — это удерживает время обработки пачки намного ниже `LeaseDuration` и не создаёт огромных транзакций.
- **Idle Polling vs Active Drain:** когда пачка не пустая, воркер сразу переходит к следующей итерации без паузы; пауза (`IdleDelay`) выполняется только когда работы нет.

### Паттерн 5. Exponential Backoff + Jitter + Poison Message Isolation

Если внешний сервис (Keycloak, PSP, Telegram, OpenSearch) упал:
- Повторять запрос каждые 100 мс — значит устроить ему DDoS (**Retry Storm**).
- Используется экспоненциальный backoff (`5s → 15s → 30s → 1m → 5m` с потолком `MaxBackoff`).
- **Jitter** (случайный разброс ±10–20%) рассыпает одновременные повторы от десятков подов во времени, не давая им ударить в БД/IdP синхронной волной.
- **Poison Messages (отравленные сообщения):** битый JSON или необрабатываемая ошибка схемы не должны бесконечно крутиться в голове очереди (Head-of-Line Blocking). После `N` попыток сообщение уходит в **DLQ** (Dead-Letter Queue) или помечается `failed` с алертом.

### Паттерн 6. Zero-502 Graceful Shutdown (K8s + .NET)

Когда Kubernetes останавливает под воркера (RollingUpdate или scale-down):
1. K8s посылает `SIGTERM` (у API перед этим выполняется `preStop: sleep 5`, чтобы `kube-proxy` убрал под из эндпоинтов).
2. Generic Host переводит `stoppingToken` в отменённое состояние.
3. Воркер **не обрывает** текущую обработку на полуслове, если транзакция уже в процессе фиксации, а корректно доходит до безопасной точки (commit + `BasicAck` либо rollback + закрытие канала), укладываясь в `HostOptions.ShutdownTimeout = 20s`.
4. `terminationGracePeriodSeconds: 30` оставляет 5-секундный буфер на закрытие пулов и сброс телеметрии OpenTelemetry до принудительного `SIGKILL`.

---

## 6. Как выбирать модель хостинга для фоновой задачи?

| Сценарий | Лучший выбор | Пример в ProductsFlow |
| --- | --- | --- |
| Неблокирующий сбор локальных метрик для `/metrics` того же процесса | `BackgroundService` внутри `Host.Api` | `IdentitySloMetricsSampler` |
| Публикация Outbox (должна масштабироваться горизонтально и быть изолирована от API) | Отдельный `Host.OutboxWorker` (`dotnet/runtime:10.0`) | `CatalogOutboxWorker`, `OrderOutboxWorker` |
| Интеграция с критичными секретами (Admin REST Keycloak, HMAC proof) | Выделенный Zero-Ingress `Host.Worker` | `Identity.Host.Worker` |
| Потребление команд/событий с ретраями, DLQ и сагами | MassTransit Worker Host | `Order.Host.SagaWorker`, `Inventory.Worker`, `Support.Worker` |
| Одноразовые задачи на деплое (миграции БД) | Kubernetes `Job` (`Host.Migrator`, `DOTNET_gcServer=0`) | `Catalog.Host.Migrator`, `Order.Host.Migrator` |
| Опрос API, не поддерживающего параллельных читателей | Single-replica Worker или Leader Election (Redis/PG advisory lock) | `SupportTelegramPollingWorker` |

---

## 7. Вопросы для самопроверки и собеседования

1. Что произойдёт при старте ASP.NET Core / Generic Host, если в `BackgroundService.ExecuteAsync` выполнить долгий синхронный код до первого `await`?
2. Что такое **Captive Dependency**, почему она особенно часто встречается в `BackgroundService` и какими тремя способами её решают в .NET?
3. В чём разница между `CreateScope()` и `CreateAsyncScope()` при работе с `DbContext` или `NpgsqlConnection` внутри воркера?
4. Почему в `IdentityDeactivationWorker` отключён `AutomaticRecoveryEnabled` в RabbitMQ и вместо него написан явный Reconnect Loop?
5. Объясните роль `lease_id` (Fencing Token) и неравенства `LeaseDuration > RequestBudget` в `KeycloakRevocationWorker`. Что случится без проверки `WHERE lease_id = @lease`?
6. Как `KeycloakRevocationWorker` защищает срочную деактивацию пользователя от «голодания» (starvation) во время массовой сверки `historical-deactivations`?
7. Зачем `Identity.Host.Worker` и `Catalog.Host.*Worker` собираются на `dotnet/runtime:10.0` без ASP.NET Core и закрываются Zero-Ingress `NetworkPolicy`?
8. Как устроено ограничение нагрузки (**Backpressure**) в RabbitMQ-консюмере (`prefetchCount`) и что случится при `prefetchCount = 0` (без лимита)?
9. Зачем нужен **Jitter** при Exponential Backoff и что такое **Head-of-Line Blocking** от Poison Message?
10. Чем отличается поведение .NET по умолчанию при необработанном исключении в `BackgroundService` (`StopHost` vs `Ignore`), и какое поведение безопаснее в Kubernetes?
