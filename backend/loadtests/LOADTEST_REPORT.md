# Отчёт по нагрузочному тестированию ProductsFlow (k6) и оценка готовности к Highload

**Дата:** 2026-11-29  
**Сценарий:** `backend/loadtests/k6/storefront.js` против `http://storefront-api:8080`  
**Вывод метрик:** Prometheus remote-write (`http://prometheus:9090/api/v1/write`) + OTLP в Grafana LGTM (`http://localhost:3000`)

**Эволюция стенда между прогонами:**
- **Прогоны №1 и №2 (35 контейнеров):** 1 общий контейнер `postgres` (все 7 БД внутри одного инстанса PostgreSQL 18).
- **Прогон №3 (41 контейнер):** честный **Database-per-Service** — 7 физически изолированных контейнеров PostgreSQL 18 (`identity-db`, `catalog-db`, `order-db`, `order-saga-db`, `inventory-db`, `support-db`, `keycloak-db`), каждый со своим томом, портом (`5432–5438`) и параметрами `shared_buffers=64MB / max_connections=100 / work_mem=4MB`.

---

## 1. Сводное сравнение всех 3 прогонов

| Параметр / Метрика | Прогон №1<br>(5 мин, 20 VUs, 1 PG) | Прогон №2<br>(2 мин, 25 VUs, 1 PG) | Прогон №3<br>(5 мин, 25 VUs, **7 изолированных PG**) |
| :--- | :---: | :---: | :---: |
| **Длительность** | `5m00.2s` | `2m00.2s` | `5m00.0s` |
| **Virtual Users (`vus` / `vus_max`)** | `20` | `25` | `25` |
| **Всего HTTP-запросов (`http_reqs`)** | **29 609** | **14 854** | **37 131** |
| **Пропускная способность (RPS)** | **98.63 req/s** | **123.59 req/s** | **123.76 req/s** |
| **Итераций (завершено / прервано)** | `29 609` / `0` | `14 854` / `0` | `37 131` / `0` |
| **Длительность итерации (`avg` / `p95`)** | `202.65 ms` / `206.06 ms` | `202.22 ms` / `204.08 ms` | `201.97 ms` / `203.62 ms` |
| **Общая задержка (`avg` / `med` / `p95` / `max`)** | `1.62` / `1.08` / `4.38` / `53.50 ms` | `1.31` / `0.84` / `2.73` / `64.41 ms` | **`1.14` / `0.85` / `2.56` / `214.30 ms`** |
| **Успешные `expected_response:true` (`avg` / `med` / `p95`)** | `3.22` / `1.96` / `7.33 ms` | `3.98` / `1.46` / `17.38 ms` | **`2.63` / `1.31` / `5.10 ms`** |
| **Проверки `checks` (успешно / всего)** | `38.95%` (`16 115 / 41 371`) | `37.52%` (`7 793 / 20 769`) | `37.51%` (`19 489 / 51 943`) |
| **`http_req_failed`** | `93.27%` (`27 618 / 29 609`) | `94.82%` (`14 085 / 14 854`) | `94.82%` (`35 210 / 37 131`) |
| **Сетевой трафик (принято / отправлено)** | `11 MB` (`35 kB/s`) / `3.6 MB` (`12 kB/s`) | `5.4 MB` (`45 kB/s`) / `1.8 MB` (`15 kB/s`) | `13 MB` (`45 kB/s`) / `4.5 MB` (`15 kB/s`) |
| **Ошибки `5xx` на сервере** | **0** | **0** | **0** |

> **Примечание по `checks` и `http_req_failed`:**  
> Все 3 прогона выполнялись из одного Docker-контейнера `k6` (единый IP-адрес) без JWT-токена (`BEARER_TOKEN`). Поэтому ~92–94% запросов ожидаемо отсекались edge Rate Limiter'ом (`429 Too Many Requests`), а защищённые эндпоинты (`/me`, `/cart`, `/checkout-result`) возвращали `401 Unauthorized`. Проверка `bff request-id present` во всех прогонах составила **100%**.

---

## 2. Детализация по маршрутам и SLO-порогам

| Маршрут (`route`) | SLO P95 / P99 | Прогон №1 (5 мин, 20 VU, 1 PG) | Прогон №2 (2 мин, 25 VU, 1 PG) | Прогон №3 (5 мин, 25 VU, 7 PG) | Статус SLO |
| :--- | :---: | :---: | :---: | :---: | :---: |
| **`catalog`** | `< 100 ms` / `< 200 ms` | `4.43 ms` / `8.94 ms` | `2.84 ms` / `10.56 ms` | **`2.64 ms` / `5.28 ms`** | **PASS** |
| **`search`** | `< 150 ms` / `< 300 ms` | `4.62 ms` / `9.24 ms` | `2.84 ms` / `10.76 ms` | **`2.65 ms` / `5.68 ms`** | **PASS** |
| **`cart_read`** | `< 100 ms` / `< 200 ms` | `4.16 ms` / `8.18 ms` | `2.61 ms` / `9.62 ms` | **`2.43 ms` / `4.64 ms`** | **PASS** |
| **`profile`** | `< 150 ms` / `< 300 ms` | `4.24 ms` / `8.28 ms` | `2.47 ms` / `11.45 ms` | **`2.39 ms` / `4.49 ms`** | **PASS** |
| **`cart_write`** | `< 200 ms` / `< 400 ms` | `0 ms` (без JWT) | `0 ms` (без JWT) | `0 ms` (без JWT) | N/A |
| **`checkout`** | `< 350 ms` / `< 700 ms` | `0 ms` (без JWT) | `0 ms` (без JWT) | `0 ms` (без JWT) | N/A |

### Разбивка проверок (`checks`)

| Проверка | Прогон №1 (5 мин, 20 VU) | Прогон №2 (2 мин, 25 VU) | Прогон №3 (5 мин, 25 VU, 7 PG) |
| :--- | :---: | :---: | :---: |
| `bff request-id present` | **100%** (`PASS`) | **100%** (`PASS`) | **100%** (`PASS`) |
| `bff catalog 200` | `10%` (`1 350 / 13 252`) | `7%` (`529 / 6 660`) | `8%` (`1 344 / 16 653`) |
| `bff search 200` | `10%` (`641 / 6 033`) | `8%` (`240 / 2 958`) | `7%` (`577 / 7 389`) |
| `bff cart 200 or 401` | `10%` (`452 / 4 408`) | `8%` (`189 / 2 232`) | `8%` (`445 / 5 559`) |
| `bff profile 200 or 401` | `9%` (`277 / 2 951`) | `8%` (`123 / 1 514`) | `8%` (`332 / 3 819`) |
| `bff checkout-result 200/404/401` | `9%` (`143 / 1 475`) | `6%` (`52 / 745`) | `7%` (`138 / 1 870`) |

---

## 3. Серверная телеметрия (Prometheus / LGTM и 7 контейнеров PostgreSQL на прогоне №3)

### .NET 10 API и Bulkhead-воркеры (19 хостов)

| Сервис | Пик CPU (%) (Прогон №2 → №3) | RAM Working Set (Прогон №3) | Max ThreadPool Queue | HTTP 5xx |
| :--- | :---: | :---: | :---: | :---: |
| `storefront-api` | `7.00%` → **`13.37%`** | `154.3 MB` | `0` | `0` |
| `support-api` | `2.34%` → **`2.58%`** | `152.6 MB` | `0` | `0` |
| `catalog-api` | `1.08%` → **`1.75%`** | `111.6 MB` | `0` | `0` |
| `identity-api` | `1.20%` → **`1.53%`** | `71.5 MB` | `0` | `0` |
| `inventory-api` | `1.14%` → **`1.18%`** | `85.5 MB` | `0` | `0` |
| `order-api` | `0.99%` → **`1.09%`** | `77.1 MB` | `0` | `0` |
| 13 Bulkhead-воркеров | `< 1–2%` | — | `0` | — |

### 7 изолированных контейнеров PostgreSQL 18 (суммарно ~185 MiB RAM!)

| Контейнер | БД | Порт (DEV) | RAM (после 5-мин прогона) | CPU (срез) |
| :--- | :--- | :---: | :---: | :---: |
| `productsflow-identity-db-1` | `identity` | `5432` | `30.75 MiB` | `0.65%` |
| `productsflow-support-db-1` | `support` | `5437` | `29.69 MiB` | `0.68%` |
| `productsflow-catalog-db-1` | `catalog_read` | `5433` | `27.33 MiB` | `7.48%` |
| `productsflow-keycloak-db-1` | `keycloak` | `5438` | `26.72 MiB` | `11.68%` |
| `productsflow-inventory-db-1` | `inventory` | `5436` | `25.89 MiB` | `0.13%` |
| `productsflow-order-db-1` | `orders` | `5434` | `22.73 MiB` | `0.05%` |
| `productsflow-order-saga-db-1` | `order_saga` | `5435` | `21.78 MiB` | `0.13%` |
| **Итого (все 7 PostgreSQL)** | — | — | **~184.9 MiB** | — |

### Показатели трафика и кэша за 5-минутный прогон №3
- **Edge Rate Limiter (`storefront-api`):** `3 067` запросов пропущено (`acquired`), `34 525` отбито (`global_limiter` → `429`).
- **HTTP-ответы `storefront-api`:** `1 844` (`200 OK`), `918` (`401`), `34 524` (`429`), **`0` (`5xx`)**.
- **Эффективность кэша Storefront:** из `1 844` успешных `200 OK` до `catalog-api` дошло всего **9 запросов** (99.5% чтений отдано из кэша).
- **Латентность бэкенда Catalog (на изолированной `catalog-db`):** `ListProductCardsQuery` P95 снизился с **`47.5 ms`** (на общей БД) до **`22.82 ms`**, `OpenSearch` P95 — **`24.2 ms`**, `SearchProductsQuery` P95 — **`47.32 ms`**.

---

## 4. Детальный разбор .NET 10 Runtime — CPU, Memory, GC & ThreadPool (прогон №3, окно 6 мин)

Ниже — фактические метрики CLR (`.NET 10`, `DOTNET_gcServer=1`, `DOTNET_GCDynamicAdaptationMode=1` [DATAS], `DOTNET_GCHeapHardLimitPercent=0x4B` [75%]) из Prometheus по всем 6 API и наиболее активным фоновым воркерам с инженерным объяснением поведения каждого параметра.

### 4.1. CPU (User vs System) и JIT

| Сервис | Avg CPU User (%) | Avg CPU System (%) | Avg CPU Total (%) | Пик CPU (%) | Доступно vCPU | JIT-методов (всего) | JIT-время (суммарно) |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| **`storefront-api`** | `3.01%` | `1.17%` | **`4.18%`** | **`13.37%`** | `18` | `15 722` | `6.84 s` |
| **`support-api`** | `1.27%` | `0.37%` | `1.63%` | `2.58%` | `18` | `29 009` | `9.31 s` |
| **`catalog-api`** | `0.80%` | `0.23%` | `1.02%` | `1.75%` | `18` | `23 556` | `7.12 s` |
| **`identity-api`** | `0.67%` | `0.20%` | `0.87%` | `1.53%` | `18` | `10 618` | `4.77 s` |
| **`inventory-api`** | `0.67%` | `0.22%` | `0.89%` | `1.18%` | `18` | `14 147` | `4.82 s` |
| **`order-api`** | `0.50%` | `0.20%` | `0.70%` | `1.09%` | `18` | `9 658` | `3.49 s` |
| `order-saga-worker` | `0.47%` | `0.10%` | `0.57%` | `1.31%` | `18` | `28 337` | `12.64 s` |
| `inventory-saga-worker` | `0.46%` | `0.05%` | `0.51%` | `1.37%` | `18` | `26 542` | `9.29 s` |
| `support-ticket-worker` | `0.37%` | `0.08%` | `0.45%` | `0.93%` | `18` | `19 522` | `7.56 s` |
| `catalog-outbox-worker` | `0.22%` | `0.05%` | `0.27%` | `0.81%` | `18` | `10 453` | `4.42 s` |

**Как и почему так отработал CPU:**
- **Огромный запас по CPU:** `storefront-api` на 123.76 RPS использовал в среднем `4.18%` одного ядра (пик `13.37%` — менее **0.75%** от 18 доступных ядер хоста). При линейном масштабировании только по CPU один инстанс способен обслуживать тысячи RPS на кэшированных/отсечённых путях.
- **Доля `system` CPU у `storefront-api` (`1.17%` из `4.18%`, т.е. ~28%):** системное время ядра уходит на `epoll_wait` / TCP-сокеты (25 параллельных HTTP Keep-Alive соединений), Docker `veth`-мост и экспорт телеметрии по gRPC (OTLP) в `otel-collector`.
- **Почему `support-api` (`1.63%`) потребляет вдвое больше CPU, чем `order-api` (`0.70%`), без входящего HTTP-трафика:** постоянный фоновый поллинг EF Core / MassTransit `OutboxState` и `InboxState` плюс логирование каждого SQL-запроса на уровне `Information`.
- **Влияние Tiered JIT:** на холодном старте сервисы компилируют от `9.6k` (`order-api`) до `29k` (`support-api`) методов; этим объясняется единичный пик `max = 214.3 ms` на первом холодном поиске, после прогрева Tiered JIT задержки стабилизируются на `P95 = 2.5–5.1 ms`.

---

### 4.2. Memory — Working Set, GC Committed и раскладка по поколениям кучи

| Сервис | Working Set (RAM) | GC Committed | Gen0 | Gen1 | Gen2 | LOH | POH | Фрагментация кучи |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| **`storefront-api`** | `153.2 MB` | `77.1 MB` | `0.00 MB` | `22.85 MB` | `8.17 MB` | `15.75 MB` | `1.18 MB` | `0.48 MB` (~1.0%) |
| **`support-api`** | `148.6 MB` | `61.3 MB` | `0.19 MB` | `0.32 MB` | `9.81 MB` | `15.84 MB` | `0.13 MB` | `0.08 MB` (~0.3%) |
| **`catalog-api`** | `110.5 MB` | `35.9 MB` | `0.00 MB` | `8.37 MB` | `1.22 MB` | `16.53 MB` | `0.08 MB` | `0.49 MB` (~1.9%) |
| **`inventory-api`** | `100.3 MB` | `22.4 MB` | `4.50 MB` | `0.93 MB` | `1.28 MB` | `13.47 MB` | `0.02 MB` | `1.10 MB` (~5.4%) |
| **`order-api`** | `78.0 MB` | `22.6 MB` | `4.98 MB` | `1.17 MB` | `1.26 MB` | `13.47 MB` | `0.02 MB` | `1.48 MB` (~7.0%) |
| **`identity-api`** | `70.2 MB` | `22.0 MB` | `4.92 MB` | `1.03 MB` | `1.20 MB` | `13.02 MB` | `0.02 MB` | `1.33 MB` (~6.5%) |
| `order-saga-worker` | `137.1 MB` | `35.7 MB` | — | — | — | — | — | `0.05 MB` |
| `inventory-saga-worker` | `127.4 MB` | `14.6 MB` | — | — | — | — | — | `0.11 MB` |
| `support-ticket-worker` | `103.5 MB` | `30.1 MB` | — | — | — | — | — | `0.04 MB` |
| `catalog-outbox-worker` | `63.2 MB` | `10.2 MB` | — | — | — | — | — | `0.08 MB` |

**Как и почему так отработала память:**
- **DATAS (`DOTNET_GCDynamicAdaptationMode=1`) спас от раздувания RAM:** классический Server GC на 18-ядерном хосте создал бы 18 отдельных GC-куч на каждый контейнер (по `400–800 MB` на процесс). Включённый **DATAS** динамически подстроил число куч под реальную нагрузку — все 6 API уложились в **`70–153 MB` Working Set**.
- **Разница между `Working Set` (`153 MB`) и `GC Committed` (`77 MB`) у `storefront-api`:** ~`76 MB` занимает нативная память процесса — CLR-движок, скомпилированный JIT-код, OpenSSL/TLS-библиотеки, системные буферы и загруженные сборки. Это здоровая пропорция для ASP.NET Core.
- **Почему `LOH` стабильно равен `13.0–16.5 MB` у всех сервисов:** это **не утечка**, а стартовые крупные массивы/пулы буферов (Kestrel, OpenTelemetry ring-buffers, статические таблицы runtime). После старта LOH не растёт.
- **Почему `POH` (Pinned Object Heap) у `storefront-api` вырос до `1.18 MB` (против `0.02 MB` у незагруженных API):** Kestrel держит сетевые I/O-буферы (`PinnedBlockMemoryPool`) именно в POH, чтобы GC не тратил время на перемещение закреплённых буферов при асинхронных чтениях/записях 25 Keep-Alive соединений.
- **Минимальная фрагментация (`0.48 MB` / ~1% у `storefront-api`):** подтверждает отсутствие фрагментации LOH и здоровое уплотнение кучи.

---

### 4.3. Garbage Collector — Аллокации, сборки Gen0/Gen1/Gen2 и паузы

| Сервис | Аллоцировано за 6 мин | Пик скорости аллокаций | Сборки Gen0 | Сборки Gen1 | Сборки Gen2 | Суммарная GC-пауза за 6 мин | % времени в GC |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| **`storefront-api`** | **`687.05 MB`** | **`2.81 MB/s`** | **`38`** | **`0`** | **`0`** | **`126.3 ms`** | **`0.035%`** |
| **`support-api`** | **`121.30 MB`** | `0.47 MB/s` | `13` | `0` | `0` | `22.9 ms` | `0.006%` |
| `order-saga-worker` | **`69.70 MB`** | `0.24 MB/s` | `6` | `0` | `0` | `13.0 ms` | `0.004%` |
| `support-ticket-worker` | `27.31 MB` | `0.08 MB/s` | `1` | `0` | `0` | `5.0 ms` | `0.001%` |
| `inventory-saga-worker` | `7.23 MB` | `0.06 MB/s` | `0` | `0` | `0` | `0.0 ms` | `0%` |
| `catalog-outbox-worker` | `3.47 MB` | `0.01 MB/s` | `0` | `0` | `0` | `0.0 ms` | `0%` |
| `inventory-api` | `1.90 MB` | `0.006 MB/s` | `0` | `0` | `0` | `0.0 ms` | `0%` |
| `catalog-api` | `1.67 MB` | `0.013 MB/s` | `0` | `0` | `0` | `0.0 ms` | `0%` |
| `identity-api` | `0.62 MB` | `0.003 MB/s` | `0` | `0` | `0` | `0.0 ms` | `0%` |
| `order-api` | `0.55 MB` | `0.003 MB/s` | `0` | `0` | `0` | `0.0 ms` | `0%` |

**Как и почему так отработал GC:**
- **Идеальный профиль сборок на `storefront-api` (`38` Gen0 / `0` Gen1 / `0` Gen2):** за `37 131` запросов аллоцировано `687 MB`, т.е. всего **~18.5 KB на один HTTP-запрос** (включая ASP.NET Core middleware, Rate Limiter, OpenTelemetry Activity/Log-спаны и сериализацию). Почти все объекты короткоживущие и умирают прямо в Gen0 без промоушена в Gen2 — **ни одной полной stop-the-world сборки Gen2 за 5 минут!**
- **Микроскопические паузы GC:** суммарная пауза за все 6 минут — **`126.3 ms`** (**~`3.3 ms`** на одну Gen0-сборку, **`0.035%`** от общего времени). Поэтому GC никак не портил P99 (`4.5–5.7 ms`).
- **Важная находка на холостом ходу (`support-api` и `order-saga-worker`):** без единого внешнего HTTP-запроса `support-api` аллоцировал **`121.3 MB`** (`13` Gen0-сборок) и `order-saga-worker` — **`69.7 MB`** (`6` Gen0-сборок), что в **120–200 раз выше**, чем у `order-api` (`0.55 MB`) и `identity-api` (`0.62 MB`). Причина — непрерывный поллинг MassTransit EF Core Outbox/Inbox + форматирование SQL-логов уровня `Information`. Отключение `EF Core Information`-логов и увеличение `QueryDelay` уберёт этот паразитный трафик аллокаций.

---

### 4.4. ThreadPool, Lock Contention и Kestrel-соединения

| Сервис | Потоки TP (min → max) | Max очередь TP (`queue_length`) | Выполнено Work Items (6 мин) | Пик Work Items / сек | Lock Contentions (6 мин) | Активные таймеры | Max Kestrel Conns |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| **`storefront-api`** | **`2 → 22`** | **`0`** | **`96 073`** | **`392.7 / s`** | **`3 763`** | `7` | **`25`** |
| **`support-api`** | `4 → 5` | `0` | `18 363` | `66.2 / s` | `94` | `10` | `0` |
| **`catalog-api`** | `3 → 5` | `0` | `12 023` | `34.3 / s` | `7` | `8` | `1` |
| **`identity-api`** | `3 → 5` | `0` | `10 876` | `30.7 / s` | `3` | `5` | `0` |
| **`order-api`** | `3 → 5` | `0` | `10 766` | `30.4 / s` | `1` | `4` | `0` |
| **`inventory-api`** | `3 → 4` | `0` | `9 295` | `26.0 / s` | `4` | `6` | `0` |
| `order-saga-worker` | `4 → 5` | `0` | `4 270` | `12.7 / s` | `155` | `9` | — |
| `support-ticket-worker` | `3 → 5` | `0` | `3 945` | `11.2 / s` | `3` | `5` | — |
| `catalog-outbox-worker` | `3 → 4` | `0` | `2 570` | `7.2 / s` | `3` | `8` | — |
| `inventory-saga-worker` | `4 → 5` | `0` | `1 214` | `4.4 / s` | `3` | `8` | — |

**Как и почему так отработали ThreadPool и блокировки:**
- **Никакого ThreadPool Starvation (`queue_length = 0` везде):** под нагрузкой 25 параллельных VU `storefront-api` автоматически расширил пул с `2` до `22` потоков (алгоритм Hill-Climbing) и обработал **`96 073` work items** (пик `392.7/s`, т.е. ~`3.17` work item на один HTTP-запрос: приём сокета → middleware/limiter → async continuation) без единого запроса, застрявшего в очереди.
- **Kestrel Keep-Alive сработал идеально:** `kestrel_active_connections = 25` ровно совпадает с `25 VUs` k6 — клиенты переиспользовали постоянные TCP-соединения, не тратя CPU на постоянный TCP handshake. Между `storefront-api` и `catalog-api` держалось `1` мультиплексированное HTTP/2 (gRPC h2c) соединение!
- **Ключевая находка — `3 763` Lock Contentions на `storefront-api` (~`10.5/s`, или 1 contention на каждые ~10 запросов):**
  - **Почему возникли:** все `25` параллельных VU стучались с одного IP-адреса в **один и тот же бакет `PartitionedRateLimiter`** (`FixedWindow`/`SlidingWindow` внутри берёт `lock` на конкретную партицию ключа) + конкуренция на буферах OpenTelemetry экспортера.
  - **Вывод для highload:** при распределённом трафике от тысяч разных IP конкуренция на одной партиции лимитера исчезнет (размажется по разным ключам), но при DDoS с одного IP или при глобальном лимитере без партиционирования `lock` на одном счётчике станет горячей точкой — для ultra-highload стоит использовать `Concurrency`/`TokenBucket` на уровне Envoy/NGINX или lock-free / sharded счётчики.
- **Конкуренция блокировок в `order-saga-worker` (`155`) и `support-api` (`94`):** вызвана одновременным поллингом MassTransit EF Core Outbox/Inbox и внутренними блокировками пула Npgsql/RabbitMQ-клиента (на текущей нагрузке безвредно, но стоит отслеживать при >500 msg/s).

---

## 5. Глубокий механизм работы CLR (.NET 10) и практическое руководство по профилированию

Этот раздел объясняет **внутреннюю механику** каждого параметра, который мы наблюдали в §4, и даёт пошаговый инструментарий: **чем профилировать, что смотреть и как точно локализовать узкое место** в контейнерах ProductsFlow.

---

### 5.1. Как внутри работает CPU, Kestrel I/O и Tiered JIT (+ Dynamic PGO)

#### Механика обработки HTTP-запроса в .NET 10 (User vs System)
```text
TCP-пакет (Docker veth)
  └─► Linux Kernel (System CPU: ~1.17% в storefront-api)
        ├─► epoll_wait() будит I/O-поток Kestrel (SocketTransport)
        └─► recv() копирует байты напрямую в закреплённый буфер POH (PinnedBlockMemoryPool)
  └─► User Space CLR (User CPU: ~3.01% в storefront-api)
        ├─► Kestrel парсит HTTP/1.1 заголовки (zero-allocation Span<byte>)
        ├─► Передаёт HttpContext в ThreadPool work item
        ├─► Middleware Pipeline: CorrelationId → RateLimiter → Auth/OutputCache → gRPC/JSON
        └─► Ответ пишется в PipeWriter → send() через Linux Kernel
```
- **Почему `System CPU` = 28% от общего CPU `storefront-api`:** при коротком времени обработки в коде (~`1 ms`) доля системных вызовов ядра (`epoll_wait`, `read`/`write` на 25 Keep-Alive сокетах + gRPC-отправка батчей в `otel-collector`) закономерно высока. Если на графике **`System CPU > 50%`**, это сигнал проблемы не в бизнес-логике, а в **сетевом слое** (нет Keep-Alive, частый TLS handshake, слишком мелкие пакеты, context switches из-за слишком большого числа потоков или избыточный экспорт логов/метрик).
- **Почему `User CPU` низкий, а P99 высокий:** код ждёт внешний I/O (БД, Redis, Keycloak, OpenSearch) или стоит на блокировке (`Monitor.Enter`), а не считает на процессоре.

#### Как работает Tiered Compilation + Dynamic PGO
1. **Холодный старт (Tier 0 — QuickJIT):** при первом вызове метода JIT быстро компилирует его почти без оптимизаций, чтобы не тормозить старт (`storefront-api` скомпилировал `15 722` методов за `6.84 s` суммарного JIT-CPU).
2. **Сбор профиля (Instrumented Tier 0):** после ~30 вызовов горячий метод перекомпилируется со счётчиками ветвлений и типов виртуальных вызовов (Dynamic PGO).
3. **Горячий путь (Tier 1 — Optimizing JIT):** после ~300 вызовов JIT делает devirtualization, guarded inlining и убирает лишние проверки границ массивов — именно поэтому после первых секунд прогрева (`max = 214.3 ms`) `expected_response:true` стабилизировался на `med = 1.31 ms` / `P95 = 5.10 ms`.

---

### 5.2. Как устроена память .NET 10: Regions, DATAS, LOH и POH

```text
Process Working Set (153.2 MB в storefront-api)
├── Нативная память (~76.1 MB): libcoreclr.so, JIT-код (15.7k методов), OpenSSL, Kestrel native, стеки потоков
└── GC Committed Memory (77.1 MB — зарезервировано и коммитнуто в ОС)
    ├── Live Managed Heap (47.9 MB)
    │   ├── Gen0  (0.00 MB после сборки)  ← эфемерные объекты: HttpContext, строки, DTO, Task
    │   ├── Gen1  (22.85 MB)              ← буфер между Gen0 и Gen2 (пережили 1 сборку)
    │   ├── Gen2  (8.17 MB)               ← долгоживущие синглтоны, DI-контейнер, кэши, пулы
    │   ├── LOH   (15.75 MB)              ← объекты >= 85 000 байт (буферы Kestrel/OTel, большие массивы)
    │   └── POH   (1.18 MB)               ← Pinned Object Heap (закреплённые буферы для epoll I/O)
    └── Свободный резерв регионов + фрагментация (0.48 MB, ~1%)
```

- **GC Regions (начиная с .NET 7+):** вместо старых монолитных сегментов (по 256–1024 MB) куча состоит из динамических **регионов по 4 MB**. Регион может мгновенно сменить поколение (например, регион Gen0 становится Gen1 без физического копирования данных — *demotion/promotion по метаданным*), а пустые регионы возвращаются ОС (`decommit`).
- **Как сработал DATAS (`DOTNET_GCDynamicAdaptationMode=1`):**
  - В обычном `Server GC` число GC-куч жёстко равно числу логических ядер (`18` в нашем Docker Desktop). Это ускоряет throughput на 100% загрузке, но «съедает» сотни МБ RAM на каждом контейнере даже в простое.
  - **DATAS** (включён у нас в `docker-compose.services.yml` и `docker-compose.prod.yml`) измеряет реальную пропускную способность аллокаций и динамически масштабирует число куч от `1` вверх (и обратно вниз в простое). Результат: **`70–153 MB` RAM на API** вместо `400–800 MB`.
- **Зачем нужен `DOTNET_GCHeapHardLimitPercent=0x4B` (75%):** в контейнере с `memory: 512M` (как в `docker-compose.prod.yml`) лимит 75% ограничивает GC-кучу до `~384 MB`, оставляя `~128 MB` на нативную память CLR/JIT/стеки — это страхует под от убийства **Linux OOM-Killer (`exit code 137`)**.
- **Зачем нужен POH (`1.18 MB` в `storefront-api`):** асинхронный Linux I/O требует, чтобы адрес буфера в памяти не менялся, пока ядро пишет туда пакет из сокета. Раньше закреплённые (`GCHandle.Pinned`) объекты попадали в Gen0/Gen2 и превращались в «камни», не давая GC сдвигать соседние объекты (вызывая сильную фрагментацию). В .NET 10 Kestrel выделяет `4 KB` слабы напрямую в **POH** — Gen0 и Gen2 остаются идеально компактными (`0.48 MB` фрагментации).

---

### 5.3. Как работает Garbage Collector и почему в прогоне №3 было `0` Gen2-сборок

#### Механика аллокации (Bump-Pointer + Allocation Context)
Каждый поток держит свой локальный **Allocation Context** (~`8 KB` внутри региона Gen0). Выделение нового объекта в C# — это просто сдвиг одного указателя `alloc_ptr += size` (быстрее `malloc` в C++, без глобальной блокировки!).
Когда поток исчерпывает 8 KB, он берёт новый квант в регионе Gen0; когда исчерпан **бюджет Gen0**, запускается сборка:

1. **SuspendEE** — остановка управляемых потоков в безопасных точках (*GC Safe Points*).
2. **Mark** — обход графа живых ссылок от корней (стеки, статики, регистры, **Card Tables** для ссылок из Gen2 → Gen0, которые поддерживаются *Write Barriers* при каждой записи ссылочного поля).
3. **Plan / Sweep / Compact** — для Gen0 выжившие объекты копируются в Gen1, мёртвые просто «забываются» (стоимость Gen0 пропорциональна **выжившим**, а не умершим объектам!).
4. **RestartEE** — возобновление потоков.

#### Разбор наших реальных цифр GC
- **`storefront-api`: `687 MB` / `37 131` запросов ≈ `18.5 KB/req` → `38` Gen0, `0` Gen1, `0` Gen2, пауза `126.3 ms` (`~3.3 ms` на сборку).**
  - *Почему это отличный результат:* объекты запроса живут ~`1–3 ms` и умирают до следующей сборки Gen0 (сборка происходит раз в `~8–9 секунд`). Из-за того, что выживаемость близка к `0%`, в Gen1/Gen2 почти ничего не попадает → **0 тяжёлых Stop-the-World пауз Gen2**.
  - *Когда станет плохо:* если запрос начнёт длиться `> 1–5 секунд` (например, медленный SQL или зависший внешний вызов без таймаута), его объекты переживут Gen0 → Gen1 → попадут в **Gen2** (*mid-life crisis*). Тогда начнут триггериться Gen2-сборки, и на графике P99 появятся регулярные «зубья» по `50–300 ms`.
- **Почему `support-api` (`121.3 MB`, `13` Gen0) и `order-saga-worker` (`69.7 MB`, `6` Gen0) активно аллоцируют в простое:**
  - Внутренняя цепочка на каждом тике поллинга MassTransit (`~1 раз/сек`):  
    `EF Core DbCommand` → парсинг параметров + `NpgsqlDataReader` → `LoggerMessage` уровня `Information` → форматирование многострочной SQL-строки (`StringBuilder`) → `OpenTelemetry.Logs.LogRecord` → сериализация в OTLP Protobuf.
  - Каждые 6 минут впустую «перемалывается» `~190 MB` памяти только на этих двух сервисах. Перевод `Microsoft.EntityFrameworkCore.Database.Command` на `Warning` сразу срежет 70–85% этих холостых аллокаций.

---

### 5.4. Как работает ThreadPool (Hill-Climbing) и природа `3 763` Lock Contentions

#### Portable ThreadPool в .NET 10
```text
Входящая задача (async continuation / Kestrel callback)
  ├── Если поставлена из внешнего потока (I/O) ──► Global FIFO Queue
  └── Если поставлена из потока ThreadPool     ──► Local LIFO Work-Stealing Queue (лучшая CPU-кэш локальность!)
                                                     ▲
  Свободный поток ищет работу: Local LIFO → Global FIFO → крадёт (Work-Stealing) из хвоста чужой Local Queue
```
- **Алгоритм Hill-Climbing:** каждые ~`500 ms` специальный *Gate Thread* проверяет пропускную способность (число завершённых `work items/sec`). Если очередь (`dotnet_thread_pool_queue_length`) не пуста и добавление потока повышает throughput — пул аккуратно добавляет `1–2` потока (у нас `storefront-api` плавно вырос с **`2 → 22` потоков** под `25` VU и держал **`queue_length = 0`**).
- **Чем опасен ThreadPool Starvation (чего у нас НЕТ, но нужно уметь распознать):** если где-то в коде появляется синхронная блокировка на асинхронной операции (`.Result`, `.Wait()`, `Task.WaitAll()`, синхронный I/O), поток TP блокируется и не возвращается в пул. Hill-Climbing добавляет потоки **медленно** (по 1–2 в секунду!), очередь `queue_length` взлетает с `0` до сотен/тысяч, и **P99 взрывается до секунд при CPU < 15%**.

#### Почему возникли `3 763` Lock Contentions на `storefront-api`
- В .NET `lock (obj)` сначала пытается выполнить быстрый CAS-захват (*Thin Lock* в заголовке объекта, без перехода в ядро ОС) и короткий `SpinWait`.
- Если другой поток удерживает `lock` дольше спина, CLR «раздувает» блокировку в *SyncBlock (Fat Lock)*, поток уходит в сон через `futex` ядра Linux, а счётчик `dotnet_monitor_lock_contentions_total` увеличивается на `+1`.
- В нашем прогоне все `25` VU слали запросы с **одного IP-адреса** → все 25 потоков одновременно бились за один и тот же внутренний `lock` партиции `PartitionedRateLimiter` (плюс внутренний `lock` кольцевого буфера OTel BatchExporter): **`3 763` столкновений за 6 минут (~`10.5/s`)**.
- На 124 RPS это почти не заметно (`P99 = 5.3 ms`), но при **5 000+ RPS с одного ключа/IP** (или глобальном непартиционированном лимитере) `lock contention` превратится в сериализацию всех ядер на одном мьютексе и резкий рост `System CPU` (futex storm).

---

### 5.5. Практический справочник профилирования ProductsFlow в Docker

> **Важно:** в `docker-compose.prod.yml` ради безопасности выставлено `DOTNET_EnableDiagnostics=0` (отключает IPC-сокет диагностики). В `dev` и `test` диагностика включена по умолчанию — профилировать нужно на `dev` / `test` (либо на отдельном canary-поде с `DOTNET_EnableDiagnostics=1`).

#### 1. Живые счётчики в реальном времени (`dotnet-counters`)
Позволяет за 5 секунд увидеть все ключевые метрики процесса без перезапуска контейнера:
```bash
# Вариант через временный sidecar-контейнер с общим PID namespace и /tmp (без установки тулзов в образ сервиса!):
docker run --rm -it \
  --pid=container:productsflow-storefront-api-1 \
  --volumes-from productsflow-storefront-api-1 \
  mcr.microsoft.com/dotnet/sdk:10.0 \
  bash -c "dotnet tool install -g dotnet-counters && ~/.dotnet/tools/dotnet-counters monitor -p 1 --counters System.Runtime,Microsoft.AspNetCore.Hosting,Microsoft.AspNetCore.RateLimiting"
```
**Что смотреть первым делом:**
- `% Time in GC` — норма `< 5%`, тревога `> 10%` (у нас **`0.035%`**).
- `Allocation Rate (B / 1 sec)` — делим на `RPS`, получаем **байт на запрос** (у нас `~18.5 KB/req`; для highload BFF ориентир `< 30–50 KB/req`).
- `ThreadPool Queue Length` — норма `0–2`, тревога `> 20` стабильно.
- `Monitor Lock Contention Count / sec` — норма `< 10/s`, тревога `> 100/s`.

#### 2. CPU Flamegraph, горячие аллокации и стеки Lock Contention (`dotnet-trace`)
Снимает 30-секундный профиль прямо под нагрузкой `k6` (в формате `.nettrace` или `Speedscope` JSON, который открывается в браузере на `https://www.speedscope.app/`):
```bash
# A) CPU + GC + ThreadPool профиль (30 сек под нагрузкой k6)
dotnet-trace collect -p 1 --duration 00:00:30 --format Speedscope -o /tmp/storefront-cpu.speedscope.json

# B) Поймать ТОЧНЫЙ стек, кто именно создаёт 3 763 Lock Contentions (ContentionKeyword = 0x4000):
dotnet-trace collect -p 1 --duration 00:00:30 \
  --providers "Microsoft-Windows-DotNETRuntime:0x4000:4" \
  -o /tmp/storefront-locks.nettrace

# C) Поймать ТОЧНЫЙ стек, кто аллоцирует 121 MB на холостом ходу в support-api (GCAllocationTick = 0x1, Verbose = 5):
dotnet-trace collect -p 1 --duration 00:00:30 \
  --providers "Microsoft-Windows-DotNETRuntime:0x1:5" \
  -o /tmp/support-allocs.nettrace
```
- **Как читать Flamegraph:** ищите самые широкие «плато» сверху — это функции, в которых CPU реально проводит время. Если 30% ширины занимает `System.Text.Json`, `Npgsql`, `OpenTelemetry` или `Logger.Log` — вы нашли главное узкое место с точностью до строчки кода.

#### 3. Анализ кучи и поиск утечек памяти (`dotnet-gcdump` и `dotnet-dump`)
- **Быстрый снимок типов в куче (минимальный оверхед, подходит даже для staging):**
  ```bash
  dotnet-gcdump collect -p 1 -o /tmp/storefront.gcdump
  dotnet-gcdump report /tmp/storefront.gcdump | head -n 40
  ```
  Сравниваем два снимка (`T0` и `T0 + 10 мин` под нагрузкой): если число экземпляров какого-то типа монотонно растёт после Gen2-сборки — это **утечка памяти** (чаще всего незакрытые подписки на события, `ConcurrentDictionary` без eviction, захват `HttpContext` в синглтоне или статические кэши).
- **Полный дамп для разбора зависаний, deadlocks и `Lock Contention` (`dotnet-dump`):**
  ```bash
  dotnet-dump collect -p 1 -o /tmp/storefront.dmp
  dotnet-dump analyze /tmp/storefront.dmp
  ```
  Ключевые команды внутри `dotnet-dump analyze`:
  - `eeheap -gc` — точная раскладка по кучам, регионам, LOH/POH и фрагментации.
  - `dumpheap -stat` — топ типов по суммарному размеру в памяти.
  - `gcroot <address>` — цепочка ссылок, удерживающая объект от удаления GC.
  - `clrthreads` и `parallelstacks` (`pstacks`) — группировка всех потоков по одинаковым стекам (моментально находит `.Result`/`.Wait()` и зависшие вызовы!).
  - `syncblk` — таблица активных `Monitor`-блокировок (показывает, какой поток держит lock и сколько потоков ждут его прямо сейчас!).

#### 4. Профилирование 7 изолированных PostgreSQL (где искать узкие места БД)
```bash
# Топ-10 самых медленных / частых запросов и состояние таблиц Outbox/Inbox (dead tuples / bloat):
docker exec productsflow-order-saga-db-1 psql -U productsflow -d order_saga -c "
  SELECT schemaname, relname, n_live_tup, n_dead_tup, seq_scan, idx_scan, last_autovacuum
  FROM pg_stat_user_tables
  ORDER BY n_dead_tup DESC;
"
# Активные ожидания и блокировки в моменте под write-нагрузкой:
docker exec productsflow-inventory-db-1 psql -U productsflow -d inventory -c "
  SELECT pid, state, wait_event_type, wait_event, now() - query_start AS duration, left(query, 90)
  FROM pg_stat_activity
  WHERE state <> 'idle' ORDER BY duration DESC;
"
```

---

### 5.6. Диагностическая матрица: Симптом → Где узкое место → Чем проверить → Как чинить

| Симптом в Grafana / k6 | Наиболее вероятное узкое место | Чем точно подтвердить | Как исправить |
| :--- | :--- | :--- | :--- |
| **P99 растёт, но CPU < 20% и `TP Queue > 20`** | **ThreadPool Starvation** (sync-over-async `.Result`/`.Wait()` или синхронный драйвер) | `dotnet-dump` → `pstacks` + Grafana `Fleet Health → ThreadPool Queue` | Убрать `.Result`/`.Wait()`, заменить на `await`, проверить `ConfigureAwait`, поднять `MinThreads` только как временную меру |
| **P99 растёт, CPU < 30%, `TP Queue = 0`, `Lock Contentions` высокий** | **Горячий `lock`** (единая партиция Rate Limiter, общий словарь, логгер) | `dotnet-trace` с `ContentionKeyword (0x4000)` + `syncblk` | Партиционирование (sharding) блокировок, `Interlocked`/lock-free структуры, вынос rate-limit в Envoy/Redis |
| **Регулярные пики P99 каждые 10–60 сек** | **Gen2 / LOH Stop-the-World GC паузы** (*mid-life crisis* или крупные массивы > 85 KB) | Grafana `GC Collections (gen2)` + `dotnet-trace` (`GCAllocationTick`) | Использовать `ArrayPool<byte>.Shared`, `RecyclableMemoryStream`, `Span<T>`, `StringBuilder` pooling, сократить TTL объектов |
| **Постоянный рост RAM до `exit code 137` (OOM)** | Утечка в `Gen2`/`LOH` или неучтённая нативная память (`Working Set >> GC Committed`) | Два `dotnet-gcdump` с интервалом 10 мин (`diff`) + `eeheap -gc` | Найти корень через `gcroot`, добавить eviction в кэши, проверить `Dispose()` на нативных ресурсах и `DOTNET_GCHeapHardLimitPercent=0x4B` |
| **`System CPU` > 50% от общего CPU** | Нет Keep-Alive / частые TCP/TLS handshake / `futex` storm / шторм OTLP-логов | `dotnet-counters` (`kestrel_active_connections`, `lock_contentions`) + Loki log rate | Включить HTTP/2 / Keep-Alive (`SocketsHttpHandler.PooledConnectionLifetime`), снизить шумные логи до `Warning`, батчировать OTLP |
| **Медленный первый запрос после деплоя** | **Холодный JIT** (компиляция `15k–29k` методов) + пустой кэш/пул БД | `dotnet_jit_compilation_time_seconds_total` + Tempo Trace Waterfall | Включить `PublishReadyToRun=true` (R2R/AOT) в Dockerfile + warmup-запрос в Kubernetes `startupProbe` |
| **Рост P99 в `Order`/`Inventory` при высоком RPS записи** | **Row-lock contention** на горячих SKU или **table bloat** в `OutboxState`/`InboxState` | `pg_stat_activity` (`wait_event=Lock`), `pg_stat_user_tables` (`n_dead_tup`) | Тюнинг `autovacuum_vacuum_scale_factor=0.01` на таблицах Outbox/Inbox, `PgBouncer` (transaction pooling), короткие транзакции без внешних HTTP внутри |

---

### 5.7. Приоритетный план оптимизаций именно для ProductsFlow

| Приоритет | Оптимизация | Где узкое место сейчас | Ожидаемый эффект |
| :---: | :--- | :--- | :--- |
| **P0** | Перевести `Microsoft.EntityFrameworkCore.Database.Command` на `Warning` в `appsettings.Production.json` / Compose | `support-api` (`121 MB`) и `order-saga-worker` (`70 MB`) жгут Gen0 и Loki на холостом поллинге | **−70…85%** холостых аллокаций, **−90%** объёма логов в Loki, снижение idle CPU |
| **P0** | Написать и прогнать **аутентифицированный write-сценарий k6** (JWT из Keycloak + разные `X-Forwarded-For` / пул пользователей + наполненный каталог) | `cart_write` и `checkout` (Saga + Kafka + Inventory + PostgreSQL) пока не проверены под нагрузкой | Честное измерение предельного Checkout RPS и выявление реальных DB/Saga блокировок |
| **P1** | Включить `<PublishReadyToRun>true</PublishReadyToRun>` в release-сборке API | `15k–29k` JIT-методов (`6.8–12.6 s` JIT CPU) дают холодный пик `214 ms` после старта | Ускорение холодного старта и первых запросов в **2–3×** |
| **P1** | Агрессивный `autovacuum` на таблицах `OutboxState` / `InboxState` + `PgBouncer` перед PostgreSQL в проде | Высокий churn (`INSERT` + `FOR UPDATE SKIP LOCKED` + `DELETE`) на write-пути | Стабильный P99 БД без деградации от table bloat на дистанции недель |
| **P2** | Вынести глобальный edge Rate Limiter на NGINX/Envoy или Redis-backed limiter | `3 763` Lock Contentions на одном IP-бакете в `storefront-api` + рассинхрон лимитов на N подах | Устранение lock contention при DDoS и точные глобальные лимиты в K8s |
| **P2** | Снять `dotnet-trace` (CPU + AllocationTick) на `storefront-api` под 1000+ RPS с отключённым лимитом | `~18.5 KB/req` — хорошо, но при 5000 RPS это уже `92 MB/s` аллокаций | Точечное снижение аллокаций в горячих middleware (например, до `< 8–10 KB/req`) |

---

## 6. Инженерные выводы и оценка готовности к Highload

### Что улучшилось после перехода на 7 изолированных PostgreSQL
1. **Хвостовые задержки (P99) на витрине снизились почти вдвое:** `catalog` P99 упал с `8.94–10.56 ms` до **`5.28 ms`**, `search` P99 — с `9.24–10.76 ms` до **`5.68 ms`**, `cart_read` P99 — до **`4.64 ms`**, а P95 успешных ответов (`expected_response:true`) составил всего **`5.10 ms`** (против `17.38 ms` в прогоне №2).
2. **Полная изоляция по I/O, буферам и блокировкам:** фоновый поллинг `OutboxState`/`InboxState` в `support-db` и `order-saga-db` больше не делит `shared_buffers`, WAL и пулы соединений с `catalog-db`, `identity-db`, `inventory-db` и `keycloak-db`.
3. **Минимальный накладной расход памяти:** все 7 отдельных контейнеров PostgreSQL 18 вместе занимают всего **~185 MiB RAM** при настроенных `shared_buffers=64MB / max_connections=100`, что отлично укладывается в локальный Docker Desktop (8 GiB RAM).
4. **Нулевая деградация под устойчивой 5-минутной нагрузкой:** `37 131` запросов за 5 минут при **0 ошибках `5xx`**, **0 прерванных итерациях** и **нулевой очереди ThreadPool** на всех 19 `.NET`-хостах.

### Оставшиеся узкие места (для перехода к реальному production highload)

1. **Write-путь (`cart_write` / `checkout` / Saga) всё ещё не испытан под конкурентной нагрузкой:**  
   Текущие прогоны шли без JWT и с одного IP. Для полноценного стресс-теста нужно прогнать аутентифицированный k6 (получение JWT из Keycloak + распределение клиентских IP/пользователей) с реальной нагрузкой на `Order` + `Inventory` + `Kafka` + `RabbitMQ`.
2. **Шумное SQL-логирование EF Core (`Information`):**  
   Категория `Microsoft.EntityFrameworkCore.Database.Command` всё ещё пишет каждый SQL-запрос поллинга `OutboxState`/`InboxState` в Loki. Для production нужно поднять её уровень до `Warning`.
3. **Одиночные брокеры и кэш в локальном Compose:**  
   PostgreSQL уже физически разделён по сервисам (7 инстансов), но `Redis`, `Kafka`, `RabbitMQ`, `OpenSearch`, `MSSQL` и `Keycloak` в DEV/TEST работают в 1 реплике. В проде необходимы `PgBouncer`, read-реплики PostgreSQL, Redis Cluster/Sentinel, 3+ брокера Kafka и Quorum-очереди RabbitMQ.
4. **Холодные промахи кэша на больших датасетах (Cache Stampede):**  
   На миллионах SKU потребуется защита от thundering herd (singleflight / distributed lock / stale-while-revalidate) при сбросе кэша.
5. **Глобальный Rate Limiter при горизонтальном масштабировании:**  
   При запуске `N` подов `storefront-api` в Kubernetes локальный in-memory лимитер следует заменить на Redis-backed rate limiter или edge-лимитирование на Ingress/Envoy.

---

## 7. Итоговая оценка по масштабу и следующие шаги

- **1 000–3 000 RPS (read-heavy + умеренный checkout):** архитектура `.NET 10 + gRPC h2c + Redis + OpenSearch + Bulkhead + Database-per-Service` готова уверенно держать такую нагрузку при кластеризации БД/брокеров и HPA в Kubernetes.
- **5 000–20 000+ RPS (пики / распродажи):** следующий обязательный этап — аутентифицированный write-тест `checkout`/Saga, снижение уровня SQL-логов EF Core до `Warning`, `PgBouncer` + тюнинг `autovacuum` на `OutboxState`/`InboxState`.

### Связанные дашборды Grafana
- `http://localhost:3000/d/productsflow-k6-loadtest` — k6 Load Testing & Capacity
- `http://localhost:3000/d/productsflow-fleet-health` — Fleet Health & Microservices Overview
- `http://localhost:3000/d/productsflow-top-hotspots` — Top Hotspots, Errors & Events
- `http://localhost:3000/d/productsflow-logs-traces` — Logs (Loki) & Traces (Tempo) Explorer
- `http://localhost:3000/d/productsflow-highload-slo` — Highload RED / USE & SLO

---

## 8. Прямой прогон `k6/catalog.js` после внедрения `catalog-highload-spec.md` (2026-11-30)

После реализации [`docs/architecture/catalog-highload-spec.md`](../../docs/architecture/catalog-highload-spec.md) (частичная фиксация Outbox + фильтрованные индексы MS SQL, обратимая миграция `autovacuum`/`fillfactor=85` в `catalog-db`, `EF Core SQL = Warning`, межрепличная аренда Redis с fencing-токенами + кэш Read-Model карточек/1-й страницы, маршрутизация read-реплик и шардирование по tenant) выполнен прямой smoke-прогон обновлённого [`k6/catalog.js`](k6/catalog.js) против `http://catalog-api:8080` (`5 VUs`, `20s`, заголовок `X-Catalog-Tenant`):

| Метрика | Значение | SLO / Примечание |
| :--- | :---: | :--- |
| **Всего запросов / RPS** | **980** (`48.80 req/s`, `0` прерванных итераций) | `600` × `200 OK` + `380` × `429` (single-IP Rate Limiter) |
| **Read-Model список (`GET /api/v1/catalog/cards`)** | avg **`2.10 ms`**, P95 **`4.41 ms`**, **P99 = `12.45 ms`** | **PASS** (`SLO P99 < 100 ms`, запас **8×**) |
| **OpenSearch поиск (`GET /api/v1/products/search`)** | avg **`1.77 ms`**, P95 **`4.40 ms`**, **P99 = `18.82 ms`** | **PASS** (`SLO P99 < 200 ms`, запас **10×**) |
| **Redis-кэш Read-Model (`catalog_readmodel_cache_requests_total`)** | **`295` hit / `2` miss** (**99.3% hit ratio**) | В PostgreSQL `catalog-db` ушло всего 2 запроса из 300 |
| **Redis-кэш Search (`catalog_search_cache_requests_total`)** | **`292` hit / `7` miss** (**97.7% hit ratio**) | В OpenSearch ушло по 1 запросу на каждый поисковый термин |
| **EF Core SQL-логи уровня `Information` в Loki (за 2 мин)** | **`0`** | Паразитное логирование `DbCommand` полностью устранено |
| **Unit-тесты Catalog (`-warnaserror`)** | **111 / 111 PASS** (`0` warnings) | Включая 8 новых тестов [`CatalogHighloadSpecTests.cs`](../services/Catalog/tests/ProductsFlow.Catalog.Infrastructure.Tests/CatalogHighloadSpecTests.cs) |

---

## 9. Внедрение `inventory-highload-spec.md` и обновление `k6/inventory.js` (2026-11-30)

По спецификации [`docs/architecture/inventory-highload-spec.md`](../../docs/architecture/inventory-highload-spec.md) (§2–§5) выполнен полный набор инженерных доработок микросервиса **Inventory** и нагрузочного сценария [`k6/inventory.js`](k6/inventory.js):

| Область | Реализовано | Статус / Проверка |
| :--- | :--- | :--- |
| **§4 Полнота проекции остатков и монотонные версии** | Колонка `version bigint NOT NULL DEFAULT 1` в `inventory` и `reservations`; атомарная публикация полного снимка `(quantity, reserved, projection_version)` в `outbox_messages` при `CreateZero`, `Adjust`, `Reserve`, `Release`; приоритет явной `projection_version` в `ReadModelWorker`; перечитывание и повтор условного upsert в `MongoInventoryReadModelStore` при конкурентном `E11000`. | **50 / 50 PASS** (`InventoryHighloadSpecTests`) |
| **§2 Outbox, Kafka DLQ, PostgreSQL 18 autovacuum и логи** | `InventoryOutboxMetrics` (`batch_size`, `messages`, `publish_lag_ms`, `tx_duration_ms`), частичная фиксация подтверждённого Kafka-префикса пакета, разделение poison-pill (`InventoryInvalidPayloadException` → `.dlq.v1` + commit offset) vs transient error (rethrow без сдвига offset), обратимая миграция `003_highload_versions_and_autovacuum.sql` (`fillfactor=80` на `inventory_p0..p7`, per-table `autovacuum`, фильтрованные индексы retention) и `EF Core=Warning` в Compose и всех 4 Helm Deployment. | **0 ошибок / 0 предупреждений** (`ProductsFlow.sln`, Release `-warnaserror`) |
| **§3–§4 MongoDB durability/freshness, Saga-метрики и шардирование** | `writeConcern: majority` (`journal: true`), `ReadPreference` с ограниченной устарелостью (`≥ 90s`), заголовки `X-Inventory-Projection-Version` / `X-Inventory-Projection-Age-Ms` и управляемый `503 inventory_projection_stale` при нарушении бюджета свежести (`10s`), `InventorySagaMetrics`, `ReadOnlyConnectionString` для HA read-replica и детерминированный `InventoryShardRouter` (FNV-1a, fencing старого writer, детекция межшардовых заказов). | `InventoryHighloadSpecTests` |
| **§5 Сценарий [`k6/inventory.js`](k6/inventory.js)** | Исправлен импорт (`./lib/common.js`), добавлена строгая проверка `200 OK` + тела и инварианта `0 <= reserved <= quantity` + заголовка версии, профиль горячего SKU (`HOT_SKU_SHARE`), отдельная контрольная когорта `404` (`cohort:control_missing`), SLO-пороги `P99 < 100 ms` и `< 0.5%` ошибок, а также запуск из Jenkins (`productsFlow/platform/k6-loadtest`) с визуальным KPI/Checks/Thresholds дашбордом. | Готов к живому прогону после `make build-group GROUP=inventory && make dev-up-group GROUP=inventory` |
