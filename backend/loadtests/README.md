# Нагрузочные тесты ProductsFlow (k6)

Реализуют требование `highload_architecture.md` §11.6: нагрузочное тестирование как часть CI/CD
с SLO-порогами (§10): `P99 < 100ms` для чтения, `error rate < 0.5%`, checkout > 99.5% успеха.

## Сценарии

| Файл | Сервис | Что проверяет |
| :--- | :--- | :--- |
| `storefront.js` | Storefront (BFF) | Сквозной сценарий витрины: каталог, поиск, корзина, профиль, checkout (P95/P99 SLO) |
| `catalog.js` | Catalog | Витрина (keyset) P99 < 100ms, поиск (Redis Single-Flight) P99 < 200ms |
| `identity.js` | Identity | `GET /api/v1/users/me` (кэш 30с) P99 < 100ms |
| `order.js` | Order | Корзина P99 < 100ms, идемпотентный checkout P99 < 500ms, успех > 99.5% |
| `inventory.js` | Inventory | Чтение остатков и резервов (MongoDB Read-Model) P99 < 100ms |
| `support.js` | Support | Доска обращений оператора P99 < 150ms |

## Запуск

```bash
k6 run -e BASE_URL=http://localhost:8080 -e LOAD_PROFILE=smoke -e BEARER_TOKEN=<jwt> backend/loadtests/k6/catalog.js
```

Профили `LOAD_PROFILE`: `smoke` (5 VU, 30с, для CI), `load` (50 VU, 3м), `stress` (200 VU, 5м).
Нарушение порога завершает k6 с ненулевым кодом, и стадия Jenkins `Load Test (k6 SLO gate)` падает.

## CI

В `Jenkinsfile` каждого сервиса стадия включается параметром `RUN_LOAD_TESTS` (по умолчанию выключена):
нужны `k6` на агенте, `LOAD_BASE_URL` целевого стенда и credentials `productsflow-loadtest-token`.

## Отчёты прогонов

- [LOADTEST_REPORT.md](LOADTEST_REPORT.md) — сводная статистика всех 3 прогонов `storefront.js` (5 мин / 20 VUs и 2 мин / 25 VUs на общем PostgreSQL + 5 мин / 25 VUs на 7 изолированных PostgreSQL 18), детальный разбор `.NET 10` runtime (CPU, Memory/DATAS, GC Gen0–Gen2/LOH/POH, ThreadPool & Lock Contention) и инженерные выводы по готовности к highload.
