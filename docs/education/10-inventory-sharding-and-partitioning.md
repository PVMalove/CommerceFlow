# Партиционирование и шардирование Inventory

В PostgreSQL восемь хеш-партиций хранят авторитетные остатки Inventory на одном primary. Лабораторная PostgreSQL-проекция распределяет те же остатки между двумя независимыми серверами и даёт единый SQL-вход через `postgres_fdw`. В лабораторной MongoDB документы остатков и резервов распределены по двум шардам. Inventory API и ReadModelWorker подключаются к `mongos` обычной строкой подключения.

| Механизм | Где лежат данные | Кто направляет запрос | Что показывает стенд |
| --- | --- | --- | --- |
| PostgreSQL `PARTITION BY HASH (product_id)` | В восьми дочерних таблицах одного primary | PostgreSQL находит партицию по SKU | `EXPLAIN` для конкретного SKU показывает одну дочернюю таблицу |
| PostgreSQL-шарды проекции | В двух отдельных экземплярах PostgreSQL | Две публикации распределяют изменения. Родительская таблица с внешними партициями выбирает сервер при чтении | Каждый сервер хранит свой диапазон SKU. `EXPLAIN (VERBOSE)` показывает удалённый SQL |
| MongoDB `{ _id: "hashed" }` | В чанках двух шардов | `mongos` читает карту размещения и направляет запрос | На каждом шарде хранятся документы, поиск по ID обращается к одному шарду |
| Репликация | Копии данных одного replica set | Драйвер или маршрутизатор выбирает узел по политике чтения | В лаборатории по одному узлу на replica set. Для проверки реального failover нужны дополнительные члены и отдельный прогон |

## PostgreSQL и блокировка горячего SKU

SQL-запросы приложения обращаются к родительской таблице `inventory`. PostgreSQL маршрутизирует вставки по хешу `product_id`. При фильтре по одному SKU оптимизатор исключает остальные партиции. Его решение называется partition pruning. Первичный ключ включает ключ партиционирования, поэтому `PRIMARY KEY (product_id)` сохраняет уникальность. Складские ограничения `0 <= reserved <= quantity` наследуются дочерними таблицами. [Партиционирование PostgreSQL 18](https://www.postgresql.org/docs/18/ddl-partitioning.html)

При повторной инициализации SKU вставка использует `ON CONFLICT (product_id) DO NOTHING`. PostgreSQL определяет конфликт по ключу. Приложение может выполнять одну и ту же операцию при любой дочерней партиции.

Резервирование по одному SKU по-прежнему берёт блокировку той же строки. Партиции распределяют разные SKU по дочерним таблицам. Для одного горячего SKU проверяй время ожидания блокировки и длину транзакции. При сравнении планов фиксируй размер данных, доли SKU и настройки. На малом наборе отсечение партиций демонстрирует маршрутизацию, а ускорение подтверждается отдельным измерением.

[Штатный Inventory Migrator](../../backend/services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.Migrator/Inject.cs) применяет [миграцию 002](../../backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.Infrastructure/Migrations/002_partition_inventory.sql). При обновлении она блокирует старую таблицу, переносит её строки и переключает имя в одной транзакции. Повторный запуск видит уже партиционированную таблицу. Для существующей базы перед выкладкой проверь время блокировки, место под одновременное хранение старой и новой таблиц, WAL, владельца и разрешения на копии базы. Планируй окно миграции для большой таблицы. Ошибка до коммита откатывает переключение. Для отката после коммита требуется обратная миграция с сохранением новых записей или проверенное восстановление.

## PostgreSQL и шардирование проекции

Источник публикует изменения `public.inventory` двумя потоками. Нижний шард получает UUID меньше `80000000-0000-0000-0000-000000000000`, верхний — остальные. Подписки сначала копируют подходящие строки, затем применяют зафиксированные INSERT, UPDATE и DELETE. Параметр `publish_via_partition_root` задаёт фильтры и идентичность родительской таблицы, хотя исходные строки физически находятся в восьми хеш-партициях. На каждом шарде локальный CHECK проверяет его диапазон. [Фильтры строк и начальная синхронизация PostgreSQL](https://www.postgresql.org/docs/18/logical-replication-row-filter.html)

SQL-вход — `inventory_shards.stock`. На координаторе это таблица, партиционированная по диапазонам. Дочерние внешние таблицы ссылаются на два разных сервера. При запросе по одному `product_id` PostgreSQL исключает ненужную внешнюю партицию. Запрос без фильтра по ключу может читать оба сервера. `postgres_fdw` переносит поддерживаемые предикаты на удалённый сервер. [Внешние таблицы-партиции](https://www.postgresql.org/docs/18/sql-createforeigntable.html) · [postgres_fdw](https://www.postgresql.org/docs/18/postgres-fdw.html)

Такой контур распределяет хранение и чтение проекции. Записи резервов и проверка доступности выполняются на авторитетном primary. Два потока репликации могут применять изменения с разной задержкой, поэтому общий запрос не гарантирует одновременную видимость одной транзакции на обоих шардах. У практикума два диапазона UUID. В рабочей системе их подбирают по объёму и частоте обращений к SKU, а перенос диапазона проверяют вместе с маршрутизацией. Состояние подписок видно в `pg_stat_subscription` на шардах. На источнике полезно отслеживать, сколько WAL удерживают replication slots при отставании. Обновления схемы применяются отдельно на подписчиках. [Ограничения логической репликации](https://www.postgresql.org/docs/18/logical-replication-restrictions.html)

## MongoDB и ключ шарда

`inventory_stock_views._id` — ID товара. `inventory_reservation_views._id` — ID заказа. Обе операции чтения используют равенство по полному ключу. Поэтому выбран хешированный `_id`: он распределяет множество разных идентификаторов по чанкам, а `mongos` может направить точечный запрос на один шард. Запрос по наличию или по статусу без ключа шарда может обращаться к нескольким шардам. Все запросы к одному популярному документу продолжают идти на его шард. [Hashed Sharding в MongoDB 8.0](https://www.mongodb.com/docs/v8.0/core/hashed-sharding/)

В production выбор ключа и число шардов проверяют по рабочему набору, распределению чтений и записей, задержке проекции и стоимости переноса чанков. Резервирование остаётся транзакцией PostgreSQL. MongoDB содержит асинхронное представление, поэтому размещение документов по шардам сохраняет границу складской транзакции. [Спецификация Inventory](../architecture/inventory-highload-spec.md)

## Практика

Из корня репозитория выполнить команды. Стенд публикует порты только на loopback и использует тестовые учётные данные. MongoDB доступна через `127.0.0.1:57017`, PostgreSQL через `127.0.0.1:55432`.

```bash
cd backend
lab=services/Inventory/sharding-lab/compose.yaml
docker compose -p inventory-sharding-practice -f "$lab" up -d postgres mongo-sharding
docker compose -p inventory-sharding-practice -f "$lab" wait mongo-sharding

InventoryPostgres__ConnectionString='Host=127.0.0.1;Port=55432;Database=inventory_lab;Username=inventory_lab;Password=inventory_lab' \
InventoryMongo__ConnectionString='mongodb://127.0.0.1:57017' \
dotnet run --project services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.Migrator -- --migrate --bootstrap-readmodel
```

Открыть `psql` на стенде.

```bash
docker compose -p inventory-sharding-practice -f "$lab" exec postgres \
  psql -U inventory_lab -d inventory_lab
```

```sql
SELECT relid FROM pg_partition_tree('inventory') WHERE isleaf ORDER BY relid::text;
INSERT INTO inventory (product_id, quantity, reserved)
VALUES ('be5933df-9f4e-4f66-8f77-dc7a74b75f46', 12, 7)
ON CONFLICT (product_id) DO NOTHING;
SELECT tableoid::regclass, quantity, reserved FROM inventory
WHERE product_id = 'be5933df-9f4e-4f66-8f77-dc7a74b75f46';
EXPLAIN (COSTS OFF) SELECT * FROM inventory
WHERE product_id = 'be5933df-9f4e-4f66-8f77-dc7a74b75f46';
```

Ожидаются восемь дочерних таблиц, одна строка с `quantity = 12` и `reserved = 7`, одна партиция в плане. Для сравнения выполни `EXPLAIN (COSTS OFF) SELECT * FROM inventory WHERE reserved > 0;` и проверь, сколько партиций участвует в плане.

### Два физических PostgreSQL-шарда

После запуска штатного мигратора выполни из `backend`. Первая команда создаёт публикации, подписки и единый SQL-вход. Вторая проверяет, что две тестовые строки оказались на разных серверах, а изменение и удаление дошли до нужного шарда.

```bash
docker compose -p inventory-sharding-practice -f "$lab" run --rm postgres-sharding
docker compose -p inventory-sharding-practice -f "$lab" run --rm postgres-sharding   /lab/verify-postgres-shards.sh
```

В выводе точечного запроса ожидается `Foreign Scan` только по `stock_low` с удалённым SQL. Сравни его с запросом без ключа и проверь физическое размещение на втором сервере.

```bash
docker compose -p inventory-sharding-practice -f "$lab" exec postgres   psql -U inventory_lab -d inventory_lab -c 'EXPLAIN (VERBOSE, COSTS OFF) SELECT * FROM inventory_shards.stock'
docker compose -p inventory-sharding-practice -f "$lab" exec postgres-shard-high   psql -U inventory_lab -d inventory_lab -c 'TABLE public.inventory'
```

### Два шарда MongoDB

Затем в терминале запусти проверку MongoDB. Она добавляет локальные фикстуры и проверяет фактическое размещение через `$collStats` и план точечного чтения.

```bash
docker compose -p inventory-sharding-practice -f "$lab" exec -T mongo-router \
  mongosh --quiet --file /dev/stdin < services/Inventory/sharding-lab/verify-shards.js
```

Для каждой коллекции ожидаются ненулевые счётчики на обоих шардах и `SINGLE_SHARD`. Сравни это с планом поиска запасов по `available` из `mongosh`.

```javascript
db.getSiblingDB("productsflow_inventory_read")
  .inventory_stock_views.find({ available: { $gt: 0 } }).explain("queryPlanner")
```

В конце можно остановить стенд с сохранением контейнеров и данных.

```bash
docker compose -p inventory-sharding-practice -f "$lab" --profile postgres-sharding stop
```
