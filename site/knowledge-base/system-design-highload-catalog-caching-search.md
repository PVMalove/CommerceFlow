# System Design кейс: Витрина каталога на 10 000 RPS (CQRS, OpenSearch, S3 и кэш)

Разбор классического кейса **System Design** уровня Senior и Staff: проектирование высоконагруженной витрины каталога и поиска (10 000 RPS на чтение, 100 RPS на запись, p99 < 80 мс). Архитектура объединяет многоуровневое кэширование, CQRS-проекции, поиск на OpenSearch (BM25 и Zero-Downtime Alias Swap), хранение медиа в S3/MinIO и событийную инвалидацию.

## 1. Требования и прикидка мощности (Back-of-the-Envelope)

| Параметр | Значение / расчёт | Архитектурный вывод |
| --- | --- | --- |
| Read RPS (поиск, карточки, листинг) | `10 000 RPS` (пики до `25 000 RPS`) | Write-БД такую нагрузку без кэша и Read-Model не выдержит. Нужен слой CDN/HTTP-кэша, Redis и OpenSearch. |
| Write RPS (изменение цен, остатков, карточек) | `100 RPS` (пик при импорте прайсов `1 000 RPS`) | Переиндексация идёт асинхронно из Outbox через Kafka в Batch Consumer пачками по 500 документов в OpenSearch `_bulk`. |
| Объём каталога | `2 000 000` SKU × ~4 КБ метаданных ≈ **8 ГБ** | Индекс OpenSearch помещается в RAM Page Cache на трёх дата-нодах. Горячие 5% SKU (100k × 4 КБ ≈ 400 МБ) целиком живут в Redis. |
| Медиафайлы (фото и PDF) | `2M SKU × 5 фото × 200 КБ` ≈ **2 ТБ** | Никаких BLOB в PostgreSQL. Медиа хранятся в **S3 / MinIO + CDN**, а загрузка идёт через **Presigned URLs** напрямую из браузера, минуя RAM бэкенда. |
| Целевой SLO | p99 < 80 мс (карточка), p99 < 150 мс (поиск), Availability 99.95% | Чёткая деградация: при падении Redis включается Fail-Open с Single-Flight, при падении OpenSearch работает fallback на PostgreSQL по категории. |

## 2. Архитектура потоков записи и чтения (CQRS)

```text
[Admin / ERP] --(Write)--> [Catalog API] --(TX)--> [MS SQL / PG + Outbox]
                                                         |
                                            [Outbox Worker -> Kafka]
                                              /                  \
                                             v                    v
                             [OpenSearch Indexer (_bulk)]   [Redis Cache Invalidator]
                                             |                    |
[Users 10k RPS] --> [CDN / BFF] --> [L1 Memory -> L2 Redis (Single-Flight)] --> [OpenSearch / Read DB]
```

Канонические цены, версии и история изменений хранятся в реляционной БД (MS SQL Event Store или PostgreSQL). OpenSearch и Redis служат **производными проекциями**, которые можно в любой момент полностью пересобрать из источника правды.

Витрина допускает eventual consistency с лагом 0.5-2 секунды. На этапе оформления заказа `Order API` всегда выполняет синхронный батч-запрос `GetCheckoutQuotesBatch` в `Catalog API` по gRPC, чтобы получить актуальную цену и зафиксировать её в заказе.

## 3. Поиск (OpenSearch) и Zero-Downtime переиндексация

Запрос `ILIKE '%тягач%'` в PostgreSQL ломает B-Tree индекс и запускает Full Table Scan. Встроенный полнотекстовый поиск PostgreSQL плохо масштабируется на фасетные фильтры по брендам, диапазонам цен и характеристикам, а также уступает по опечаткам, синонимам и ранжированию BM25.

В OpenSearch нельзя поменять тип поля или анализатор существующего индекса на месте. Приложение всегда читает и пишет через **алиас** `catalog_read`. При смене маппинга команда создаёт индекс `catalog_v2`, прогоняет переиндексацию (с догоном дельты из Kafka), сверяет число документов и атомарно переключает алиас с `catalog_v1` на `catalog_v2` за миллисекунду без даунтайма.

```jsonc
// Атомарное переключение алиаса OpenSearch за один API-вызов (POST /_aliases):
// клиенты читают 'catalog_read' и не видят момента смены индекса.
{
  "actions": [
    // Снимаем алиас со старой схемы маппинга.
    { "remove": { "index": "catalog_v1", "alias": "catalog_read" } },
    // Одновременно вешаем тот же алиас на новый полностью прогретый индекс.
    { "add":    { "index": "catalog_v2", "alias": "catalog_read" } }
  ]
}
```

## 4. Кэш-шторм, горячие ключи и инвалидация

> **Главная ошибка:** выставить одинаковый TTL на карточки без Single-Flight и доверять цене из кэша на Checkout. В момент истечения популярного ключа тысячи запросов одновременно добьют OpenSearch и БД (Cache Stampede), а устаревший на секунду кэш приведёт к оформлению заказа по старой цене.

- **Cache Stampede (Thundering Herd).** Если протухает ключ популярной категории на 5 000 RPS, все 5 000 запросов ринутся в OpenSearch или БД.
  - Первый рубеж защиты: **Single-Flight** (`SearchSingleFlightCoordinator`, координатор Single-Flight: склеивает сотни параллельных cache miss по одному ключу в единственный «полёт» к OpenSearch) внутри каждого пода схлопывает одинаковые промахи в один запрос.
  - Второй рубеж защиты: **Jitter TTL и Soft Expiration (`stale-while-revalidate`)**. Случайный разброс ±15% к TTL убирает синхронные волны протухания, а горячий ключ обновляется в фоне, пока клиентам отдаётся слегка устаревшее значение.
- **Инвалидация при смене цены или профиля.** Для L2 (Redis) работает событийная инвалидация из Kafka (`DEL` или версия в ключе `cat:v42:sku:123`). Для L1 (in-memory кэш на каждом поде) используют лёгкий бродкаст через **Redis Pub/Sub** или **PostgreSQL `LISTEN/NOTIFY`** (как в `PostgresIdentityProfileInvalidationListener.cs`) вместе со страховочным коротким TTL на 30-60 секунд.
- **Большие файлы в S3/MinIO.** Загрузка идёт через `Presigned PUT URL` напрямую в MinIO/S3 (или потоково через `MultipartReader` без буферизации всего файла в `MemoryStream` и LOH). Скачивание отдаёт CDN с заголовком `Cache-Control: public, max-age=31536000, immutable` по контент-хешу имени файла.

## 5. Как это выглядит в БД (пример строк)

Таблица `catalog_read_projections` (PostgreSQL, проекция рядом с OpenSearch: хранит `source_version` для защиты от out-of-order событий из Kafka):

```sql
-- Идемпотентный upsert проекции каталога при обработке события из Kafka.
-- Условие WHERE защищает от перезаписи свежей цены старым запоздавшим сообщением.
INSERT INTO catalog_read_projections (
    product_id, sku, category_slug, price_minor, currency, in_stock, source_version, updated_at
)
VALUES (
    @productId, @sku, @categorySlug, @priceMinor, @currency, @inStock, @sourceVersion, NOW()
)
ON CONFLICT (product_id) DO UPDATE
SET
    sku            = EXCLUDED.sku,
    category_slug  = EXCLUDED.category_slug,
    price_minor    = EXCLUDED.price_minor,
    currency       = EXCLUDED.currency,
    in_stock       = EXCLUDED.in_stock,
    source_version = EXCLUDED.source_version,
    updated_at     = EXCLUDED.updated_at
-- Применяем обновление строго при росте монотонной версии источника правды.
WHERE catalog_read_projections.source_version < EXCLUDED.source_version;
```

| product_id | sku | category_slug | price_minor | currency | in_stock | source_version | updated_at |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `p-903` | `TRK-401` | `trucks` | `945000000` | `RUB` | `true` | `18` | `2026-04-02 10:14:02Z` |
| `p-902` | `TRK-398` | `trailers` | `410000000` | `RUB` | `true` | `7` | `2026-04-02 10:14:15Z` |
| `p-901` | `EXV-112` | `excavators` | `1180000000` | `RUB` | `false` | `24` | `2026-04-02 10:14:40Z` |

## 6. Код в проекте ProductsFlow

- [`backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Search/SearchSingleFlightCoordinator.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Search/SearchSingleFlightCoordinator.cs): Single-Flight защита поиска от Cache Stampede при одновременных одинаковых запросах.
- [`backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/RedisBffPublicCache.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/RedisBffPublicCache.cs): публичный L2-кэш витрины в Redis с деградацией Fail-Open.
- [`backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Products/Queries/GetCheckoutQuotesBatchQueryHandler.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Products/Queries/GetCheckoutQuotesBatchQueryHandler.cs): батч-получение авторитетных цен у владельца каталога на этапе checkout.
- [`backend/services/Identity/src/Infrastructure/ProductsFlow.Identity.Infrastructure/Profile/PostgresIdentityProfileInvalidationListener.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Identity/src/Infrastructure/ProductsFlow.Identity.Infrastructure/Profile/PostgresIdentityProfileInvalidationListener.cs): паттерн мгновенной событийной инвалидации локального кэша через `LISTEN/NOTIFY`.

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. Цифры, профиль нагрузки и разделение путей (~1 мин).**
> «При проектировании витрины каталога на 10 000 RPS чтения и 100 RPS записи соотношение 100:1 сразу диктует CQRS. Мы отвязываем чтение от транзакционной базы. Каноническая модель, цены и аудит живут в реляционной БД (в ProductsFlow это Event Store и SQL-таблицы). Внешний трафик обслуживают специализированные слои чтения: CDN для статики и медиа из S3/MinIO, L1/L2 кэш в Storefront BFF (`RedisBffPublicCache.cs`) и поисковый движок OpenSearch для полнотекстового поиска и фасетных фильтров».
>
> **2. Как данные надёжно попадают в поиск без Dual-Write (~1 мин).**
> «Когда меняется товар или прайс, сервис Catalog в одной локальной транзакции сохраняет изменения и пишет событие в `Outbox`. Воркер отправляет событие в Kafka с ключом `product_id`, чтобы сохранить порядок изменений по одному товару. Индексатор собирает пачки по 500 документов и отправляет обновления в OpenSearch через `_bulk`, проверяя монотонный `source_version` против out-of-order. Когда требуется сменить схему или анализаторы поиска, мы создаём новый индекс, переиндексируем его и делаем атомарный Alias Swap за миллисекунду без простоя».
>
> **3. Защита от Cache Stampede и работа с горячими ключами (~1 мин).**
> «Главная опасность кэшированной витрины в эффекте thundering herd: протухает популярная страница каталога, и тысячи запросов одновременно бьют в OpenSearch или БД. Мы ставим три слоя защиты. Внутри пода работает Single-Flight (`SearchSingleFlightCoordinator.cs`), который схлопывает одинаковые промахи в один запрос. К TTL добавляем случайный джиттер ±15%, чтобы убрать волны протухания. На уровне HTTP-ответов BFF выставляет `Cache-Control` с `stale-while-revalidate`. При недоступности Redis кэш переходит в Fail-Open, а нижележащие сервисы прикрывает Bulkhead-лимит».
>
> **4. Инвалидация кэша и честные цены на Checkout (~1 мин).**
> «Событийная инвалидация по Kafka обновляет или сбрасывает ключи в Redis, а локальные L1-кэши на подах сбрасываются через Pub/Sub или `LISTEN/NOTIFY` со страховочным коротким TTL. Мы сознательно принимаем eventual consistency витрины с лагом около секунды. Когда клиент нажимает «Оформить заказ», Order Service всегда делает синхронный батч-запрос `GetCheckoutQuotesBatch` напрямую к владельцу каталога и фиксирует авторитетную цену и доступность».
>
> **5. Медиафайлы и пагинация (~1 мин).**
> «Картинки и PDF-документы мы никогда не кладём в SQL-базу и не буферизуем целиком в памяти ASP.NET Core, чтобы не создавать LOH-массивы. Загрузка идёт по Presigned URL напрямую в MinIO/S3 или потоково, а раздача работает через CDN. Листинг каталога использует Keyset/Cursor пагинацию (`CatalogCursorCodec.cs`) вместо деградирующего `OFFSET`, поэтому p99 остаётся стабильным на любой глубине прокрутки».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `OpenSearch` пагинация | «Как в OpenSearch сделать глубокую пагинацию на 500-ю страницу, если `from + size > 10 000`?» | Использовать **`search_after`** с Point-in-Time (PIT). Это аналог Keyset Pagination, который не копит огромную очередь сортировки на координаторе. |
| `Cache Penetration` | «Что если бот шлёт 10 000 RPS по несуществующим `product_id`, пробивая кэш насквозь в БД?» | Применяем **Negative Caching** (кэшируем маркер `NOT_FOUND` на 30-60 с), ставим **Bloom Filter** перед БД и режем всплески Rate Limiting по IP/ASN на периметре. |
| `Hot Key` в Redis | «Что делать, если один ключ (главная страница распродажи) получает 50 000 RPS и кладёт один шард Redis?» | Поднимаем горячий ключ в **L1 in-memory кэш** на каждом поде (TTL 5-10 с) или CDN, либо реплицируем ключ с суффиксами (`hot:1..10`) по разным шардам Redis. |
| `Dual Write` при Alias Swap | «Как не потерять обновления товаров, которые случились *во время* 20-минутной переиндексации в `catalog_v2`?» | Вариант 1: запустить второй Consumer Group Kafka на `catalog_v2` с offset до старта снапшота. Вариант 2: после прогона снапшота догнать дельту по `updated_at >= snapshot_start_ts` с проверкой `source_version`. |
| `Presigned URL` | «Как защититься от загрузки вредоносных или гигантских 10 ГБ файлов через Presigned URL?» | Ограничиваем `content-length-range` и `Content-Type` прямо в политике подписи S3, выдаём короткий TTL ссылки (2-5 мин), а после события загрузки в S3 прогоняем асинхронную проверку MIME, антивирус и ресайз. |
