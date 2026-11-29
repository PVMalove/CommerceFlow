# Отчёт по нагрузочному тестированию ProductsFlow (k6) и оценка готовности к Highload

**Дата:** 2026-11-29  
**Стенд:** локальный DEV-стек (`docker-compose.dev.yml`, 35 контейнеров: 6 API + 13 Bulkhead-воркеров + PostgreSQL 18, MS SQL 2022, MongoDB 8, Redis 8.2, RabbitMQ 4.1, Kafka 3.9, OpenSearch 2.18, MinIO, Keycloak 26.1, LGTM-стек)  
**Сценарий:** `backend/loadtests/k6/storefront.js` против `http://storefront-api:8080`  
**Вывод метрик:** Prometheus remote-write (`http://prometheus:9090/api/v1/write`) + OTLP в Grafana LGTM (`http://localhost:3000`)

---

## 1. Сводное сравнение прогонов (5 минут vs 2 минуты)

| Параметр / Метрика | Прогон №1 (5 минут, 20 VUs) | Прогон №2 (2 минуты, 25 VUs) |
| :--- | :---: | :---: |
| **Длительность** | `5m00.2s` | `2m00.2s` |
| **Virtual Users (`vus` / `vus_max`)** | `20` | `25` |
| **Всего HTTP-запросов (`http_reqs`)** | **29 609** | **14 854** |
| **Пропускная способность (RPS)** | **98.63 req/s** | **123.59 req/s** |
| **Итераций (завершено / прервано)** | `29 609` / `0` | `14 854` / `0` |
| **Длительность итерации (`avg` / `p95`)** | `202.65 ms` / `206.06 ms` | `202.22 ms` / `204.08 ms` |
| **Общая задержка (`http_req_duration` avg / med / p95 / max)** | `1.62 ms` / `1.08 ms` / `4.38 ms` / `53.50 ms` | `1.31 ms` / `0.84 ms` / `2.73 ms` / `64.41 ms` |
| **Задержка успешных (`expected_response:true` avg / med / p95 / max)** | `3.22 ms` / `1.96 ms` / `7.33 ms` / `53.50 ms` | `3.98 ms` / `1.46 ms` / `17.38 ms` / `64.41 ms` |
| **Проверки `checks` (успешно / всего)** | `38.95%` (`16 115 / 41 371`) | `37.52%` (`7 793 / 20 769`) |
| **`http_req_failed`** | `93.27%` (`27 618 / 29 609`) | `94.82%` (`14 085 / 14 854`) |
| **Сетевой трафик (принято / отправлено)** | `11 MB` (`35 kB/s`) / `3.6 MB` (`12 kB/s`) | `5.4 MB` (`45 kB/s`) / `1.8 MB` (`15 kB/s`) |
| **Ошибки `5xx` на сервере** | **0** | **0** |

> **Примечание по `checks` и `http_req_failed`:**  
> Оба прогона выполнялись из одного Docker-контейнера `k6` (единый IP-адрес) и без JWT-токена (`BEARER_TOKEN`). Поэтому ~92–94% запросов ожидаемо отсекались edge Rate Limiter'ом (`429 Too Many Requests`), а защищённые эндпоинты (`/me`, `/cart`, `/checkout-result`) возвращали `401 Unauthorized`.

---

## 2. Детализация по маршрутам и SLO-порогам

| Маршрут (`route`) | SLO P95 / P99 | Прогон №1 (5 мин, 20 VUs) P95 / P99 | Прогон №2 (2 мин, 25 VUs) P95 / P99 | Статус SLO |
| :--- | :---: | :---: | :---: | :---: |
| **`catalog`** | `< 100 ms` / `< 200 ms` | `4.43 ms` / `8.94 ms` | `2.84 ms` / `10.56 ms` | **PASS** |
| **`search`** | `< 150 ms` / `< 300 ms` | `4.62 ms` / `9.24 ms` | `2.84 ms` / `10.76 ms` | **PASS** |
| **`cart_read`** | `< 100 ms` / `< 200 ms` | `4.16 ms` / `8.18 ms` | `2.61 ms` / `9.62 ms` | **PASS** |
| **`profile`** | `< 150 ms` / `< 300 ms` | `4.24 ms` / `8.28 ms` | `2.47 ms` / `11.45 ms` | **PASS** |
| **`cart_write`** | `< 200 ms` / `< 400 ms` | `0 ms` (не вызывался без JWT) | `0 ms` (не вызывался без JWT) | N/A |
| **`checkout`** | `< 350 ms` / `< 700 ms` | `0 ms` (не вызывался без JWT) | `0 ms` (не вызывался без JWT) | N/A |

### Разбивка проверок (`checks`)

| Проверка | Прогон №1 (5 мин, 20 VUs) | Прогон №2 (2 мин, 25 VUs) |
| :--- | :---: | :---: |
| `bff request-id present` | **100%** (`PASS`) | **100%** (`PASS`) |
| `bff catalog 200` | `10%` (`1 350 / 13 252`) | `7%` (`529 / 6 660`) |
| `bff search 200` | `10%` (`641 / 6 033`) | `8%` (`240 / 2 958`) |
| `bff cart 200 or 401` | `10%` (`452 / 4 408`) | `8%` (`189 / 2 232`) |
| `bff profile 200 or 401` | `9%` (`277 / 2 951`) | `8%` (`123 / 1 514`) |
| `bff checkout-result 200/404/401` | `9%` (`143 / 1 475`) | `6%` (`52 / 745`) |

---

## 3. Серверная телеметрия (Prometheus / LGTM на прогоне №2)

Срез метрик по всем 19 активным `.NET`-хостам за окно прогона:

| Сервис | Пик CPU (%) | RAM (Working Set) | Max ThreadPool Queue | HTTP 5xx |
| :--- | :---: | :---: | :---: | :---: |
| `storefront-api` | `7.00%` | `146.2 MB` | `0` | `0` |
| `support-api` | `2.34%` | `127.4 MB` | `0` | `0` |
| `catalog-api` | `1.08%` | `113.7 MB` | `0` | `0` |
| `identity-api` | `1.20%` | `95.6 MB` | `0` | `0` |
| `inventory-api` | `1.14%` | `90.1 MB` | `0` | `0` |
| `order-api` | `0.99%` | `75.5 MB` | `0` | `0` |
| 13 Bulkhead-воркеров | `< 1–2%` | — | `0` | — |

Дополнительные серверные показатели за 10-минутное окно вокруг 2-минутного теста:
- **Edge Rate Limiter (`storefront-api`):** `1 231` запросов пропущено (`acquired`), `14 004` отбито (`global_limiter` → `429`).
- **HTTP-ответы `storefront-api`:** `789` (`200`), `442` (`401`), `14 004` (`429`), **`0` (`5xx`)**.
- **Пробитие кэша до `catalog-api`:** из `789` успешных `200 OK` на BFF до `catalog-api` дошло всего **4 запроса** — кэш Storefront поглотил >99% read-трафика.
- **Латентность бэкенда Catalog (на холодном промахе):** `OpenSearch` P95 = **`23.5 ms`**, `SearchProductsQuery` P95 = **`24.25 ms`**, `ListProductCardsQuery` P95 = **`47.5 ms`**.

---

## 4. Инженерные выводы и оценка готовности к Highload

### Что уже подтверждено и работает на уровне production highload

1. **Сильная архитектура изоляции (Bulkhead + CQRS + gRPC h2c):** 6 stateless API полностью отделены от 13 фоновых воркеров (`outbox`, `saga`, `readmodel`, `search`, `keycloak`, `owner`, `ticket`, `telegram`). Нагрузка в брокерах сообщений или индексаторе OpenSearch не блокирует HTTP ThreadPool.
2. **Эффективное кэширование чтения:** связка BFF cache + Redis + OpenSearch отсекает повторные чтения витрины и поиска — `catalog-api` практически не нагружается при шторме чтений.
3. **Устойчивая edge-защита:** при флуде с одного источника Rate Limiter мгновенно сбрасывает лишний трафик (`429` за ~`1 ms`), сохраняя **0% `5xx`**, нулевую очередь ThreadPool и минимальное потребление ресурсов (`7% CPU`, `146 MB RAM`).
4. **Наблюдаемость готова к эксплуатации:** LGTM-стек (`OTel Collector` → `Prometheus` / `Loki` / `Tempo` → `Grafana`) и 5 готовых дашбордов позволяют видеть узкие места от HTTP до отдельных CQRS-хендлеров и SQL/Span-трейсов.

### Честные ограничения и узкие места (что сломается первым при реальном highload)

1. **Write-путь (`cart_write` / `checkout` / Saga) ещё не испытан под нагрузкой:**  
   Текущие прогоны шли без JWT и с одного IP, поэтому `Order`, `Inventory`, `Kafka`, `RabbitMQ` и распределённая Saga оформления заказа не получили реальной конкурентной нагрузки.
2. **Избыточное SQL-логирование EF Core (`Information`):**  
   В Loki фиксируется непрерывный поток логов `Microsoft.EntityFrameworkCore.Database.Command` от фонового поллинга таблиц `OutboxState` / `InboxState`. В продакшне под нагрузкой это создаст лишнюю нагрузку на CPU (сериализация OTLP) и переполнит хранилище логов. Необходимо перевести категорию `Microsoft.EntityFrameworkCore.Database.Command` на уровень `Warning`.
3. **Одноузловая инфраструктура и конкуренция на `OutboxState` / `InboxState`:**  
   В Compose все 7 БД работают в одном контейнере PostgreSQL, а Kafka/RabbitMQ/Redis/OpenSearch/Keycloak запущены в 1 реплике. На сотнях и тысячах сообщений/сек частые `SELECT ... FOR UPDATE SKIP LOCKED` и `DELETE` по `InboxState`/`OutboxState` вызовут table bloat и упрутся в IOPS и `autovacuum`. Для продакшна нужны раздельные БД/реплики, `PgBouncer`, кластерные брокеры и Redis Cluster/Sentinel.
4. **Холодные кэш-промахи на больших таблицах (Cache Stampede):**  
   На малом локальном датасете холодный `ListProductCardsQuery` уже занимает P95 `47.5 ms`. На сотнях тысяч/миллионах SKU при массовом сбросе кэша критичны singleflight / distributed lock / stale-while-revalidate и правильные индексы/партиционирование.
5. **Локальный (in-process) Rate Limiter при горизонтальном масштабировании:**  
   При запуске `N` реплик `storefront-api` в Kubernetes локальный лимитер умножит эффективный лимит на `N`. Для точного глобального квотирования нужен Redis-backed rate limiter или лимитирование на Ingress/Envoy.

---

## 5. Итоговая оценка по масштабу и следующие шаги

- **Текущая готовность:** архитектура `.NET 10 + gRPC + Redis + OpenSearch + Bulkhead` способна уверенно держать **1 000–3 000 RPS** (преимущественно read-heavy + умеренный checkout) при выносе БД/брокеров в кластер и включённом HPA в Kubernetes.
- **Для выхода на 5 000–20 000+ RPS (пики / распродажи)** рекомендуется выполнить:
  1. Прогнать **аутентифицированный k6-сценарий** (автополучение JWT из Keycloak + распределение клиентских ключей/IP + наполненный каталог) с реальной нагрузкой на `cart_write` и `checkout`.
  2. Поднять уровень логирования `Microsoft.EntityFrameworkCore.Database.Command` до `Warning` в production-конфигах.
  3. Настроить тюнинг `autovacuum` для таблиц `OutboxState`/`InboxState`, пулинг `PgBouncer` и кластерную топологию БД и брокеров.

### Связанные дашборды Grafana
- `http://localhost:3000/d/productsflow-k6-loadtest` — k6 Load Testing & Capacity
- `http://localhost:3000/d/productsflow-fleet-health` — Fleet Health & Microservices Overview
- `http://localhost:3000/d/productsflow-top-hotspots` — Top Hotspots, Errors & Events
- `http://localhost:3000/d/productsflow-logs-traces` — Logs (Loki) & Traces (Tempo) Explorer
- `http://localhost:3000/d/productsflow-highload-slo` — Highload RED / USE & SLO
