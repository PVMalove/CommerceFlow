# SQL фундамент: `JOIN`, оконные функции, B-Tree индексы, Keyset и уровни изоляции

Конспект уровня **Middle** по SQL и реляционным СУБД (PostgreSQL и MS SQL). Разбираем порядок выполнения запроса, типы соединений и группировок, оконные функции (`ROW_NUMBER`, `RANK`, `SUM OVER`), устройство B-Tree индексов (правило левого префикса, покрывающие и частичные индексы), курсорную (Keyset) пагинацию против `OFFSET`, свойства ACID и уровни изоляции транзакций.

## 1. Порядок логического выполнения SQL и типы `JOIN`

СУБД логически вычисляет SQL-запрос в строгом порядке. Этот порядок объясняет, почему алиас из `SELECT` нельзя указать в `WHERE`, но можно использовать в `ORDER BY`:

```text
FROM / JOIN → WHERE → GROUP BY → HAVING → SELECT (и оконные функции) → DISTINCT → ORDER BY → LIMIT/OFFSET
```

- `INNER JOIN` возвращает только строки, которые совпали с обеих сторон.
- `LEFT JOIN` возвращает все строки левой таблицы и совпавшие строки справа (при отсутствии совпадения справа подставляется `NULL`). Если написать фильтр по правой таблице в `WHERE r.status = 'Active'`, СУБД отбросит строки с `NULL` и молча превратит `LEFT JOIN` в `INNER JOIN`. Условие для правой таблицы нужно переносить в блок `ON`.
- `WHERE` фильтрует исходные строки до группировки. `HAVING` отсеивает уже собранные группы после агрегации (например, `HAVING COUNT(*) > 5`).

## 2. Оконные функции (Window Functions)

В отличие от `GROUP BY`, оконные функции оставляют исходные строки в результате и считают агрегат или ранг поверх заданного окна (`PARTITION BY ... ORDER BY ...`).

```sql
-- Получаем последний актуальный расчёт по каждой сделке без коррелированного подзапроса.
WITH ranked AS (
    SELECT
        deal_id,
        deal_no,
        total_amount,
        created_at,
        -- Разбиваем строки на независимые окна по deal_id и сортируем от свежих к старым:
        -- самая последняя котировка каждой сделки получает номер rn = 1.
        ROW_NUMBER() OVER (PARTITION BY deal_id ORDER BY created_at DESC) AS rn
    FROM deal_quotes
)
-- Оставляем только по одной самой свежей строке из каждого окна.
SELECT deal_id, deal_no, total_amount, created_at
FROM ranked
WHERE rn = 1;
```

- `ROW_NUMBER()` выдаёт строгую нумерацию `1, 2, 3, 4` даже при равных значениях в сортировке.
- `RANK()` при равенстве выдаёт одинаковый ранг и пропускает следующие номера (`1, 2, 2, 4`).
- `DENSE_RANK()` при равенстве выдаёт одинаковый ранг без пропусков (`1, 2, 2, 3`).
- `LAG()` и `LEAD()` читают предыдущую или следующую строку внутри окна (например, чтобы посчитать дельту изменения цены).

## 3. Индексы B-Tree: правило левого префикса, покрывающие и частичные

- Индекс B-Tree хранит ключи в отсортированном сбалансированном дереве. Поиск по точному значению, диапазоны (`BETWEEN`, `>`, `<`) и сортировка (`ORDER BY`) работают за `O(log N)`.
- Правило левого префикса (Leftmost Prefix) задаёт порядок колонок в составном индексе. Индекс `(branch_id, status, created_at)` ускоряет запросы по `(branch_id)`, по `(branch_id, status)` и по всем трём колонкам. Он бесполезен, если фильтровать только по `(status)` или только по `(created_at)`.
- Планировщик отказывается от индекса в трёх частых случаях: колонка обёрнута в функцию (`WHERE LOWER(email) = ...` без функционального индекса), шаблон начинается с ведущего `%` (`LIKE '%abc'`), либо селективность слишком низкая (например, boolean-флаг, где 90% строк равны `true`, и `Seq Scan` обходится дешевле).
- Покрывающий индекс (`INCLUDE`) кладёт дополнительные колонки прямо в листовые страницы B-Tree. PostgreSQL выполняет `Index-Only Scan`, а MS SQL избавляется от лишнего `Key Lookup` в основную таблицу.
- Частичный индекс (`WHERE status = 'Active'`) хранит только горячее подмножество строк (например, активные брони VIN). Такой индекс занимает минимум места и почти не замедляет запись.

```sql
-- Составной покрывающий индекс: равенства (branch_id, status) стоят слева,
-- сортировка (created_at DESC) справа, а сумма вынесена в INCLUDE для Index-Only Scan.
CREATE INDEX ix_deals_branch_status_created
ON deals (branch_id, status, created_at DESC)
INCLUDE (deal_no, total_amount);

-- Частичный индекс: индексируем только активные брони VIN.
-- Завершённые и отменённые записи не раздувают дерево и не замедляют вставку.
CREATE INDEX ix_asset_reservations_active_vin
ON asset_reservations (vin)
WHERE status = 'Active';
```

## 4. Keyset (Cursor) Pagination против `OFFSET`

При запросе `OFFSET 100000 LIMIT 20` СУБД читает, сортирует и выбрасывает первые 100 000 строк (`O(N)`). Если во время листания в таблицу вставляют новые записи, границы страниц смещаются. Пользователь видит дубли или пропущенные строки.

Keyset-пагинация (курсорная пагинация) работает за `O(log N)` на любой глубине. Она опирается на составной индекс `(created_at DESC, id DESC)`, где `id` выступает уникальным тайбрейкером:

```sql
-- Индекс под курсорную пагинацию: порядок колонок и направление DESC
-- точно совпадают с ORDER BY и условием кортежного сравнения.
CREATE INDEX ix_deals_cursor
ON deals (created_at DESC, id DESC);

SELECT id, deal_no, status, created_at
FROM deals
-- Сравниваем кортеж (created_at, id) с курсором последней показанной строки.
-- Тайбрейкер id гарантирует стабильный порядок даже при одинаковом created_at.
WHERE (created_at, id) < (@cursorCreatedAt, @cursorId)
ORDER BY created_at DESC, id DESC
LIMIT 20;
```

Компромисс очевиден: запрос стабильно укладывается в 2-5 мс даже на миллионной строке и исключает дубли, но пользователь не может прыгнуть напрямую на «страницу №42».

> **Главная ошибка:** строить курсор только по `created_at` без уникального тайбрейкера `id` или оставлять `OFFSET` на больших списках. Без `id` строки с одинаковым временем создания теряются на границе страниц. При `OFFSET` база на глубоких страницах сканирует сотни тысяч строк и роняет p99 всего API.

## 5. ACID и уровни изоляции транзакций

| Уровень изоляции | Dirty Read | Non-Repeatable Read | Phantom Read | Write Skew | Поведение в PostgreSQL |
| --- | --- | --- | --- | --- | --- |
| `Read Uncommitted` | Возможен (по стандарту) | Возможен | Возможен | Возможен | PostgreSQL исполняет его как `Read Committed` (грязного чтения нет). |
| `Read Committed` *(дефолт PG/MSSQL)* | Нет | Возможен | Возможен | Возможен | Снимок берётся на каждый отдельный SQL-оператор. В MS SQL по умолчанию работают S-блокировки, а при включённом RCSI включаются версии строк. |
| `Repeatable Read` | Нет | Нет | В PG нет (Snapshot Isolation) | **Возможен** | Снимок фиксируется на всю транзакцию. При конфликте записи одной строки PostgreSQL возвращает ошибку `40001`. |
| `Serializable` | Нет | Нет | Нет | Нет | PostgreSQL использует SSI (Serializable Snapshot Isolation). При конфликте транзакция откатывается с кодом `40001`, поэтому в приложении нужен retry. |

Аномалия **Write Skew** возникает под `Repeatable Read`, когда две транзакции читают один и тот же снимок (например, на смене сейчас два дежурных врача). Каждая транзакция снимает с дежурства свою строку. Конфликта по одной строке нет, поэтому обе транзакции успешно коммитятся, но общий инвариант («минимум один дежурный») оказывается сломан. Эту аномалию закрывают уровень `Serializable`, явная блокировка `SELECT ... FOR UPDATE` или уникальное ограничение БД.

## 6. Как это выглядит в БД (пример строк)

Таблица `deals` в PostgreSQL под индекс `CREATE INDEX ix_deals_cursor ON deals (created_at DESC, id DESC)` для Keyset-пагинации:

| id | deal_no | branch_id | status | total_amount | created_at |
| --- | --- | --- | --- | --- | --- |
| `7c1a…99` | LS-2026-0415 | `MSK-01` | `Active` | `11 200 000` | `2026-12-02 10:30:00Z` |
| `7c1a…98` | LS-2026-0414 | `MSK-01` | `Active` | `4 800 000` | `2026-12-02 10:30:00Z` |
| `7c1a…97` | LS-2026-0413 | `SPB-02` | `Draft` | `6 200 000` | `2026-12-02 10:22:11Z` |

Первые две строки имеют одинаковый `created_at`. Без тайбрейкера `id` в курсоре `(created_at, id)` вторая строка могла бы пропасть на границе страницы.

## 7. Код в проекте ProductsFlow

- [`backend/libs/ProductsFlow.Kernel.Platform/Pagination/Cursor.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Kernel.Platform/Pagination/Cursor.cs): реализация курсорной пагинации в платформенной библиотеке.
- [`backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Pagination/CatalogCursorCodec.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Pagination/CatalogCursorCodec.cs): кодирование и валидация курсора каталога.
- [`backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Infrastructure/Repositories/PostgresProductRepository.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Infrastructure/Repositories/PostgresProductRepository.cs): запросы с фильтрацией и пагинацией в PostgreSQL.
- [`backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.Infrastructure/Repositories/PostgresInventoryRepository.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.Infrastructure/Repositories/PostgresInventoryRepository.cs): транзакционные операции и блокировки в PostgreSQL.

## 8. Развёрнутый рассказ для интервью (~5 минут)

> **1. Как читаем и проектируем SQL (~1 мин).**
> «Когда в проде или на собеседовании речь заходит про SQL, я отталкиваюсь от логического порядка выполнения запроса: сначала `FROM` и `JOIN`, затем `WHERE`, `GROUP BY`, `HAVING`, после этого `SELECT` с оконными функциями, `ORDER BY` и `LIMIT`. Отсюда сразу следуют два правила. Условие по правой таблице `LEFT JOIN` нельзя писать в `WHERE`, иначе СУБД молча превратит соединение во внутреннее. А задачи вроде «взять последний статус каждой сделки» я решаю оконными функциями (`ROW_NUMBER() OVER (PARTITION BY deal_id ORDER BY created_at DESC)`) вместо медленных коррелированных подзапросов».
>
> **2. Индексы B-Tree и `EXPLAIN ANALYZE` (~1.5 мин).**
> «Производительность реляционной БД опирается на B-Tree индексы и чтение реального плана выполнения: `EXPLAIN (ANALYZE, BUFFERS)` в PostgreSQL или Actual Execution Plan в MS SQL. Составной индекс работает строго по правилу левого префикса. Для `(branch_id, status, created_at)` я ставлю равенства слева, а диапазон или сортировку справа. Если обернуть колонку в функцию или поставить ведущий `%` в `LIKE`, планировщик откажется от индекса и уйдёт в `Seq Scan`. Чтобы убрать лишние походы в основную таблицу (`Heap Fetch` или `Key Lookup`), я добавляю покрывающие колонки через `INCLUDE`. Для редких критичных состояний вроде активных броней завожу частичный индекс `WHERE status = 'Active'`, потому что он в разы меньше и дешевле при записи».
>
> **3. Пагинация на больших таблицах (~1 мин).**
> «На больших списках договоров или каталога классический `OFFSET` деградирует линейно. Чтобы отдать 10 000-ю страницу, база читает и выбрасывает сотни тысяч строк, а параллельные вставки рождают дубли и пропуски. В ProductsFlow и на доске договоров мы используем Keyset (курсорную) пагинацию по составному индексу `(created_at DESC, id DESC)` с условием `(created_at, id) < (@ts, @id)`. Вторая колонка `id` обязательна как уникальный тайбрейкер на случай совпадающих таймстампов. Ответ держится в пределах 2-5 мс на любой глубине, а плата за это одна: нельзя прыгнуть на произвольный номер страницы».
>
> **4. Транзакции и уровни изоляции (~1.5 мин).**
> «На уровне транзакций я различаю реальное поведение `Read Committed`, `Repeatable Read` и `Serializable` в конкретной СУБД. В PostgreSQL на `Read Committed` (дефолт) каждый отдельный `SELECT` видит свежий снимок коммитов благодаря MVCC. Читатели не блокируют писателей, но два `SELECT` внутри одной транзакции могут прочитать разные данные. `Repeatable Read` фиксирует снимок на всю транзакцию и защищает от неповторяемого чтения, но оставляет аномалию **Write Skew**, когда две транзакции меняют разные строки и ломают общий инвариант. Закрыть такие инварианты можно четырьмя способами: уровнем `Serializable` (с обязательным retry на код `40001`), условным `UPDATE ... WHERE version = @v`, частичным уникальным индексом или явным `SELECT ... FOR UPDATE` в едином порядке ID, который исключает дедлоки».

## 9. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| MVCC и `Read Committed` | «Откуда в PostgreSQL берётся bloat и чем `VACUUM` отличается от `VACUUM FULL`?» | `UPDATE` и `DELETE` оставляют dead tuples. Обычный `VACUUM` обновляет FSM и VM и выполняет Freeze без блокировки чтения и записи. `VACUUM FULL` берёт `AccessExclusiveLock` и запрещён под нагрузкой. Подробнее см. `databases-postgresql-vacuum-sharding-mssql.md`. |
| `SELECT ... FOR UPDATE` | «Как избежать дедлоков при блокировке нескольких строк и как сделать очередь на таблице?» | Блокировать строки строго в детерминированном порядке `ORDER BY id`. Для воркеров очередей (Outbox) использовать `FOR UPDATE SKIP LOCKED`. Подробнее см. `outbox-inbox-idempotency-brokers.md`. |
| Индексы `INCLUDE` | «Когда добавление индекса делает системе хуже?» | Каждый лишний индекс ускоряет `SELECT`, но замедляет `INSERT`, `UPDATE` и `DELETE`, мешает HOT-обновлениям в PostgreSQL, увеличивает объём WAL и занимает память в `shared_buffers`. |
| `Serializable` (`40001`) | «Чем `Read Committed` в MS SQL по умолчанию отличается от PostgreSQL?» | В MS SQL классический `Read Committed` ставит Shared-блокировки и блокирует читателей на время записи. Чтобы получить версионное чтение как в PostgreSQL, включают **RCSI**. Подробнее см. `saga-checkout-optimistic-concurrency.md`. |
| Keyset-пагинация | «А как в ProductsFlow устроен курсор на уровне кода?» | См. `Cursor.cs` и `CatalogCursorCodec.cs`: сервис кодирует курсор в непрозрачный Base64URL-токен с валидацией формата, чтобы клиент не зависел от структуры БД. |
