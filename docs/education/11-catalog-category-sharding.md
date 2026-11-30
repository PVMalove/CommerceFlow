# Шардирование и партиционирование Catalog по категориям

Практикум размещает PostgreSQL-карточки Catalog на двух отдельных экземплярах PostgreSQL. Внутри каждого сервера таблица `catalog_product_cards` использует `PARTITION BY LIST (category)`. На сервере-координаторе единый SQL-вход `catalog_category_shards.catalog_product_cards` направляет категорийные запросы через `postgres_fdw`.

| Сервер | Категории | Локальные партиции |
| --- | --- | --- |
| `postgres-featured` | `books`, `electronics` | `catalog_cards_books`, `catalog_cards_electronics` |
| `postgres-other` | Все остальные категории | `catalog_cards_clothing` и `catalog_cards_other` по умолчанию |

Это категории стенда. Для приложения `category` остаётся строковым полем карточки. При запросе `WHERE category = 'books'` координатор может сразу исключить второй сервер. Внутри первого PostgreSQL исключает партицию `electronics`. Запрос без категории может читать оба сервера. Популярная категория получает нагрузку на назначенный ей шард. [Партиционирование PostgreSQL 18](https://www.postgresql.org/docs/18/ddl-partitioning.html) · [postgres_fdw](https://www.postgresql.org/docs/18/postgres-fdw.html)

## Запись и смена категории

Авторитетная витрина `public.catalog_product_cards` принимает изменения от действующего проектора Catalog. Её первичный ключ `product_id` нужен для текущих `ON CONFLICT`, дедупликации и точечных обращений. На подписчиках используется `PRIMARY KEY (category, product_id)`, поскольку первичный ключ партиционированной таблицы должен включать её ключ партиционирования. [SQL проектора Catalog](../../backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.ReadModel.Postgres/Schema/CatalogReadModelSql.cs) · [Ограничения партиционирования](https://www.postgresql.org/docs/18/ddl-partitioning.html#DDL-PARTITIONING-DECLARATIVE-LIMITATIONS)

Публикации фильтруют строки по категории. `REPLICA IDENTITY FULL` передаёт старое значение категории для UPDATE и DELETE. Изменение `electronics → books` перемещает строку между партициями одного подписчика. Изменение `books → clothing` становится DELETE для первого подписчика и INSERT для второго. Две подписки догоняют источник независимо, поэтому проверка результата выполняется после синхронизации. В течение переноса общее чтение может временно увидеть обе версии или ни одной. [Фильтры строк и преобразование UPDATE](https://www.postgresql.org/docs/18/logical-replication-row-filter.html)

Стенд проверяет PostgreSQL-проекцию. SQL Server остаётся хранилищем команд Catalog, а штатный API использует авторитетную витрину. Для выпуска чтения с шардов потребуются согласованный бюджет актуальности, tenant-фильтр, соединение с таблицей владельцев и проверка сортировки, пагинации и поведения при недоступном шарде. [Спецификация Catalog](../architecture/catalog-highload-spec.md)

## Практика

Из корня репозитория запусти три отдельных экземпляра PostgreSQL и примени штатные EF-миграции витрины. UUID в проверке зарезервированы для локального стенда. Только порт источника публикуется на loopback.

```bash
cd backend
lab=services/Catalog/sharding-lab/compose.yaml

docker compose -p catalog-category-practice -f "$lab" up -d --wait \
  postgres postgres-featured postgres-other

CatalogReadModelPostgres__ConnectionString='Host=127.0.0.1;Port=55433;Database=catalog_lab;Username=catalog_lab;Password=catalog_lab' \
  dotnet run --project services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.Migrator -- --migrate-read-model

docker compose -p catalog-category-practice -f "$lab" run --rm category-sharding
docker compose -p catalog-category-practice -f "$lab" run --rm category-sharding \
  /lab/verify-category-shards.sh
```

Проверка вставляет карточку в `electronics`, переносит её сначала в `books`, затем в `clothing` и проверяет удаление. Для поиска по `clothing` ожидается один `Foreign Scan` на втором шарде. Чтобы увидеть обе ступени маршрутизации, сравни планы на координаторе и на экземпляре шарда.

```bash
docker compose -p catalog-category-practice -f "$lab" exec postgres \
  psql -U catalog_lab -d catalog_lab -c "EXPLAIN (VERBOSE, COSTS OFF)
    SELECT product_id FROM catalog_category_shards.catalog_product_cards WHERE category = 'books'"

docker compose -p catalog-category-practice -f "$lab" exec postgres-featured \
  psql -U catalog_lab -d catalog_lab -c "EXPLAIN (COSTS OFF)
    SELECT product_id FROM public.catalog_product_cards WHERE category = 'books'"
```

Первый план показывает `cards_featured` и SQL, отправленный на сервер. Второй показывает `catalog_cards_books`. Удали фильтр из первого запроса и сравни число внешних сканирований.

После эксперимента можно остановить стенд с сохранением томов.

```bash
docker compose -p catalog-category-practice -f "$lab" stop
```
