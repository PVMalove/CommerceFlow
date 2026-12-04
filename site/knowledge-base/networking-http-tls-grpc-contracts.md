# Сети, протоколы и эволюция контрактов: TCP/TLS 1.3, HTTP/2–3, Protobuf, gRPC и API Versioning

Конспект уровня **Senior** по сетевому стеку и проектированию устойчивых контрактов: TCP 3-way handshake и `TIME_WAIT` (стандартный HTTP-заголовок задержки перед повтором — сообщает клиенту точное окно ожидания при 429 Too Many Requests), TLS 1.3 (1-RTT), сравнение HTTP/1.1 vs HTTP/2 vs HTTP/3 (QUIC), бинарный формат Protobuf (TLV, Varint, ZigZag, `reserved`), gRPC Deadlines и Rich Errors (`google.rpc.Status` (единый стандарт ответа об ошибке (RFC 9457) — машиночитаемый JSON вместо произвольных строк)), а также эволюция REST/gRPC/Event-контрактов без синхронного релиза клиентов.

## 1. TCP, TLS 1.3 и эволюция HTTP/1.1 → HTTP/2 → HTTP/3

- **TCP:** 3-way handshake (`SYN → SYN-ACK → ACK`, 1 RTT), Slow Start (окно CWND растёт постепенно), `Keep-Alive` переиспользует сокеты, а массовое закрытие коротких соединений оставляет тысячи сокетов в `TIME_WAIT` (Socket Exhaustion).
- **TLS 1.3:** сократил рукопожатие с 2 RTT (TLS 1.2) до **1 RTT** (и 0-RTT для повторных сессий, но 0-RTT уязвим к replay-атакам — нельзя для мутаций!).

| Протокол | Транспорт | Мультиплексирование | Head-of-Line (HoL) Blocking | Где применяем |
| --- | --- | --- | --- | --- |
| **HTTP/1.1** | TCP | Нет (нужно 6+ соединений или pipelining). | На уровне HTTP-запросов. | Legacy-интеграции, простые вебхуки. |
| **HTTP/2** | TCP | Да: множество бинарных стримов в одном TCP-соединении + сжатие заголовков HPACK. | Исчез на уровне HTTP, но **остался на уровне TCP** (потеря 1 TCP-пакета тормозит все стримы). | Внутренний **gRPC (h2c)** между микросервисами (`:8081`), внешний Ingress. |
| **HTTP/3 (QUIC)** | UDP | Независимые стримы внутри QUIC + встроенный TLS 1.3 (1 RTT на всё). | **Нет TCP HoL Blocking** + миграция соединения при смене Wi-Fi ↔ LTE. | Мобильные клиенты (iOS), CDN, нестабильные сети. |

## 2. Protobuf Wire Format и gRPC

- **Почему Protobuf компактнее и быстрее JSON:** поля передаются не по строковым именам, а как **TLV (Tag–Length–Value)**, где Tag = `(field_number << 3) | wire_type`. Малые числа кодируются через **Varint** (1–2 байта вместо 4–8), отрицательные `sint32`/`sint64` — через **ZigZag** (чтобы `-1` занимал 1 байт, а не 10).
- **Критичное правило эволюции `.proto`:**
  - Никогда не меняйте номер существующего поля и не переиспользуйте удалённые номера/имена — объявляйте их через `reserved`!
  - Для отличия «поле не передано» от дефолтного `0`/`""` в `proto3` используйте `optional` или обёртки.

```protobuf
message QuoteItem {
  reserved 4;
  reserved "legacy_discount";

  string product_id = 1;
  Money unit_price = 2;
  int32 quantity = 3;
  optional string promo_code = 5;
}
```

- **gRPC Deadlines (Propagation):** клиент передаёт оставшийся бюджет времени (`Deadline`), который автоматически убывает по всей цепочке (`Storefront → Order → Catalog`). Если бюджет вышел — отменяются все дочерние вызовы (`StatusCode.DeadlineExceeded`), освобождая потоки и БД.
- **gRPC Rich Errors (`google.rpc.Status`):** вместо голого `FailedPrecondition` в трейлерах передаются типизированные детали (`ErrorInfo`, `BadRequest`, `PreconditionFailure`), которые BFF маппит в RFC 9457 `ProblemDetails` строго по белому списку (не выпуская внутренние детали наружу).

## 3. Эволюция API и контрактов без синхронного релиза

| Тип совместимости | Правило | Пример |
| --- | --- | --- |
| **Backward compatible** (Новый сервер понимает старого клиента) | Добавлять только **опциональные** поля с дефолтами; не удалять и не переименовывать существующие. | Добавили `optional string promo_code` в запрос Checkout. |
| **Forward compatible** (Старый клиент понимает нового сервера) | Клиент обязан игнорировать неизвестные JSON/Protobuf-поля и неизвестные значения `enum`. | Сервер добавил новый статус сделки — старый iOS-клиент не падает при десериализации. |
| **Breaking change** | Выносится в новую версию маршрута (`/api/web/v2/...`) или новый gRPC-пакет (`v2`), а старая версия получает заголовок `Deprecation` + `Sunset`. | Смена структуры ответа или типа поля `price` с `double` на `Money { units, nanos, currency }`. |

- **REST vs gRPC vs GraphQL:** наружу к браузеру и iOS — версионированный **REST/JSON** (кэширование HTTP/ETag, простота отладки, прокси); внутри кластера между .NET-сервисами — **gRPC h2c** (строгий контракт, дедлайны, минимальная сериализация); GraphQL оправдан, когда десятки разных фронтов строят произвольные выборки по сложному графу.

## 4. Как это выглядит в БД и контрактах (пример строк)

Таблица `api_contract_registry` (пример контроля версий и политики `Sunset` между сервисами):

| contract_name | protocol | version | compatibility | sunset_date | owner_service |
| --- | --- | --- | --- | --- | --- |
| `catalog.CatalogRead` | `gRPC / HTTP2` | `v1` | `Full (reserved)` | `NULL` | `Catalog` |
| `storefront.web.orders` | `REST / JSON` | `v1` | `Deprecated` | `2026-12-31` | `Storefront` |
| `storefront.web.orders` | `REST / JSON` | `v2` | `Active (Checkout v2)` | `NULL` | `Storefront` |

## 5. Код в проекте ProductsFlow

- [`backend/libs/ProductsFlow.Contracts.Grpc/Proto/money.proto`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Contracts.Grpc/Proto/money.proto) — общий бинарный контракт `Money` для межсервисных вызовов.
- [`backend/services/Catalog/src/Core/ProductsFlow.Catalog.Contracts/Grpc/catalog_read.proto`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Core/ProductsFlow.Catalog.Contracts/Grpc/catalog_read.proto) — реальный gRPC-контракт чтения каталога и пакетных котировок `GetCheckoutQuotesBatch`.
- [`backend/libs/ProductsFlow.Contracts.Grpc/GrpcRichStatus.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Contracts.Grpc/GrpcRichStatus.cs) — упаковка и разбор `google.rpc.Status` (Rich Errors) для gRPC.
- [`backend/libs/ProductsFlow.Order.Contracts/Grpc/order_customer.proto`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Order.Contracts/Grpc/order_customer.proto) — gRPC-контракт Order API для Storefront.
- [`backend/libs/ProductsFlow.Observability/Hardening/HttpCacheHeaders.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Observability/Hardening/HttpCacheHeaders.cs) — HTTP-кэширование, `ETag` и `Vary`.

## 6. Развёрнутый рассказ для интервью (~5 минут)

> **1. Транспорт: от TCP и TLS 1.3 до HTTP/2 и HTTP/3 (~1 мин).**
> «Понимание сетевого стека помогает избегать скрытых бутылочных горлышек в микросервисах. Каждый новый TCP-сокет стоит 1 RTT на 3-way handshake, плюс ещё 1 RTT на TLS 1.3 — поэтому создание `new HttpClient()` на каждый запрос убивает latency и забивает ОС сокетами в `TIME_WAIT`. HTTP/2 решает проблему параллелизма, мультиплексируя тысячи бинарных стримов в одном TCP-соединении, но сохраняет **TCP Head-of-Line Blocking**: потеря одного пакета на уровне ядра стопорит все стримы внутри сокета. HTTP/3 поверх QUIC (UDP) убирает эту проблему и бесшовно переживает переключение Wi-Fi/LTE на мобильных клиентах, а внутри дата-центра с чистой сетью стандартом остаётся HTTP/2 (h2c) для gRPC».
>
> **2. Почему внутри gRPC + Protobuf, а снаружи REST (~1.5 мин).**
> «В ProductsFlow и лизинговой ERP мы осознанно разделили протоколы по границе BFF. Снаружи для Web SPA и iOS работает версионированный REST/JSON с HTTP-кэшированием (`ETag` (тег версии ресурса HTTP — позволяет клиенту слать If-None-Match и получать лёгкий 304 Not Modified без повторной передачи JSON)/`304 Not Modified`) и понятными ошибками RFC 9457 `ProblemDetails`. Внутри кластера между Storefront, Order и Catalog ходит **gRPC поверх HTTP/2** на выделенный внутренний порт `:8081`. Protobuf кодирует поля через бинарный TLV и Varint, что в разы компактнее JSON и снимает нагрузку с сериализации и GC. Плюс gRPC даёт два killer-механизма для highload: сквозной проброс **Deadlines** по цепочке вызовов (Order не продолжит мучить Catalog, если Storefront уже отменил запрос) и **Rich Errors** (`google.rpc.Status`), которые мы в Storefront переводим в HTTP-коды строго по белому списку».
>
> **3. Подводный камень gRPC в Kubernetes (~1 мин).**
> «Классическая грабля при выкатке gRPC в Kubernetes — стандартный `ClusterIP` работает на L4 и балансирует только открытие TCP-соединения. Так как HTTP/2 держит одно долгоживущее соединение, весь трафик залипает на одном единственном Pod. Мы решаем это либо клиентской балансировкой Round-Robin поверх Headless Service (`clusterIP: None`), либо L7-балансировщиком вроде Envoy / Service Mesh, который распределяет каждый отдельный HTTP/2-стрим по всем репликам».
>
> **4. Эволюция контрактов без синхронных релизов (~1.5 мин).**
> «В продакшене старые и новые реплики (а также старые версии iOS-приложения) всегда живут одновременно. Поэтому любая правка контракта обязана сохранять обратную и прямую совместимость: добавляем только опциональные поля, клиенты обязаны игнорировать незнакомые поля и неизвестные значения `enum`, а в `.proto` удалённые номера и имена полей навсегда закрепляем директивой `reserved`, чтобы через год другой разработчик не сломал десериализацию. Если изменение ломающее (например, смена формата цены или Checkout v1 → v2), поднимаем новую версию маршрута/пакета, а старой выставляем заголовки `Deprecation` и `Sunset` с понятным окном миграции».

## 7. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `TIME_WAIT` и `HttpClient` | «Как `IHttpClientFactory` решает проблему `Socket Exhaustion` и смены DNS?» | Переиспользует пул `SocketsHttpHandler` и ротирует обработчики по `PooledConnectionLifetime` (по умолчанию 2 мин), не держа вечных сокетов со старым DNS. |
| `google.rpc.Status` (Rich Errors) | «Почему нельзя пробрасывать внутреннюю ошибку gRPC напрямую клиенту?» | Риск утечки внутренних деталей (имена таблиц, SQL, стектрейсы, внутренние URL). На BFF работает белый список маппинга доменных кодов в RFC 9457 `ProblemDetails`. |
| gRPC Deadlines | «Чем `Deadline` в gRPC отличается от локального `HttpClient.Timeout`?» | `Deadline` — это абсолютная временная метка (или оставшийся бюджет), передаваемая в заголовке `grpc-timeout` вниз по всей цепочке сервисов, чтобы сервер сам прекратил бесполезную работу, когда клиент уже не ждёт. |
| Эволюция событий Kafka | «Как обеспечить совместимость схем в асинхронных событиях?» | Schema Registry (Backward/Forward/Full compatibility) либо версионирование топиков (`v1` → `v2`) и паттерн **Upcasting** при чтении старых событий Event Store. Подробнее → `databases-postgresql-vacuum-sharding-mssql.md`. |
| HTTP `ETag` / `304` | «Как `ETag` экономит трафик и когда использовать слабый `W/` ETag?» | Клиент шлёт `If-None-Match`; если версия карточки не менялась, сервер возвращает пустой `304 Not Modified`. Сильный ETag гарантирует побайтовое совпадение (нужен для `If-Match` и оптимистической записи), слабый `W/` — семантическую эквивалентность. |
