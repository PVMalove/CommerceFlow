# System Design кейс: Витрина каталога на 10 000 RPS (CQRS, OpenSearch, S3 и кэш)

Подробный разбор классического кейса **System Design** уровня Senior/Staff: как спроектировать высоконагруженную витрину каталога и поиска (10 000 RPS на чтение, 100 RPS на запись, p99 < 80 мс) с многоуровневым кэшированием, CQRS-проекциями, поиском OpenSearch (BM25 + Zero-Downtime Alias Swap), хранением медиа в S3/MinIO и надёжной инвалидацией.

## 1. Требования и прикидка мощности (Back-of-the-Envelope)

| Параметр | Значение / расчёт | Архитектурный вывод |
| --- | --- | --- |
| Read RPS (поиск + карточки + листинг) | `10 000 RPS` (пики до `25 000 RPS`) | Write-БД столько не выдержит без кэша и Read-Model; нужен слой CDN/HTTP-кэш + Redis + OpenSearch. |
| Write RPS (изменение цен, остатков, карточек) | `100 RPS` (пик при импорте прайсов `1 000 RPS`) | Асинхронная переиндексация через Outbox → Kafka → Batch Consumer (по 500 документов в OpenSearch `_bulk`). |
| Объём каталога | `2 000 000` SKU × ~4 КБ метаданных ≈ **8 ГБ** | Индекс OpenSearch легко помещается в RAM Page Cache на 3 дата-нодах; горячие 5% SKU (100k × 4 КБ ≈ 400 МБ) целиком живут в Redis. |
| Медиафайлы (фото/PDF) | `2M SKU × 5 фото × 200 КБ` ≈ **2 ТБ** | Никаких BLOB в PostgreSQL! Только **S3 / MinIO + CDN** + **Presigned URLs** (загрузка напрямую из браузера в S3, минуя RAM бэкенда). |
| Целевой SLO | p99 < 80 мс (карточка), p99 < 150 мс (поиск), Availability 99.95% | Строгая деградация: падение Redis → Fail-Open + Single-Flight; падение OpenSearch → fallback на PostgreSQL по категории. |

## 2. Архитектура потоков записи и чтения (CQRS)

```
[Admin / ERP] --(Write)--> [Catalog API] --(TX)--> [MS SQL / PG + Outbox]
                                                         |
                                            [Outbox Worker -> Kafka]
                                              /                  \
                                             v                    v
                             [OpenSearch Indexer (_bulk)]   [Redis Cache Invalidator]
                                             |                    |
[Users 10k RPS] --> [CDN / BFF] --> [L1 Memory -> L2 Redis (Single-Flight)] --> [OpenSearch / Read DB]
```

- **Разделение правды (Source of Truth):** канонические цены, версии и история изменений живут в реляционной БД (MS SQL Event Store / PostgreSQL). OpenSearch и Redis — **производные проекции**, которые можно в любой момент полностью пересобрать из источника правды.
- **Проверка цены на Checkout:** витрина допускает eventual consistency ~0.5–2 сек, но на этапе оформления заказа `Order API` всегда делает синхронный батч-запрос `GetCheckoutQuotesBatch` в `Catalog API` по gRPC, чтобы взять актуальную цену и зафиксировать её в заказе.

## 3. Поиск (OpenSearch) и Zero-Downtime переиндексация

- **Почему не `ILIKE '%тягач%'` в PostgreSQL:** `LIKE '%...'` ломает B-Tree индекс (Full Table Scan), а встроенный полнотекстовый поиск PostgreSQL плохо масштабируется на фасетные фильтры (бренды, диапазоны цен, характеристики, опечатки, синонимы и ранжирование BM25).
- **Zero-Downtime Alias Swap:** в OpenSearch нельзя поменять тип поля или анализатор существующего индекса на месте. Приложение всегда читает и пишет через **алиас** `catalog_read`. При смене маппинга создаём новый индекс `catalog_v2`, прогоняем полную переиндексацию (плюс двойную запись/догонку из Kafka), проверяем число документов и атомарно переключаем алиас `catalog_v1 → catalog_v2` за миллисекунду без даунтайма.

## 4. Кэш-шторм, горячие ключи и инвалидация

- **Cache Stampede (Thundering Herd):** если протух ключ популярной категории на 5 000 RPS, все 5 000 запросов ринутся в OpenSearch/БД.
  - **Защита 1 — Single-Flight (`SearchSingleFlightCoordinator` (координатор Single-Flight — склеивает сотни параллельных cache miss по одному ключу в единственный «полёт» к OpenSearch)):** в рамках пода схлопывает одинаковые промахи в 1 запрос.
  - **Защита 2 — Jitter TTL + Soft Expiration (`stale-while-revalidate`):** добавляем случайный разброс ±15% к TTL, чтобы ключи не протухали пачкой, и обновляем горячий ключ в фоне, отдавая чуть устаревшее значение.
- **Инвалидация при смене цены/профиля:**
  - Для L2 (Redis) — событийная инвалидация из Kafka (или `DEL` + версия в ключе `cat:v42:sku:123`).
  - Для L1 (in-memory кэш на каждом поде) — лёгкий бродкаст через **Redis Pub/Sub** или **PostgreSQL `LISTEN/NOTIFY`** (как в `PostgresIdentityProfileInvalidationListener.cs`) + страховочный короткий TTL (30–60 с).
- **Работа с большими файлами в S3/MinIO:** загрузка через `Presigned PUT URL` напрямую в MinIO/S3 (или потоковый `MultipartReader` без буферизации всего файла в `MemoryStream`/LOH), а скачивание — через CDN с `Cache-Control: public, max-age=31536000, immutable` по контент-хешу имени файла.

## 5. Как это выглядит в БД (пример строк)

Таблица `catalog_read_projections` (PostgreSQL / проекция рядом с OpenSearch — хранит `source_version`, чтобы защититься от out-of-order событий из Kafka):

| product_id | sku | category_slug | price_minor | currency | in_stock | source_version | updated_at |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `p-903` | `TRK-401` | `trucks` | `945000000` | `RUB` | `true` | `18` | `2026-04-02 10:14:02Z` |
| `p-902` | `TRK-398` | `trailers` | `410000000` | `RUB` | `true` | `7` | `2026-04-02 10:14:15Z` |
| `p-901` | `EXV-112` | `excavators` | `1180000000` | `RUB` | `false` | `24` | `2026-04-02 10:14:40Z` |

## 6. Код в проекте ProductsFlow

- [`backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Search/SearchSingleFlightCoordinator.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Search/SearchSingleFlightCoordinator.cs) — Single-Flight защита поиска от Cache Stampede при одновременных одинаковых запросах.
- [`backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/RedisBffPublicCache.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/RedisBffPublicCache.cs) — публичный L2-кэш витрины в Redis с деградацией Fail-Open.
- [`backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Products/Queries/GetCheckoutQuotesBatchQueryHandler.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Products/Queries/GetCheckoutQuotesBatchQueryHandler.cs) — батч-получение авторитетных цен у владельца каталога на этапе checkout.
- [`backend/services/Identity/src/Infrastructure/ProductsFlow.Identity.Infrastructure/Profile/PostgresIdentityProfileInvalidationListener.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Identity/src/Infrastructure/ProductsFlow.Identity.Infrastructure/Profile/PostgresIdentityProfileInvalidationListener.cs) — паттерн мгновенной событийной инвалидации локального кэша через `LISTEN/NOTIFY`.

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. Цифры, профиль нагрузки и разделение путей (~1 мин).**
> «Когда проектируем витрину каталога на 10 000 RPS чтения и 100 RPS записи, первый вывод следует из соотношения 100:1 — мы обязаны отвязать чтение от транзакционной базы через CQRS. Каноническая модель, цены и аудит живут в реляционной БД (в ProductsFlow это Event Store / SQL-таблица), а наружу трафик обслуживают специализированные слои чтения: CDN для статики и медиа в S3/MinIO, L1/L2 кэш в Storefront BFF (`RedisBffPublicCache.cs`) и поисковый движок OpenSearch для полнотекстового поиска и фасетных фильтров».
>
> **2. Как данные надёжно попадают в поиск без Dual-Write (~1 мин).**
> «При изменении товара или прайса сервис Catalog в одной локальной транзакции сохраняет изменения и пишет событие в `Outbox`. Воркер отправляет событие в Kafka с ключом `product_id` (чтобы сохранить порядок изменений по одному товару), а индексатор пачками по 500 документов отправляет обновления в OpenSearch через `_bulk`, проверяя монотонный `source_version` против out-of-order. При необходимости поменять схему или анализаторы поиска мы не ломаем прод: создаём новый индекс, переиндексируем его и делаем атомарный Alias Swap за миллисекунду».
>
> **3. Защита от Cache Stampede и работа с горячими ключами (~1 мин).**
> «Главная опасность витрины с кэшем — эффект thundering herd, когда протухает популярная страница каталога и тысячи запросов одновременно бьют в OpenSearch или БД. Мы закрываем это тремя слоями: на уровне пода работает Single-Flight (`SearchSingleFlightCoordinator.cs`), схлопывающий одинаковые промахи в один запрос; TTL задаётся со случайным джиттером ±15%, чтобы не было волн протухания; а на уровне HTTP-ответов BFF выставляет `Cache-Control` с `stale-while-revalidate`. Если сам Redis временно недоступен — кэш деградирует в режиме Fail-Open, прикрытый Bulkhead-лимитом на нижележащие сервисы».
>
> **4. Инвалидация кэша и честные цены на Checkout (~1 мин).**
> «Событийная инвалидация по Kafka обновляет или сбрасывает ключи в Redis, а локальные L1-кэши на подах можно точечно сбрасывать через Pub/Sub или `LISTEN/NOTIFY` с коротким страховочным TTL. При этом мы честно принимаем, что витрина eventual consistent с лагом около секунды — но как только клиент нажимает «Оформить заказ», Order Service всегда делает синхронный батч-запрос `GetCheckoutQuotesBatch` напрямую к владельцу каталога, чтобы перепроверить авторитетную цену и доступность».
>
> **5. Медиафайлы и пагинация (~1 мин).**
> «Картинки и PDF-документы никогда не кладём в SQL-базу и не буферизуем целиком в памяти ASP.NET Core (чтобы не плодить LOH-массивы): загрузка идёт по Presigned URL напрямую в MinIO/S3 (или потоково), а раздача — через CDN. А листинг каталога вместо деградирующего `OFFSET` работает на Keyset/Cursor пагинации (`CatalogCursorCodec.cs`), обеспечивая стабильный p99 независимо от глубины прокрутки».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `OpenSearch` пагинация | «Как в OpenSearch сделать глубокую пагинацию на 500-ю страницу, если `from + size > 10 000`?» | Использовать **`search_after`** с Point-in-Time (PIT) — аналог Keyset Pagination, не копящий гигантскую очередь сортировки на координаторе. |
| `Cache Penetration` | «Что если бот шлёт 10 000 RPS по несуществующим `product_id`, пробивая кэш насквозь в БД?» | **Negative Caching** (кэшируем маркер `NOT_FOUND` на 30–60 с) + **Bloom Filter** перед БД + Rate Limiting по IP/ASN на периметре. |
| `Hot Key` в Redis | «Что делать, если один ключ (главная страница распродажи) получает 50 000 RPS и кладёт один шард Redis?» | Поднимаем этот ключ в **L1 in-memory кэш** на каждом поде (TTL 5–10 с) или CDN, либо реплицируем ключ с суффиксами (`hot:1..10`) по разным шардам Redis. |
| `Dual Write` при Alias Swap | «Как не потерять обновления товаров, которые случились *во время* 20-минутной переиндексации в `catalog_v2`?» | Вариант 1: запустить второй Consumer Group Kafka на `catalog_v2` с offset-а до начала снапшота; Вариант 2: после прогона снапшота догнать дельту по `updated_at >= snapshot_start_ts` (с проверкой `source_version`). |
| `Presigned URL` | «Как защититься от загрузки вредоносных или гигантских 10 ГБ файлов через Presigned URL?» | Ограничиваем `content-length-range` и `Content-Type` прямо в политике подписи S3, даём короткий TTL ссылки (2–5 мин) и после события загрузки S3 прогоняем асинхронную проверку MIME/антивируса/ресайз. |
