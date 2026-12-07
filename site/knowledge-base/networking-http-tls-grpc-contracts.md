# Сети, протоколы и эволюция контрактов: TCP/TLS 1.3, HTTP/2-3, Protobuf, gRPC и API Versioning

Конспект уровня **Senior** по сетевому стеку и проектированию устойчивых контрактов: TCP 3-way handshake и `TIME_WAIT` (состояние TCP-сокета после закрытия соединения, пока ядро ОС ждёт запоздавшие пакеты), TLS 1.3 (1-RTT), сравнение HTTP/1.1, HTTP/2 и HTTP/3 (QUIC), бинарный формат Protobuf (TLV, Varint, ZigZag, `reserved`), gRPC Deadlines и Rich Errors (`google.rpc.Status`: типизированный контракт ошибок gRPC, который BFF переводит в стандартный RFC 9457 `ProblemDetails`), а также эволюция REST, gRPC и Event-контрактов без синхронного релиза клиентов.

## 1. TCP, TLS 1.3 и эволюция от HTTP/1.1 к HTTP/2 и HTTP/3

При открытии нового TCP-соединения клиент и сервер тратят 1 RTT на 3-way handshake (`SYN`, `SYN-ACK`, `ACK`), после чего включается Slow Start (окно CWND растёт постепенно). Механизм `Keep-Alive` переиспользует открытые сокеты, а массовое закрытие коротких соединений оставляет тысячи сокетов в состоянии `TIME_WAIT` и вызывает Socket Exhaustion.

Протокол TLS 1.3 сократил рукопожатие с 2 RTT (как в TLS 1.2) до **1 RTT**. Для повторных сессий существует режим 0-RTT, но он уязвим к replay-атакам, поэтому его нельзя включать для мутирующих запросов.

| Протокол | Транспорт | Мультиплексирование | Head-of-Line (HoL) Blocking | Где применяем |
| --- | --- | --- | --- | --- |
| **HTTP/1.1** | TCP | Нет (нужно 6+ соединений или pipelining). | На уровне HTTP-запросов. | Legacy-интеграции, простые вебхуки. |
| **HTTP/2** | TCP | Да: множество бинарных стримов в одном TCP-соединении и сжатие заголовков HPACK. | Исчез на уровне HTTP, но **остался на уровне TCP** (потеря 1 TCP-пакета тормозит все стримы). | Внутренний **gRPC (h2c)** между микросервисами (`:8081`), внешний Ingress. |
| **HTTP/3 (QUIC)** | UDP | Независимые стримы внутри QUIC и встроенный TLS 1.3 (1 RTT на всё). | **Нет TCP HoL Blocking**, плюс миграция соединения при смене Wi-Fi и LTE. | Мобильные клиенты (iOS), CDN, нестабильные сети. |

## 2. Protobuf Wire Format и gRPC

Protobuf компактнее и быстрее JSON, потому что передаёт поля в формате **TLV (Tag-Length-Value)** вместо строковых имён. Тег вычисляется по формуле `Tag = (field_number << 3) | wire_type`. Малые числа кодируются через **Varint** (1-2 байта вместо 4-8), а отрицательные `sint32` и `sint64` используют **ZigZag**, чтобы `-1` занимал 1 байт вместо 10.

При эволюции `.proto` действуют два жёстких правила. Никогда не меняйте номер существующего поля и не переиспользуйте удалённые номера или имена, а фиксируйте их директивой `reserved`. В `proto3` помечайте опциональные поля ключевым словом `optional` (или используйте обёртки), чтобы отличать отсутствие поля от значений по умолчанию `0` и `""`.

```protobuf
message QuoteItem {
  // Закрепляем удалённый номер и имя, чтобы будущие правки не сломали старых клиентов.
  reserved 4;
  reserved "legacy_discount";

  // Номера 1..15 кодируются в 1 байт тега, поэтому их отдают самым частым полям.
  string product_id = 1;
  Money unit_price = 2;
  int32 quantity = 3;

  // Ключевое слово optional позволяет отличить отсутствие промокода от пустой строки.
  optional string promo_code = 5;
}
```

**gRPC Deadlines (Propagation).** Клиент передаёт оставшийся бюджет времени (`Deadline`), который автоматически убывает по всей цепочке сервисов (`Storefront`, `Order`, `Catalog`). Когда бюджет истекает, рантайм отменяет все дочерние вызовы со статусом `StatusCode.DeadlineExceeded` и освобождает потоки и соединения БД.

**gRPC Rich Errors (`google.rpc.Status`).** Вместо сухого кода `FailedPrecondition` сервер передаёт в трейлерах типизированные детали (`ErrorInfo`, `BadRequest`, `PreconditionFailure`). Слой BFF маппит их в RFC 9457 `ProblemDetails` строго по белому списку, не выпуская внутренние детали наружу.

> **Главная ошибка:** выкатывать gRPC за обычным Kubernetes `ClusterIP` (L4-балансировщиком) или переиспользовать удалённый номер поля в `.proto`. Поскольку HTTP/2 держит одно долгоживущее TCP-соединение, L4-балансировщик привяжет весь трафик к одному Pod, а переиспользование старого номера тега приведёт к тихому повреждению данных при десериализации на старых репликах. Для gRPC используйте L7-балансировку (Envoy / Service Mesh) или клиентский Round-Robin поверх Headless Service (`clusterIP: None`), а удалённые поля всегда закрывайте через `reserved`.

## 3. Эволюция API и контрактов без синхронного релиза

| Тип совместимости | Правило | Пример |
| --- | --- | --- |
| **Backward compatible** (Новый сервер понимает старого клиента) | Добавлять только **опциональные** поля со значениями по умолчанию. Не удалять и не переименовывать существующие поля. | Добавили `optional string promo_code` в запрос Checkout. |
| **Forward compatible** (Старый клиент понимает новый сервер) | Клиент обязан игнорировать неизвестные JSON и Protobuf-поля, а также неизвестные значения `enum`. | Сервер добавил новый статус сделки, а старый iOS-клиент продолжает работать без падения при десериализации. |
| **Breaking change** | Выносится в новую версию маршрута (`/api/web/v2/...`) или новый gRPC-пакет (`v2`). Старая версия получает заголовки `Deprecation` и `Sunset`. | Смена структуры ответа или типа поля `price` с `double` на `Money { units, nanos, currency }`. |

Выбор протокола зависит от границы сервиса. Наружу к браузеру и iOS отдают версионированный **REST/JSON** ради HTTP-кэширования (`ETag`), простой отладки и совместимости с прокси. Внутри кластера между .NET-сервисами работает **gRPC h2c** со строгими контрактами, дедлайнами и минимальной сериализацией. **GraphQL** оправдан, когда десятки разных фронтов строят произвольные выборки по сложному графу сущностей.

## 4. Как это выглядит в БД и контрактах (пример строк)

Таблица `api_contract_registry` показывает контроль версий и политики `Sunset` между сервисами:

| contract_name | protocol | version | compatibility | sunset_date | owner_service |
| --- | --- | --- | --- | --- | --- |
| `catalog.CatalogRead` | `gRPC / HTTP2` | `v1` | `Full (reserved)` | `NULL` | `Catalog` |
| `storefront.web.orders` | `REST / JSON` | `v1` | `Deprecated` | `2026-12-31` | `Storefront` |
| `storefront.web.orders` | `REST / JSON` | `v2` | `Active (Checkout v2)` | `NULL` | `Storefront` |

## 5. Код в проекте ProductsFlow

- [`backend/libs/ProductsFlow.Contracts.Grpc/Proto/money.proto`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Contracts.Grpc/Proto/money.proto): общий бинарный контракт `Money` для межсервисных вызовов.
- [`backend/services/Catalog/src/Core/ProductsFlow.Catalog.Contracts/Grpc/catalog_read.proto`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Core/ProductsFlow.Catalog.Contracts/Grpc/catalog_read.proto): реальный gRPC-контракт чтения каталога и пакетных котировок `GetCheckoutQuotesBatch`.
- [`backend/libs/ProductsFlow.Contracts.Grpc/GrpcRichStatus.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Contracts.Grpc/GrpcRichStatus.cs): упаковка и разбор `google.rpc.Status` (Rich Errors) для gRPC.
- [`backend/libs/ProductsFlow.Order.Contracts/Grpc/order_customer.proto`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Order.Contracts/Grpc/order_customer.proto): gRPC-контракт Order API для Storefront.
- [`backend/libs/ProductsFlow.Observability/Hardening/HttpCacheHeaders.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Observability/Hardening/HttpCacheHeaders.cs): HTTP-кэширование, `ETag` и `Vary`.

## 6. Развёрнутый рассказ для интервью (~5 минут)

> **1. Транспорт: от TCP и TLS 1.3 до HTTP/2 и HTTP/3 (~1 мин).**
> «Понимание сетевого стека помогает избегать скрытых узких мест в микросервисах. Каждый новый TCP-сокет стоит 1 RTT на 3-way handshake и ещё 1 RTT на TLS 1.3, поэтому создание `new HttpClient()` на каждый запрос разрушает latency и забивает ОС сокетами в состоянии `TIME_WAIT`. HTTP/2 решает проблему параллелизма, мультиплексируя тысячи бинарных стримов в одном TCP-соединении, но сохраняет **TCP Head-of-Line Blocking**: потеря одного пакета в ядре тормозит все стримы сокета. HTTP/3 поверх QUIC (UDP) убирает эту задержку и бесшовно переживает переключение Wi-Fi и LTE на мобильных клиентах, а внутри дата-центра с чистой сетью стандартом остаётся HTTP/2 (h2c) для gRPC».
>
> **2. Почему внутри gRPC + Protobuf, а снаружи REST (~1.5 мин).**
> «В ProductsFlow и лизинговой ERP мы разделили протоколы по границе BFF. Снаружи для Web SPA и iOS работает версионированный REST/JSON с HTTP-кэшированием (`ETag` (тег версии ресурса HTTP: позволяет клиенту слать `If-None-Match` и получать лёгкий `304 Not Modified` без повторной передачи JSON)) и понятными ошибками RFC 9457 `ProblemDetails`. Внутри кластера между Storefront, Order и Catalog ходит **gRPC поверх HTTP/2** на выделенный внутренний порт `:8081`. Protobuf кодирует поля через бинарный TLV и Varint, что компактнее JSON и снижает нагрузку на сериализацию и GC. Кроме того, gRPC даёт два сильных механизма для highload: сквозной проброс **Deadlines** по цепочке (Order прекратит запрос в Catalog, если Storefront уже отменил вызов) и **Rich Errors** (`google.rpc.Status`), которые Storefront маппит в HTTP-коды строго по белому списку».
>
> **3. Подводный камень gRPC в Kubernetes (~1 мин).**
> «Частая проблема при выкатке gRPC в Kubernetes связана со стандартным `ClusterIP`. Он работает на уровне L4 и балансирует только открытие TCP-соединения. Поскольку HTTP/2 держит одно долгоживущее соединение, весь трафик залипает на одном Pod. Мы решаем это либо клиентской балансировкой Round-Robin поверх Headless Service (`clusterIP: None`), либо L7-балансировщиком вроде Envoy или Service Mesh, который распределяет каждый отдельный HTTP/2-стрим по всем репликам».
>
> **4. Эволюция контрактов без синхронных релизов (~1.5 мин).**
> «В продакшене старые и новые реплики (как и старые версии iOS-приложения) всегда работают одновременно. Поэтому любая правка контракта сохраняет обратную и прямую совместимость. Мы добавляем только опциональные поля, клиенты игнорируют незнакомые поля и значения `enum`, а в `.proto` удалённые номера и имена полей навсегда закрепляются директивой `reserved`, чтобы через год другой разработчик не сломал десериализацию. При ломающем изменении (например при смене формата цены или переходе Checkout с v1 на v2) мы поднимаем новую версию маршрута или пакета, а старой выставляем заголовки `Deprecation` и `Sunset` с понятным окном миграции».

## 7. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `TIME_WAIT` и `HttpClient` | «Как `IHttpClientFactory` решает проблему `Socket Exhaustion` и смены DNS?» | Фабрика переиспользует пул `SocketsHttpHandler` и ротирует обработчики по `PooledConnectionLifetime` (по умолчанию 2 минуты), не удерживая вечных сокетов со старым DNS. |
| `google.rpc.Status` (Rich Errors) | «Почему нельзя пробрасывать внутреннюю ошибку gRPC напрямую клиенту?» | Это грозит утечкой внутренних деталей: имён таблиц, SQL, стектрейсов и внутренних URL. На BFF работает белый список маппинга доменных кодов в RFC 9457 `ProblemDetails`. |
| gRPC Deadlines | «Чем `Deadline` в gRPC отличается от локального `HttpClient.Timeout`?» | `Deadline` передаёт абсолютную отметку (или оставшийся бюджет) в заголовке `grpc-timeout` вниз по всей цепочке сервисов, чтобы сервер сам остановил бесполезную работу, когда клиент уже не ждёт. |
| Эволюция событий Kafka | «Как обеспечить совместимость схем в асинхронных событиях?» | Через Schema Registry (Backward, Forward или Full compatibility) либо версионированием топиков (`v1` на `v2`) и паттерном **Upcasting** при чтении старых событий Event Store. Подробнее в `databases-postgresql-vacuum-sharding-mssql.md`. |
| HTTP `ETag` / `304` | «Как `ETag` экономит трафик и когда использовать слабый `W/` ETag?» | Клиент шлёт `If-None-Match`, и если версия карточки не менялась, сервер возвращает пустой `304 Not Modified`. Сильный ETag гарантирует побайтовое совпадение (нужен для `If-Match` и оптимистической записи), а слабый `W/` подтверждает семантическую эквивалентность. |
