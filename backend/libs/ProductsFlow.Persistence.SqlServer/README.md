# ProductsFlow.Persistence.SqlServer — Памятка библиотечного слоя

Общая платформенная инфраструктурная библиотека доступа к **MS SQL Server** для микросервисов `ProductsFlow` (в текущей топологии используется write-стороной микросервиса `Catalog`, тогда как выделенная Read-Model БД `Catalog` и write-БД `Order`/`Inventory`/`Identity` работают на PostgreSQL, а Read-Model `Inventory` — на MongoDB).

Реализует доменно-независимые инфраструктурные механизмы: **Event Store** (`IEventStore`), **Transactional Outbox** (`ITransactionalEventOutbox` и `IOutboxTransactionFactory`), **Transactional Inbox** (`SqlServerCommandInboxRow`), **Savepoints** (`SAVE TRANSACTION`) и классификацию ошибок T-SQL (`SqlServerErrorHelper`).

---

## Структура библиотеки

```text
backend/libs/ProductsFlow.Persistence.SqlServer/
├── Inject.cs                                              # AddSqlServerPersistence: IOptionsMonitor<SqlServerPersistenceOptions> + ValidateOnStart
├── Configuration/
│   └── SqlServerPersistenceOptions.cs                     # CommandTimeoutSeconds, MaxRetryCount, MaxRetryDelaySeconds
├── EntityFramework/
│   ├── Models/
│   │   ├── SqlServerEventStreamRow.cs                     # Заголовок потока (aggregate_type, aggregate_id, version, updated_at)
│   │   ├── SqlServerStoredEventRow.cs                     # Строка события Event Store (NVARCHAR(MAX) JSON + ISJSON=1 + UX event_id)
│   │   ├── SqlServerEventOutboxRow.cs                     # Таблица dbo.outbox_messages (attempts, last_error, next_attempt_at, published_at)
│   │   └── SqlServerCommandInboxRow.cs                    # Таблица dbo.command_inbox для дедупликации входящих команд
│   ├── Configurations/
│   │   ├── SqlServerEventStreamRowConfiguration.cs        # PK (aggregate_type, aggregate_id) + CHECK (version >= 0)
│   │   ├── SqlServerStoredEventRowConfiguration.cs        # PK (aggregate_type, aggregate_id, version) + UX (event_id) + CHECK (ISJSON=1)
│   │   ├── SqlServerEventOutboxRowConfiguration.cs        # Фильтрованный индекс IX_outbox_messages_unpublished WHERE [published_at] IS NULL
│   │   └── SqlServerCommandInboxRowConfiguration.cs       # PK (command_id), длина ключей и ограничения NOT NULL
│   ├── SqlServerStorageContext.cs                         # Подключение DbContext к существующему SqlConnection + SqlTransaction
│   ├── SqlServerErrorHelper.cs                            # Распознавание SqlException.Number: 2601, 2627, 1205 и поиск имени индекса/ограничения
│   ├── SqlServerAtomic.cs                                 # Точки сохранения SAVE TRANSACTION / ROLLBACK TRANSACTION внутри активной транзакции
│   └── SqlServerInsert.cs                                 # Идемпотентная вставка TryAddAsync с откатом только savepoint при 2601/2627
├── EventSourcing/
│   └── SqlServerEventStore.cs                             # Реализация IEventStore поверх EF Core + WITH (UPDLOCK, ROWLOCK) + ExpectedVersion
└── Outbox/
    ├── SqlServerOutboxTransaction.cs                      # Горячий polling через прямой SqlCommand + WITH (UPDLOCK, READPAST, ROWLOCK)
    ├── SqlServerOutboxTransactionFactory.cs               # Фабрика IOutboxTransactionFactory поверх пулируемого SqlConnection
    └── SqlServerTransactionalEventOutbox.cs               # Запись интеграционных событий в dbo.outbox_messages в транзакции EF Core
```

---

## Жёсткие правила библиотеки

1. **Полная независимость от доменов микросервисов:** библиотека ссылается только на `ProductsFlow.Kernel.Domain`, `ProductsFlow.Kernel.Platform` и провайдер `Microsoft.EntityFrameworkCore.SqlServer`. Запрещены любые ссылки на `Catalog`, `Identity`, `Inventory`, `Order`, `Payment` или `Support`.
2. **Атомарность в одной физической транзакции:** `SqlServerEventStore.AppendAsync` и `SqlServerTransactionalEventOutbox.AppendAsync` **никогда не открывают и не фиксируют собственную транзакцию** — они требуют уже открытой физической транзакции `IDbContextTransaction` (Unit of Work), чтобы Event Store, проекция, аудит и Outbox фиксировались единым `COMMIT`.
3. **Запрет скрытого `EnableRetryOnFailure` поверх пользовательских транзакций:** EF Core `SqlServerRetryingExecutionStrategy` конфликтует с явным `Database.BeginTransactionAsync()`. Транзакционный retry на deadlock (`1205`) должен выполняться целиком на границе всей бизнес-операции, а не внутри отдельной команды EF Core.
4. **Безопасная параметризация T-SQL:** все табличные подсказки (`WITH (UPDLOCK, ROWLOCK)`) выполняются через `FromSqlInterpolated` (автоматическая параметризация `SqlParameter`) либо через явные `SqlParameter` в `SqlCommand` — никакой конкатенации строк.

---

## Теоретическая основа слоя

### 1. Движок блокировок MS SQL Server (Lock Manager): почему `UPDLOCK + READPAST + ROWLOCK` жизненно необходимы

В отличие от PostgreSQL, где для конкурентного чтения очереди есть встроенная синтаксическая конструкция `SELECT ... FOR UPDATE SKIP LOCKED`, в **MS SQL Server** управление блокировками строится через **Lock Manager** и иерархию режимов блокировок (`S`, `U`, `X`, `IS`, `IX`, `IU`):

- **`S` (Shared Lock — разделяемая):** берётся при обычном `SELECT` (в классическом `READ COMMITTED` без RCSI). Несколько транзакций могут одновременно держать `S`-блокировку на одной строке.
- **`X` (Exclusive Lock — исключительная):** требуется для `UPDATE`/`DELETE`. Несовместима ни с `S`, ни с `U`, ни с другой `X`.
- **`U` (Update Lock — блокировка намерения обновления):** ключевая асимметричная блокировка MS SQL Server! Она совместима с `S` (обычные читатели не блокируются), но **несовместима с другой `U` или `X`**.

#### Классический AB/BA Deadlock (ошибка `1205`) без `UPDLOCK`:
Представим два пода `Host.OutboxWorker`, которые одновременно читают непубликованные строки из `dbo.outbox_messages` обычным `SELECT`, а затем обновляют `published_at`:
1. Воркер A читает строку `#42` → берёт `S`-блокировку.
2. Воркер B читает ту же строку `#42` → тоже берёт `S`-блокировку (они совместимы!).
3. Воркер A пытается сделать `UPDATE` → запрашивает конвертацию `S → X`, но ждёт, пока Воркер B отпустит свою `S`.
4. Воркер B пытается сделать `UPDATE` → запрашивает конвертацию `S → X`, но ждёт, пока Воркер A отпустит свою `S`.
5. **Мгновенный цикл ожидания → Lock Monitor убивает одну из транзакций с `SqlException.Number == 1205` (Deadlock Victim)!**

#### Как это решает комбинация `WITH (UPDLOCK, READPAST, ROWLOCK)` в [`SqlServerOutboxTransaction.cs`](Outbox/SqlServerOutboxTransaction.cs):
```sql
SELECT TOP (@limit) id, event_id, event_type, aggregate_type, aggregate_id, payload, trace_context, occurred_at, attempts
FROM dbo.outbox_messages WITH (UPDLOCK, READPAST, ROWLOCK)
WHERE published_at IS NULL
  AND (next_attempt_at IS NULL OR next_attempt_at <= @now)
ORDER BY id ASC;
```
- **`UPDLOCK`:** сразу захватывает `U`-блокировку при чтении — второй воркер физически не может взять `U` на ту же строку, что полностью исключает конвертационный deadlock `S → X`.
- **`READPAST`:** аналог PostgreSQL `SKIP LOCKED` — вместо блокирующего ожидания чужих захваченных строк второй воркер **мгновенно перепрыгивает их** и забирает следующий свободный батч (`id > ...`). Это позволяет горизонтально масштабировать `Host.OutboxWorker` в Kubernetes до десятков реплик с линейным ростом пропускной способности.
- **`ROWLOCK`:** подсказывает Lock Manager брать гранулярную строковую блокировку вместо страничной (`PAGLOCK`). Без `ROWLOCK` при блокировке 8-килобайтной страницы данных `READPAST` пропустил бы **всю страницу целиком** (десятки соседних несвязанных сообщений!).

> **Важный нюанс Lock Escalation:** если одна транзакция захватит > ~5 000 строковых блокировок в одной таблице, MS SQL Server автоматически эскалирует их в блокировку всей таблицы (`TABLOCK`), чтобы сэкономить память Lock Manager. Поэтому `ClaimUnpublishedAsync` всегда ограничивает размер пачки `TOP (@limit)` (по умолчанию 50–100 строк).

### 2. RCSI (`READ_COMMITTED_SNAPSHOT ON`) vs классический `READ COMMITTED`

По умолчанию в PostgreSQL читатели никогда не блокируют писателей и писатели не блокируют читателей (архитектура MVCC — Multi-Version Concurrency Control). В MS SQL Server по умолчанию классический `READ COMMITTED` **пессимистический**: читатель ждёт снятия `X`-блокировки писателя.

Чтобы MS SQL Server под высокой нагрузкой вёл себя столь же предсказуемо на чтении, в `Catalog` рекомендуется включать на уровне базы:
```sql
ALTER DATABASE [productsflow_catalog] SET READ_COMMITTED_SNAPSHOT ON;
```
- При включённом **RCSI** движок хранит предыдущие версии изменяемых строк в `tempdb` version store — обычные `SELECT`-запросы витрины читают согласованный снимок без блокировок.
- При этом наши критические операции записи (`SqlServerEventStore.ReadAsync(..., forUpdate: true)` и `SqlServerOutboxTransaction.ClaimUnpublishedAsync`) используют явные хинты `WITH (UPDLOCK, ROWLOCK)` — они **сознательно обходят версионный снимок** и всегда синхронизируются на актуальной строке, гарантируя строгую линейную последовательность версий потока (`version = 1, 2, 3, ...`) без разрывов.

### 3. Фильтрованный B-Tree индекс Outbox (`WHERE [published_at] IS NULL`)

Таблица `dbo.outbox_messages` — одна из самых горячих и быстрорастущих таблиц в микросервисной системе. За месяц через неё проходят миллионы событий, 99.99% из которых уже опубликованы (`published_at IS NOT NULL`).
- Обычный индекс по `(published_at, next_attempt_at, id)` хранит **все миллионы опубликованных строк** → растёт на гигабайты, вытесняет рабочие данные из Buffer Pool и фрагментирует страницы при каждом `UPDATE`.
- **Фильтрованный индекс** в [`SqlServerEventOutboxRowConfiguration.cs`](EntityFramework/Configurations/SqlServerEventOutboxRowConfiguration.cs):
  ```csharp
  builder.HasIndex(row => new { row.NextAttemptAt, row.Id })
      .HasDatabaseName("IX_outbox_messages_unpublished")
      .HasFilter("[published_at] IS NULL");
  ```
  Как только воркер выставляет `published_at = @now`, строка **физически удаляется из B-Tree индекса**. Размер индекса всегда пропорционален только текущему хвосту неотправленных сообщений (обычно 0–500 строк = 1 страница в 8 КБ, постоянно лежащая в RAM Buffer Pool). Polling-запрос выполняется за микросекунды с `Index Seek` и 0 лишних чтений с диска!

### 4. Savepoints (`SAVE TRANSACTION`) vs PostgreSQL `SAVEPOINT`

Когда `SqlServerInsert.TryAddAsync` пытается идемпотентно вставить строку в `dbo.event_streams` или `dbo.processed_messages`, а параллельная транзакция успела сделать это на миллисекунду раньше, MS SQL Server выбрасывает `SqlException` (`2601` или `2627`).
- В PostgreSQL любая ошибка внутри транзакции переводит **всю транзакцию** в состояние `aborted` (дальнейшие запросы падают с `25P02`), если перед проблемной операцией не был поставлен `SAVEPOINT`.
- В MS SQL Server `SAVE TRANSACTION <name>` (через `IDbContextTransaction.CreateSavepointAsync`) решает ту же задачу единообразно и безопасно: при отказе бизнес-операции или конфликте вставки (`2601`/`2627`) откатываются **только изменения внутри этой точки сохранения**, очищается `ChangeTracker`, а внешняя транзакция Unit of Work остаётся полностью живой!
- Имя точки сохранения ограничено 32 символами. Формат GUID `N` занимает ровно 32 символа и подходит для вложенных операций.
- Особенность T-SQL: в отличие от PostgreSQL, в MS SQL Server **нет команды `RELEASE SAVEPOINT`** (метод `ReleaseSavepointAsync` в провайдере SQL Server — это безопасный no-op, но мы вызываем его для симметрии с `IDbContextTransaction`).

### 5. Коды ошибок `SqlException.Number` (`2601`, `2627`, `1205`)

В PostgreSQL любое нарушение уникальности (и первичный ключ, и уникальный индекс) имеет единый `SqlState = "23505"`. В **MS SQL Server кодов ДВА**, и это одна из самых частых ошибок при миграции с PostgreSQL:
- **`2627`** — нарушение `PRIMARY KEY` или `UNIQUE CONSTRAINT` (например, `PK_event_store_streams`, `PK_processed_messages`).
- **`2601`** — нарушение `UNIQUE INDEX` (например, `UX_event_store_events_event_id` для дедупликации событий по `event_id`).
- **`1205`** — транзакция выбрана жертвой взаимоблокировки (Deadlock Victim).

[`SqlServerErrorHelper.cs`](EntityFramework/SqlServerErrorHelper.cs) инкапсулирует проверку обоих кодов (`2601` и `2627`) и точное сопоставление имени ограничения/индекса, чтобы ни один репозиторий не перепутал конфликт уникальности события с неожиданной ошибкой БД.

### 6. Сводное сравнение PostgreSQL vs MS SQL Server в `ProductsFlow`

| Механизм | PostgreSQL (`Persistence.Postgres`) | MS SQL Server (`Persistence.SqlServer`) |
|---|---|---|
| **Конкурентный захват Outbox** | `FOR UPDATE SKIP LOCKED` | `WITH (UPDLOCK, READPAST, ROWLOCK)` |
| **Пессимистичная блокировка строки** | `FOR UPDATE` | `WITH (UPDLOCK, ROWLOCK)` |
| **Нарушение уникальности** | `PostgresException { SqlState == "23505" }` | `SqlException.Number` = **`2601`** (индекс) или **`2627`** (PK/UQ) |
| **Жертва deadlock** | `SqlState == "40P01"` | `SqlException.Number == 1205` |
| **Хранение и проверка JSON** | Колонка `jsonb` | `NVARCHAR(MAX)` + `CHECK (ISJSON([data]) = 1)` |
| **Фильтрованный индекс Outbox** | `WHERE published_at IS NULL` | `HasFilter("[published_at] IS NULL")` |
| **Точки сохранения** | `SAVEPOINT` / `RELEASE SAVEPOINT` | `SAVE TRANSACTION` / `ROLLBACK TRANSACTION` |

---

## Карта паттернов библиотеки

| Паттерн | Где реализован в коде | Зачем нужен |
|---|---|---|
| **Event Store (Optimistic + Pessimistic Concurrency)** | [`EventSourcing/SqlServerEventStore.cs`](EventSourcing/SqlServerEventStore.cs) | Атомарно дописывает события с проверкой `expectedVersion`, защищая поток агрегата от разрывов и гонок через `WITH (UPDLOCK, ROWLOCK)`. |
| **Transactional Outbox (Writer + Polling Reader)** | [`Outbox/SqlServerTransactionalEventOutbox.cs`](Outbox/SqlServerTransactionalEventOutbox.cs), [`Outbox/SqlServerOutboxTransaction.cs`](Outbox/SqlServerOutboxTransaction.cs) | Гарантирует доставку интеграционных событий в RabbitMQ (at-least-once) без проблемы Dual Write. |
| **Competing Consumers без блокировок** | [`Outbox/SqlServerOutboxTransaction.cs`](Outbox/SqlServerOutboxTransaction.cs) | `WITH (UPDLOCK, READPAST, ROWLOCK)` позволяет запускать несколько реплик Outbox-воркера параллельно без дублирования и deadlock. |
| **Nested Atomicity / Savepoint** | [`EntityFramework/SqlServerAtomic.cs`](EntityFramework/SqlServerAtomic.cs), [`EntityFramework/SqlServerInsert.cs`](EntityFramework/SqlServerInsert.cs) | Идемпотентная вставка и локальный откат частичной операции без разрушения внешней транзакции Unit of Work. |
| **Database Error Translation** | [`EntityFramework/SqlServerErrorHelper.cs`](EntityFramework/SqlServerErrorHelper.cs) | Превращает низкоуровневые коды `SqlException` (`2601`, `2627`, `1205`) в чистые предикаты, скрывая детали ADO.NET драйвера. |
| **Dual Access Strategy (EF Core + Raw ADO.NET)** | `SqlServerEventStore` (EF Core) vs `SqlServerOutboxTransaction` (`SqlCommand`) | Использует EF Core там, где нужна единая транзакция с моделью агрегата, и сырой `SqlCommand` на высокочастотном фоновом polling. |
| **Options Monitor + Fail-Fast Validation** | [`Inject.cs`](Inject.cs), [`Configuration/SqlServerPersistenceOptions.cs`](Configuration/SqlServerPersistenceOptions.cs) | Валидирует таймауты и лимиты при старте процесса (`ValidateDataAnnotations().ValidateOnStart()`). |

---

## Конструкции C# и внутреннее устройство .NET в этой библиотеке

### 1. Прямой `SqlCommand` + `SqlDataReader` vs EF Core `DbContext` на фоновом polling
Воркер `Host.OutboxWorker` опрашивает таблицу `dbo.outbox_messages` раз в 0.5–1 секунду на каждой реплике 24/7 — это сотни тысяч тиков в сутки.
- Создание EF Core `DbContext` на каждый тик даже из пула задействует `ChangeTracker`, материализацию `InternalEntityEntry`, проверку `ValueComparer` и построение дерева выражений.
- В [`SqlServerOutboxTransaction.cs`](Outbox/SqlServerOutboxTransaction.cs) используется прямой **`SqlConnection` (из встроенного ADO.NET Connection Pool Microsoft.Data.SqlClient)** + **`SqlCommand`** + чтение колонок по целочисленным индексам (`reader.GetInt64(0)`, `reader.GetGuid(1)`, `reader.GetString(2)`).
- Результат: **0 аллокаций EF Core `DbContext` и `ChangeTracker`**, нулевая нагрузка на Gen 0 при пустых тиках polling, предсказуемый план выполнения T-SQL с переиспользованием кэша планов SQL Server.

### 2. Ручной `Detach` записей `ChangeTracker` в `SqlServerEventStore`
В [`SqlServerEventStore.cs`](EventSourcing/SqlServerEventStore.cs) после `SaveChangesAsync()` все только что добавленные `SqlServerStoredEventRow` немедленно переводятся в `EntityState.Detached`:
- Зачем: события в Event Store **неизменяемы (append-only)** — после вставки они никогда не будут обновляться в рамках текущей транзакции.
- Если оставить их в `ChangeTracker`, при повторных вызовах `SaveChangesAsync()` (например, сохранение проекции + аудита + Outbox в той же транзакции) алгоритм `DetectChanges()` будет зря сканировать свойства всех событий и сравнивать их со snapshot-копиями (сложность $O(N \times M)$ по количеству отслеживаемых сущностей и полей). `Detach` держит `ChangeTracker` минимальным.

### 3. `FromSqlInterpolated` и защита от SQL Injection
В [`SqlServerEventStore.cs`](EventSourcing/SqlServerEventStore.cs) хинт `WITH (UPDLOCK, ROWLOCK)` невозможно выразить чистым LINQ — требуется SQL.
- **Почему именно `FromSqlInterpolated($"...")`, а НЕ `FromSqlRaw($"...")`:** C#-компилятор превращает интерполированную строку, переданную в параметр типа `FormattableString`, в объект `FormattableString` с массивом аргументов. EF Core извлекает каждый аргумент и привязывает его как типизированный `SqlParameter` (`@p0`, `@p1`) — подстановка пользовательских данных в текст SQL физически невозможна, а план запроса кэшируется в SQL Server Plan Cache без фрагментации.

### 4. `IAsyncDisposable` и детерминированное освобождение `SqlTransaction` / `SqlConnection`
В [`SqlServerOutboxTransaction.cs`](Outbox/SqlServerOutboxTransaction.cs) метод `DisposeAsync()` использует блок `try / finally`: сначала асинхронно освобождается `SqlTransaction` (если не было `CommitAsync()`, ADO.NET автоматически откатывает транзакцию и снимает все `U`-блокировки), и **гарантированно** в `finally` вызывается `connection.DisposeAsync()`, возвращающий TCP-соединение в пул `Microsoft.Data.SqlClient` даже при сетевом обрыве во время отката.

### 5. `SqlParameter` с явным `SqlDbType` и размером (`NVarChar`)
При передаче строковых параметров через `AddWithValue` драйвер `Microsoft.Data.SqlClient` выводит длину `NVARCHAR(len)` равной точной длине конкретной строки (`NVARCHAR(17)`, `NVARCHAR(42)` и т.д.). В MS SQL Server разная длина параметра порождает **разные записи в Plan Cache (Plan Cache Bloat)** и тратит гигабайты памяти сервера БД. Явная типизация параметров (`SqlDbType.DateTimeOffset`, `SqlDbType.Int`, `SqlDbType.BigInt`, `SqlDbType.NVarChar`) сохраняет единственный переиспользуемый план запроса.

---

## Антипаттерны, которые мы рассмотрели и осознанно НЕ взяли

| Антипаттерн | В чём скрытая опасность | Что используем вместо него |
|---|---|---|
| **Polling Outbox обычным `SELECT` без `UPDLOCK, READPAST`** | Две реплики воркера берут `S`-блокировки на одни и те же строки, а при `UPDATE` ловят циклический deadlock (`1205`) либо публикуют дубли. | `SELECT TOP (@limit) ... WITH (UPDLOCK, READPAST, ROWLOCK)` в [`SqlServerOutboxTransaction.cs`](Outbox/SqlServerOutboxTransaction.cs). |
| **Проверка только кода ошибки `2627` (забыли `2601`)** | В SQL Server нарушение `UNIQUE INDEX` (например, `UX_event_store_events_event_id`) отдаёт код `2601`, а не `2627`. Идемпотентная вставка падала бы необработанным исключением. | Единый [`SqlServerErrorHelper.IsUniqueViolation(...)`](EntityFramework/SqlServerErrorHelper.cs), проверяющий оба кода `2601` и `2627`. |
| **Полный индекс по `outbox_messages(published_at, id)` без фильтра** | Миллионы уже отправленных сообщений навсегда остаются в B-Tree индексе, вытесняя горячие данные из Buffer Pool. | Фильтрованный индекс `HasFilter("[published_at] IS NULL")` — в индексе лежат только ещё не отправленные строки. |
| **EF Core `DbContext` внутри 1-секундного Outbox polling** | Лишние аллокации `ChangeTracker`, snapshot-объектов и LINQ-трансляции сотни тысяч раз в сутки. | Прямой `SqlCommand` + ординальный `SqlDataReader` поверх пулируемого `SqlConnection`. |
| **Скрытое включение `EnableRetryOnFailure()` на транзакционном `DbContext`** | `BeginTransactionAsync()` немедленно падает с `InvalidOperationException` внутри `SqlServerRetryingExecutionStrategy`. | Раздельное управление транзакциями; при необходимости retry выполняется целиком на уровне Unit of Work. |
| **Чтение всей очереди без `TOP (@limit)`** | Провоцирует Lock Escalation (`ROWLOCK → TABLOCK`) на ~5 000 строках, останавливая запись в `outbox_messages` для всех команд API. | Строгий лимит батча `TOP (@limit)` + `ROWLOCK`. |
| **Зависимость платформенной библиотеки от `Catalog.Domain`** | Превращает общую библиотеку в связанный кусок одного сервиса, делая невозможным переиспользование. | Зависимость только от `Kernel.Domain` и `Kernel.Platform`. |
