# SQL фундамент: `JOIN`, оконные функции, B-Tree индексы, Keyset и уровни изоляции

Конспект уровня **Middle** по SQL и реляционным СУБД (PostgreSQL / MS SQL): типы соединений и группировок, оконные функции (`ROW_NUMBER`, `RANK`, `SUM OVER`), устройство B-Tree индексов (правило левого префикса, покрывающие и частичные индексы), курсорная (Keyset) пагинация против `OFFSET`, ACID и уровни изоляции транзакций.

## 1. Порядок логического выполнения SQL и типы `JOIN`

Порядок, в котором СУБД логически вычисляет запрос (объясняет, почему алиас из `SELECT` нельзя использовать в `WHERE`, но можно в `ORDER BY`):

```text
FROM / JOIN → WHERE → GROUP BY → HAVING → SELECT (и оконные функции) → DISTINCT → ORDER BY → LIMIT/OFFSET
```

- **`INNER JOIN`:** только совпавшие строки с обеих сторон.
- **`LEFT JOIN`:** все строки левой таблицы + совпавшие справа (иначе `NULL`). *Частая ошибка:* фильтр по правой таблице в `WHERE r.status = 'Active'` превращает `LEFT JOIN` обратно в `INNER JOIN` — условие нужно переносить в `ON`.
- **`WHERE` vs `HAVING`:** `WHERE` фильтрует сырые строки *до* группировки, `HAVING` фильтрует уже *агрегированные группы* (`HAVING COUNT(*) > 5`).

## 2. Оконные функции (Window Functions)

В отличие от `GROUP BY`, оконные функции **не схлопывают строки**, а вычисляют агрегат или ранг поверх «окна» (`PARTITION BY ... ORDER BY ...`).

```sql
-- Последний актуальный расчёт по каждой сделке без коррелированного подзапроса
WITH ranked AS (
    SELECT
        deal_id,
        deal_no,
        total_amount,
        created_at,
        ROW_NUMBER() OVER (PARTITION BY deal_id ORDER BY created_at DESC) AS rn
    FROM deal_quotes
)
SELECT deal_id, deal_no, total_amount, created_at
FROM ranked
WHERE rn = 1;
```

- **`ROW_NUMBER()`:** строгая нумерация `1, 2, 3, 4` (даже при равных значениях).
- **`RANK()`:** при равенстве пропускает номера `1, 2, 2, 4`.
- **`DENSE_RANK()`:** при равенстве без пропусков `1, 2, 2, 3`.
- **`LAG()` / `LEAD()`:** доступ к предыдущей / следующей строке окна (например, дельта изменения цены).

## 3. Индексы B-Tree: правило левого префикса, покрывающие и частичные

- **B-Tree** хранит ключи в отсортированном сбалансированном дереве: поиск, диапазон (`BETWEEN`, `>`, `<`) и сортировка (`ORDER BY`) работают за `O(log N)`.
- **Правило левого префикса (Leftmost Prefix):** составной индекс `(branch_id, status, created_at)` ускорит запросы по `(branch_id)`, `(branch_id, status)` и `(branch_id, status, created_at)`, но **не поможет** при поиске только по `(status)` или `(created_at)`.
- **Почему индекс не используется:** обёртка колонки в функцию (`WHERE LOWER(email) = ...` без функционального индекса), ведущий `%` (`LIKE '%abc'`), низкая селективность (например, boolean-флаг, где 90% строк `true` — `Seq Scan` дешевле).
- **Покрывающий индекс (`INCLUDE`):** кладёт дополнительные колонки в листовые страницы B-Tree → `Index-Only Scan` (PostgreSQL) / устранение `Key Lookup` (MS SQL).
- **Частичный индекс (`WHERE status = 'Active'`):** индексирует только горячее подмножество строк (например, активные брони VIN) — крошечный размер и высокая скорость записи.

## 4. Keyset (Cursor) Pagination vs `OFFSET`

- **`OFFSET 100000 LIMIT 20`:** база вынуждена прочитать, отсортировать и **выбросить** 100 000 строк (`O(N)`). Кроме того, при вставке новых записей во время листания страницы «плывут» — пользователь видит дубли или пропуски.
- **Keyset (курсорная) пагинация (`O(log N)` на любой странице):** опирается на составной индекс `(created_at DESC, id DESC)` с тайбрейкером `id`:

```sql
SELECT id, deal_no, status, created_at
FROM deals
WHERE (created_at, id) < (@cursorCreatedAt, @cursorId)
ORDER BY created_at DESC, id DESC
LIMIT 20;
```

Компромисс: стабильные 2–5 мс даже на миллионной строке и нет дублей, но нельзя прыгнуть напрямую на «страницу №42».

## 5. ACID и уровни изоляции транзакций

| Уровень изоляции | Dirty Read | Non-Repeatable Read | Phantom Read | Write Skew | Поведение в PostgreSQL |
| --- | --- | --- | --- | --- | --- |
| `Read Uncommitted` | Возможен (по стандарту) | Возможен | Возможен | Возможен | В PostgreSQL работает как `Read Committed` (грязного чтения нет). |
| **`Read Committed`** *(дефолт PG/MSSQL)* | Нет | Возможен | Возможен | Возможен | Снимок на каждый отдельный SQL-оператор (в MS SQL по умолчанию через S-блокировки, с RCSI — через версии). |
| **`Repeatable Read`** | Нет | Нет | В PG нет (Snapshot Isolation) | **Возможен!** | Снимок на всю транзакцию; при конфликте записи одной строки — ошибка `40001`. |
| **`Serializable`** | Нет | Нет | Нет | **Нет** | В PG — SSI (Serializable Snapshot Isolation); может откатывать транзакцию (`40001`), нужен retry в приложении. |

- **Аномалия Write Skew:** две транзакции под `Repeatable Read` читают один снимок (например, «у дежурных сейчас 2 врача на смене»), и каждая снимает с дежурства *свою* строку. Конфликта по одной строке нет — обе коммитятся, но глобальный инвариант («минимум 1 дежурный») сломан. Лечится `Serializable`, `SELECT ... FOR UPDATE` или уникальным ограничением БД.

## 6. Как это выглядит в БД (пример строк)

Таблица `deals` (PostgreSQL — под индекс `CREATE INDEX ix_deals_cursor ON deals (created_at DESC, id DESC)` для Keyset-пагинации):

| id | deal_no | branch_id | status | total_amount | created_at |
| --- | --- | --- | --- | --- | --- |
| `7c1a…99` | LS-2026-0415 | `MSK-01` | `Active` | `11 200 000` | `2026-12-02 10:30:00Z` |
| `7c1a…98` | LS-2026-0414 | `MSK-01` | `Active` | `4 800 000` | `2026-12-02 10:30:00Z` |
| `7c1a…97` | LS-2026-0413 | `SPB-02` | `Draft` | `6 200 000` | `2026-12-02 10:22:11Z` |

Обрати внимание на первые две строки с одинаковым `created_at`: без тайбрейкера `id` в курсоре `(created_at, id)` вторая строка могла бы потеряться на границе страницы.

## 7. Код в проекте ProductsFlow

- [`backend/libs/ProductsFlow.Kernel.Platform/Pagination/Cursor.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Kernel.Platform/Pagination/Cursor.cs) — реализация курсорной пагинации в платформенной библиотеке.
- [`backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Pagination/CatalogCursorCodec.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Pagination/CatalogCursorCodec.cs) — кодирование и валидация курсора каталога.
- [`backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Infrastructure/Repositories/PostgresProductRepository.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Infrastructure/Repositories/PostgresProductRepository.cs) — реальные запросы с фильтрацией и пагинацией в PostgreSQL.
- [`backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.Infrastructure/Repositories/PostgresInventoryRepository.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.Infrastructure/Repositories/PostgresInventoryRepository.cs) — транзакционные операции и блокировки в PostgreSQL.

## 8. Развёрнутый рассказ для интервью (~5 минут)

> **1. Как читаем и проектируем SQL (~1 мин).**
> «Когда на собеседовании или в проде заходит речь про SQL, я отталкиваюсь от логического порядка выполнения запроса: `FROM/JOIN → WHERE → GROUP BY → HAVING → SELECT/Window → ORDER BY → LIMIT`. Из этого сразу вытекают базовые правила: условие по правой таблице `LEFT JOIN` нельзя писать в `WHERE`, иначе джойн молча станет внутренним; а сложные задачи вроде «взять последний статус каждой сделки» мы решаем оконными функциями (`ROW_NUMBER() OVER (PARTITION BY deal_id ORDER BY created_at DESC)`) вместо медленных коррелированных подзапросов».
>
> **2. Индексы B-Tree и `EXPLAIN ANALYZE` (~1.5 мин).**
> «В основе реляционной производительности лежит B-Tree индекс и чтение реального плана выполнения (`EXPLAIN (ANALYZE, BUFFERS)` в PostgreSQL или Actual Execution Plan в MS SQL). Составной индекс работает строго по правилу левого префикса: для `(branch_id, status, created_at)` равенства ставим слева, а диапазон или сортировку — справа. Если обернуть колонку в функцию или поставить ведущий `%` в `LIKE`, индекс отвалится в `Seq Scan`. Чтобы избавиться от лишних чтений самой таблицы (`Heap Fetch` / `Key Lookup`), добавляем покрывающие колонки через `INCLUDE`, а для редких критичных состояний вроде активных броней делаем частичный индекс `WHERE status = 'Active'` — он в разы меньше и дешевле при записи».
>
> **3. Пагинация на больших таблицах (~1 мин).**
> «На больших списках договоров или каталога классический `OFFSET` деградирует линейно: чтобы отдать 10 000-ю страницу, база читает и выбрасывает сотни тысяч строк, а при параллельных вставках записи начинают дублироваться или пропадать. Поэтому в ProductsFlow и на доске договоров мы используем **Keyset (курсорную) пагинацию** по составному индексу `(created_at DESC, id DESC)` с условием `(created_at, id) < (@ts, @id)`. Вторая колонка `id` обязательна как уникальный тайбрейкер на случай совпадающих таймстампов. Время ответа держится на уровне 2–5 мс на любой глубине ценой невозможности прыгнуть на произвольный номер страницы».
>
> **4. Транзакции и уровни изоляции (~1.5 мин).**
> «На уровне транзакций важно понимать реальную разницу между `Read Committed`, `Repeatable Read` и `Serializable` в конкретной СУБД. В PostgreSQL на `Read Committed` (дефолт) каждый отдельный `SELECT` видит свежий снимок коммитов благодаря MVCC — читатели не блокируют писателей, но два `SELECT` внутри одной транзакции могут увидеть разные данные. `Repeatable Read` фиксирует снимок на всю транзакцию и спасает от неповторяемого чтения, но всё ещё подвержен аномалии **Write Skew**, когда две транзакции меняют разные строки, нарушая общий инвариант. Закрыть такие инварианты можно либо `Serializable` (с обязательным retry на код `40001`), либо условным `UPDATE ... WHERE version = @v`, либо частичным уникальным индексом, либо явным `SELECT ... FOR UPDATE` в едином порядке ID, чтобы исключить дедлоки».

## 9. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| MVCC и `Read Committed` | «Откуда в PostgreSQL берётся bloat и чем `VACUUM` отличается от `VACUUM FULL`?» | `UPDATE`/`DELETE` оставляют dead tuples; `VACUUM` обновляет FSM/VM и делает Freeze без блокировки чтения/записи; `VACUUM FULL` берёт `AccessExclusiveLock` и запрещён под нагрузкой. Подробнее → `databases-postgresql-vacuum-sharding-mssql.md`. |
| `SELECT ... FOR UPDATE` | «Как избежать дедлоков при блокировке нескольких строк и как сделать очередь на таблице?» | Блокировать строки строго в детерминированном порядке `ORDER BY id`, а для воркеров очередей (Outbox) использовать `FOR UPDATE SKIP LOCKED`. Подробнее → `outbox-inbox-idempotency-brokers.md`. |
| Индексы `INCLUDE` | «Когда добавление индекса делает системе хуже?» | Каждый лишний индекс ускоряет `SELECT`, но замедляет `INSERT`/`UPDATE`/`DELETE`, мешает HOT-обновлениям в PostgreSQL, увеличивает WAL и занимает память в `shared_buffers`. |
| `Serializable` (`40001`) | «Чем `Read Committed` в MS SQL по умолчанию отличается от PostgreSQL?» | В MS SQL классический `Read Committed` берёт Shared-блокировки и блокирует читателей на время записи; чтобы получить версионное чтение как в PG, включают **RCSI**. Подробнее → `saga-checkout-optimistic-concurrency.md`. |
| Keyset-пагинация | «А как в ProductsFlow устроен курсор на уровне кода?» | См. `Cursor.cs` и `CatalogCursorCodec.cs`: курсор кодируется в непрозрачный Base64URL-токен с валидацией формата, чтобы клиент не зависел от структуры БД. |
