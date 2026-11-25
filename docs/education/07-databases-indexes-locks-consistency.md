# Базы данных (PostgreSQL и MS SQL Server): Индексы, Блокировки, Транзакции и Согласованность

> Глубокая теория по реляционным СУБД и конкретные приёмы из ProductsFlow: MVCC vs Lock Manager, уровни изоляции, предотвращение deadlock, `FOR UPDATE SKIP LOCKED` vs `UPDLOCK + READPAST + ROWLOCK`, частичные и `CONCURRENTLY`-индексы, savepoints и оптимизация EF Core / Npgsql.

---

## 1. ACID, уровни изоляции и аномалии транзакций

### Аномалии параллельного доступа
1. **Dirty Read (грязное чтение):** чтение незафиксированных данных другой транзакции (если она откатится — мы прочитали несуществующее).
2. **Non-Repeatable Read (неповторяемое чтение):** два одинаковых `SELECT` одной строки внутри транзакции вернули разные значения, потому что параллельная транзакция успела сделать `UPDATE + COMMIT`.
3. **Phantom Read (фантомное чтение):** повторный `SELECT ... WHERE ...` вернул новые строки, вставленные параллельной транзакцией.
4. **Lost Update (потерянное обновление):** две транзакции прочитали `version = 1`, обе изменили и записали — вторая затёрла изменения первой.
5. **Write Skew (перекос записи):** две транзакции читают пересекающееся множество, проверяют инвариант, обновляют *разные* строки и вместе нарушают инвариант (пример: «должен остаться хотя бы один активный админ» — два админа одновременно деактивируют друг друга!).

### Уровни изоляции в PostgreSQL vs MS SQL Server

| Уровень изоляции | PostgreSQL (MVCC) | MS SQL Server |
| --- | --- | --- |
| **Read Uncommitted** | Работает как `Read Committed` (грязного чтения в PG не бывает) | Допускает Dirty Read (`NOLOCK`) — **опасно!** |
| **Read Committed** *(default)* | Каждый **SQL-оператор** видит свой снимок зафиксированных данных; читатели не блокируют писателей | По умолчанию ставит `S`-блокировки (читатели блокируют писателей!), но с **RCSI (`READ_COMMITTED_SNAPSHOT ON`)** работает через версионирование в TempDB аналогично PG |
| **Repeatable Read** | Снимок берётся на **всю транзакцию**; предотвращает Non-Repeatable, Phantom и Lost Update (`40001`), но допускает Write Skew | Удерживает `S`-блокировки на прочитанных строках до `COMMIT` (высокий риск deadlock!) |
| **Serializable** | **SSI (Serializable Snapshot Isolation):** отслеживает rw-зависимости, отменяет конфликты (`40001`), предотвращает даже Write Skew | Range locks (блокировка диапазонов ключей) — сильное падение параллелизма |

**Подход ProductsFlow:** используется `Read Committed` (в SQL Server — с RCSI) + **явные целевые блокировки** (`FOR UPDATE`, `UPDLOCK`) и **оптимистичные версии** (`version`, `ExpectedVersion`) ровно на тех строках, где нужен строгий инвариант. Это даёт одновременно максимальный throughput и 100% защиту от Lost Update и гонок.

---

## 2. MVCC (PostgreSQL) vs Lock Manager + RCSI (MS SQL Server)

### PostgreSQL: как работает MVCC
- В PostgreSQL `UPDATE` **не перезаписывает** строку на месте — он помечает старую версию кортежа (`tuple`) полем `xmax = current_txid` и вставляет новую версию с `xmin = current_txid`.
- Поэтому читатели видят старую версию без блокировки, а писатели не ждут читателей.
- **Цена MVCC:** «мёртвые» кортежи (dead tuples) накапливаются и требуют уборки **Autovacuum** (`VACUUM`); при частых `UPDATE` на таблицах-очередях (`outbox_messages`) важно следить за bloat и использовать HOT-обновления (когда обновляемые колонки не входят в индексы).

### MS SQL Server: Lock Manager и почему `WITH (UPDLOCK, READPAST, ROWLOCK)` жизненно важен

В MS SQL Server Lock Manager использует иерархию блокировок: `S` (Shared — чтение), `U` (Update — намерение обновить), `X` (Exclusive — запись), `IS/IX/IU` (Intent — на странице/таблице).

#### Классический Conversion Deadlock (ошибка `1205`) без `UPDLOCK`:
```mermaid
sequenceDiagram
    participant T1 as Worker 1 (без UPDLOCK)
    participant Row as Строка в SQL Server
    participant T2 as Worker 2 (без UPDLOCK)

    T1->>Row: SELECT (берёт S-lock)
    T2->>Row: SELECT (тоже берёт S-lock — S совместим с S!)
    T1->>Row: UPDATE (хочет повысить S → X, ждёт T2!)
    T2->>Row: UPDATE (хочет повысить S → X, ждёт T1!)
    Note over T1,T2: DEADLOCK (SQL Server Error 1205) — одна из транзакций убита!
```

#### Как это решено в `SqlServerOutboxTransaction.cs` и `SqlServerEventStore.cs`:
```sql
SELECT TOP (@limit) id, aggregate_type, aggregate_id, event_type, payload, ...
FROM dbo.outbox_messages WITH (UPDLOCK, READPAST, ROWLOCK)
WHERE published_at IS NULL AND (next_attempt_at IS NULL OR next_attempt_at <= @now)
ORDER BY id;
```
- **`UPDLOCK`:** сразу берёт `U`-блокировку при чтении. Две транзакции не могут одновременно взять `U` на одну строку → конвертационный deadlock `S → X` невозможен! Также `UPDLOCK` **сознательно обходит версионный снимок RCSI**, синхронизируясь на самой свежей зафиксированной версии строки (критично для `owner_read_model` и `EventStore`).
- **`READPAST`:** аналог PostgreSQL `SKIP LOCKED` — вместо ожидания чужих захваченных строк второй воркер мгновенно перепрыгивает их и берёт следующий батч.
- **`ROWLOCK`:** указывает Lock Manager брать строковую блокировку вместо страничной (`PAGLOCK`). Без `ROWLOCK` при блокировке 8-килобайтной страницы `READPAST` пропустил бы **всю страницу целиком** (десятки чужих сообщений!).

### Аналог в PostgreSQL (`FOR UPDATE SKIP LOCKED` и `FOR UPDATE OF`)
Пример из `KeycloakRevocationJobs.cs`, `KeycloakReactivationJobs.cs`, `KeycloakReconciliationJobs.cs`:
```sql
WITH due AS (
    SELECT operation.id, link.issuer, link.subject
    FROM identity_deactivation_operations AS operation
    LEFT JOIN identity_keycloak_links AS link ON link.user_id = operation.user_id
    WHERE operation.completed_at IS NULL AND operation.keycloak_revoked_at IS NULL
      AND COALESCE(operation.keycloak_next_attempt_at, operation.requested_at) <= @now
    ORDER BY COALESCE(operation.keycloak_next_attempt_at, operation.requested_at), operation.id
    LIMIT 1 FOR UPDATE OF operation SKIP LOCKED
)
UPDATE identity_deactivation_operations AS operation
SET keycloak_lease_id = @lease, keycloak_next_attempt_at = @until, ...
FROM due WHERE operation.id = due.id
RETURNING ...
```
**Почему именно `FOR UPDATE OF operation SKIP LOCKED` (а не просто `FOR UPDATE`)?**
1. В PostgreSQL `FOR UPDATE` на запросе с `LEFT JOIN` **выдаёт ошибку** (`FOR UPDATE cannot be applied to the nullable side of an outer join`)! `OF operation` блокирует только основную таблицу очереди, не трогая `identity_keycloak_links`.
2. Конструкция `WITH due AS (...) UPDATE ... FROM due RETURNING ...` делает захват аренды и возврат задачи за **один network round-trip**!

---

## 3. Оптимистичная vs Пессимистичная блокировка и защита от Deadlock

| Механизм | Как работает | Где в ProductsFlow |
| --- | --- | --- |
| **Пессимистичная блокировка** | Блокируем строку *до* чтения/изменения (`FOR UPDATE`, `UPDLOCK`) | Деактивация (`IdentityDeactivationService`), барьер записи Catalog (`owner_read_model`), резервирование остатков (`Inventory`), очереди воркеров (`SKIP LOCKED`) |
| **Оптимистичная блокировка** | Проверяем `version` при записи; если изменилась → `DbUpdateConcurrencyException` | `users.version` (`IsConcurrencyToken()` в `UserRowConfiguration.cs` — устаревший апдейт роли/пароля не может затереть `pending_deactivation_id`!), `ExpectedVersion` в Event Store `Product` |
| **DB Check Constraints (последний рубеж)** | СУБД физически запрещает невалидное состояние даже при баге в коде | `Inventory`: `CHECK (reserved <= quantity)`, `CHECK (quantity >= 0)`; `Identity`: `ck_users_pending_deactivation`, `ck_users_pending_reactivation`, `ck_identity_deactivation_both_barriers`, `ck_identity_reactivation_order` |

### Предотвращение Deadlock (стабильный порядок захвата)
Если Транзакция 1 блокирует `A → B`, а Транзакция 2 блокирует `B → A`, возникает Deadlock.
**Правило ProductsFlow — строгий глобальный порядок блокировок:**
- В `IdentityDeactivationService`, `IdentityReactivationService`, `IdentityKeycloakLinkService`: две строки `users` всегда блокируются по возрастанию UUID:
  ```csharp
  var actorFirst = actorId.CompareTo(userId) < 0;
  var first = await unit.Users.GetForUpdateAsync(actorFirst ? actorId : userId, ct);
  var second = await unit.Users.GetForUpdateAsync(actorFirst ? userId : actorId, ct);
  ```
- В `Catalog` при записи товара: всегда `1. catalog_tenant_memberships → 2. owner_read_model → 3. product → 4. event stream head`.
- В `Inventory` при резервировании корзины из нескольких товаров: `product_id` сортируются по возрастанию до захвата `FOR UPDATE`.

---

## 4. Savepoints: PostgreSQL vs MS SQL Server

Внутренняя тонкость, с которой проект столкнулся на практике (`PostgresAtomic`, `SqlServer` savepoints):
- **PostgreSQL:** любая SQL-ошибка (например, `23505 unique_violation` при проверке дубликата) переводит **всю транзакцию** в состояние `aborted` (все последующие запросы падают с `25P02`), если заранее не поставлен `SAVEPOINT sp`. После `ROLLBACK TO SAVEPOINT sp` транзакция продолжает работу; `RELEASE SAVEPOINT sp` освобождает ресурсы.
- **MS SQL Server:** команда называется `SAVE TRANSACTION sp_name`, **нет команды `RELEASE SAVEPOINT`**, а имя savepoint ограничено **32 символами** (и не допускает дефисов/пробелов). Поэтому в `Catalog` для SQL Server используются валидные короткие имена savepoint!

---

## 5. Индексы: теория и реальная карта индексов ProductsFlow

### Типы индексов и как они работают
1. **B-Tree (сбалансированное дерево поиска, по умолчанию):**
   - Поддерживает `=`, `<`, `<=`, `>`, `>=`, `BETWEEN`, `ORDER BY`, `LIKE 'abc%'`.
   - **Правило левого префикса (Leftmost Prefix):** составной индекс `(user_id, created_at, id)` (как `ix_user_audit_logs_user_created_at_id`) ускоряет запросы по `(user_id)`, `(user_id, created_at)` и `(user_id, created_at, id)`, но **не** ускоряет поиск только по `created_at`!
   - **Covering Index (`INCLUDE`):** если все нужные `SELECT`-колонки лежат в листьях индекса, СУБД делает **Index-Only Scan** без обращения к основной таблице (Heap Fetch).
2. **Clustered vs Non-Clustered Index:**
   - В **MS SQL Server** Primary Key по умолчанию создаёт **Clustered Index** — строки таблицы физически отсортированы в листьях этого дерева! Поэтому случайный `Guid.NewGuid()` (UUIDv4) в Clustered PK вызывает **Page Splits** и фрагментацию; для кластерных ключей лучше монотонный `BIGINT IDENTITY` или **UUIDv7 (`Guid.CreateVersion7()`)**, а на `Guid`-PK вешать Non-Clustered PK.
   - В **PostgreSQL** таблицы всегда хранятся как неупорядоченный **Heap**, все индексы — вторичные (Non-Clustered).
3. **Partial Index (частичный / фильтруемый индекс с `WHERE`) — главный инструмент для очередей в ProductsFlow!**
   - Индексирует только «живые» ожидающие строки (десятки/сотни вместо миллионов исторических!). Индекс остаётся крошечным, полностью помещается в RAM (shared_buffers) и не замедляет работу после архивации:
     - `ix_outbox_messages_unpublished ON outbox_messages (id) WHERE published_at IS NULL`
     - `ix_identity_keycloak_revocation_due ON identity_deactivation_operations ((COALESCE(keycloak_next_attempt_at, requested_at)), id) WHERE completed_at IS NULL AND keycloak_revoked_at IS NULL` *(комбинация **Functional/Expression Index + Partial Index**!)*
     - `ix_identity_keycloak_reactivation_due ON identity_reactivation_operations ((COALESCE(keycloak_next_attempt_at, requested_at)), id) WHERE completed_at IS NULL AND keycloak_enabled_at IS NULL`
     - `ix_reservations_active_expires_at ON reservations (expires_at) WHERE status = 'active'` (`Inventory`)
     - `ix_cart_lines_locked_order ON cart_lines (locked_by_order_id) WHERE locked_by_order_id IS NOT NULL` (`Order`)
4. **Unique Partial Index (инвариант на уровне СУБД):**
   - `ux_identity_keycloak_reconciliation_pending_user ON identity_keycloak_reconciliations (user_id) WHERE completed_at IS NULL` — позволяет хранить сколько угодно завершённых исторических сверок для пользователя, но физически запрещает создать **две одновременные активные сверки**!

### Zero-Downtime SQL-миграции (как в `Identity` миграциях `002`–`012`)
1. **`CREATE INDEX CONCURRENTLY`** (миграции `003`, `004`, `007`, `009`, `011`, `012`):
   - Обычный `CREATE INDEX` берёт `SHARE`-блокировку, **останавливая все `INSERT`/`UPDATE`/`DELETE`** на таблице на время построения индекса!
   - `CONCURRENTLY` строит индекс в два прохода без блокировки записи.
   - **Обязательное правило:** `CREATE INDEX CONCURRENTLY` нельзя запускать внутри `BEGIN ... COMMIT` и нельзя класть два таких оператора в один SQL-батч (PostgreSQL оборачивает multi-statement батч в неявную транзакцию!). Поэтому в `Identity` каждый `CONCURRENTLY`-индекс вынесен в **отдельный файл миграции**!
2. **`ADD CONSTRAINT ... NOT VALID` + `VALIDATE CONSTRAINT`** (миграции `002`, `006`, `008`):
   - Обычный `ADD CONSTRAINT CHECK (...)` берёт `ACCESS EXCLUSIVE` на всю таблицу, пока сканирует миллионы строк.
   - `NOT VALID` применяет проверку мгновенно для новых строк (миллисекундная блокировка), а последующий `VALIDATE CONSTRAINT` проверяет старые строки под `SHARE UPDATE EXCLUSIVE` (не блокируя чтение и запись!).

---

## 6. Оптимизация EF Core и Npgsql в ProductsFlow

- **`AddPooledDbContextFactory<TDbContext>` (`Catalog`):** переиспользует экземпляры `DbContext` из пула вместо пересоздания метаданных и ChangeTracker на каждый запрос (особенно важно в воркерах и при multi-tenancy со сбросом `tenant_id` при возврате в пул).
- **`AsNoTracking()`:** отключает отслеживание снимков в ChangeTracker на read-only запросах (`GetByIdAsync`, `GetByEmailAsync`), экономя RAM и CPU.
- **`EF.CompileAsyncQuery`:** предварительно компилирует LINQ Expression Tree в готовый делегат один раз за жизнь процесса, убирая overhead трансляции LINQ → SQL на горячем пути.
- **`NpgsqlDataSource` (Singleton):** централизованный пул соединений PostgreSQL + кэш подготовленных запросов (prepared statements), создаётся один раз на приложение (никогда не создавайте `NpgsqlDataSource` на каждый запрос!).

---

## 7. Вопросы для самопроверки и собеседования

1. Что такое аномалия **Write Skew**, на каком уровне изоляции PostgreSQL она возможна, и как от неё защититься без `Serializable`?
2. Объясните пошагово, как возникает Conversion Deadlock (ошибка `1205`) в MS SQL Server, и какую роль играет каждый из трёх хинтов в `WITH (UPDLOCK, READPAST, ROWLOCK)`.
3. Почему в PostgreSQL запрос с `LEFT JOIN ... FOR UPDATE` падает с ошибкой, и как это исправляет `FOR UPDATE OF operation SKIP LOCKED`?
4. Почему в `Identity` миграции `007`, `009`, `011`, `012` содержат строго по одному оператору `CREATE INDEX CONCURRENTLY` без `BEGIN/COMMIT`?
5. Зачем делать `ADD CONSTRAINT ... NOT VALID` с последующим `VALIDATE CONSTRAINT` на продакшн-таблице с 50 млн строк?
6. Чем `Partial Index` (`WHERE published_at IS NULL`) лучше обычного индекса по `(published_at, id)` для таблицы `outbox_messages`?
7. Чем отличается `Clustered Index` в MS SQL Server от таблицы в PostgreSQL, и почему случайный `Guid` плох для Clustered PK?
8. Зачем нужен `SAVEPOINT` в PostgreSQL при перехвате `UniqueViolation (23505)` внутри открытой транзакции?
