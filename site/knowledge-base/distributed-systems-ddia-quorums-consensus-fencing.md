# Теория распределённых систем (DDIA): CAP/PACELC, кворумы, Raft, Fencing Token и часы

Конспект уровня **Senior → Staff** по фундаменту распределённых систем (по мотивам *Designing Data-Intensive Applications*): честный смысл CAP и PACELC, кворумы `W + R > N`, консенсус Raft и Split-Brain, почему распределённой блокировки в Redis недостаточно без **Fencing Token**, Consistent Hashing, рассинхронизация часов (NTP/Clock Skew) и модели консистентности.

## 1. CAP и PACELC без мифов

- **Почему «выбери 2 из 3» в CAP — неточная формулировка:** сетевые разрывы (**P**, Partition) в распределённой системе **неизбежны** — от `P` отказаться нельзя. Реальный выбор происходит **в момент сетевого разделения**:
  - **CP (Consistency over Availability):** узел в меньшинстве отказывает в записи/чтении (`503`), чтобы не отдать устаревшие данные и не допустить Split-Brain (примеры: Raft/etcd, PostgreSQL Sync Quorum, ZooKeeper).
  - **AP (Availability over Consistency):** обе стороны продолжают принимать запросы, но данные расходятся и требуют последующего слияния (примеры: Cassandra/Dynamo с `W=1`, DNS, кэш-реплики).
- **PACELC (Дэниел Абади) — более точная модель:**
  - *If **P**artition → choose **A** or **C**;*
  - ***E**lse (в нормальном режиме без разрыва!) → choose **L**atency or **C**onsistency.*
  - Пример: PostgreSQL с асинхронной репликацией — это **PC/EL** (низкая задержка записи, но чтение с реплики может увидеть старую версию); синхронная репликация — **PC/EC** (платим сетевым RTT за строгую консистентность на каждой записи).

## 2. Кворумы (`W + R > N`), Raft и Split-Brain

- **Кворумное правило:** при `N` репликах, подтверждении записи от `W` узлов и чтении с `R` узлов пересечение гарантировано, если **`W + R > N`** (классика: `N=3, W=2, R=2`).
  - **Тонкость DDIA:** даже при `W + R > N` возможны краевые случаи без консенсуса (sloppy quorum, конкурентные записи с одинаковым timestamp, откат незавершённой записи) — строгую линеаризуемость даёт только протокол консенсуса.
- **Raft (консенсус для реплицированного лога — etcd, Kafka KRaft, CockroachDB):**
  - В любой момент есть максимум один **Leader** в текущем **Term** (эпохе).
  - Лидер рассылает Heartbeat; если Follower не слышит лидера `election_timeout`, он увеличивает `Term` и становится Candidate.
  - Лидером становится только узел, собравший **большинство голосов (`⌊N/2⌋ + 1`)** и имеющий самый свежий лог.
  - **Почему кластер всегда из нечётного числа узлов (3, 5, 7)?** Для `N=3` кворум = 2 (переживёт падение 1 узла); для `N=4` кворум = 3 (всё равно переживёт падение только 1 узла, но при сетевом делении 2-на-2 кластер полностью встанет!).

## 3. Почему Distributed Lock (Redlock) опасен и как работает Fencing Token

```
Client A                   Lock Service (Lease)            Storage / PostgreSQL
   |--- Acquire Lock ---------->|                                    |
   |<-- OK (token = 33) --------|                                    |
   |  [STOP-THE-WORLD GC PAUSE 15s! Lease истёк!]                    |
   |                            |<-- Acquire Lock --- Client B       |
   |                            |--- OK (token = 34) -> Client B     |
   |                            |                       |-- Write(token=34) -->| [OK, max_token=34]
   |  [Client A проснулся!]     |                                    |
   |---------------------------- Write(token=33) ------------------->| [REJECTED! 33 < 34]
```

- **Критика Мартина Клеппмана:** даже если блокировка в Redis/Redlock идеально выдана, клиент A может встать на **паузу GC**, перегрузиться по CPU (CFS Throttling) или задержать TCP-пакет в сети. Его lease истекает, клиент B получает блокировку и обновляет ресурс, а затем проснувшийся клиент A перезаписывает данные поверх B!
- **Решение — Fencing Token (монотонно растущий номер эпохи):** сервис блокировок (или БД) выдаёт с каждой арендой монотонно растущее число (`lease_token` / `version` / `epoch`). Хранилище (PostgreSQL/SQL Server) проверяет `WHERE lease_token = @my_token` (или `new_token > stored_token`) атомарно при записи и **отклоняет** запоздавший запрос от «зомби-клиента».

## 4. Время (Clock Skew), Consistent Hashing и модели консистентности

- **Часы на серверах врут:** `DateTime.UtcNow` (Wall Clock, синхронизируется по NTP) может **прыгнуть назад** при коррекции NTP!
  - Для измерения длительностей, таймаутов и lease используйте **монотонные часы** (`Stopwatch.GetTimestamp()` / `TimeProvider.GetTimestamp()`), а не разницу `DateTime.UtcNow`.
  - Для порядка событий в распределённой системе нельзя полагаться на «Last-Write-Wins по локальным часам клиента» — используйте версии агрегата, монотонные sequence БД, логические часы (Lamport / HLC) или offset партиции Kafka.
- **Consistent Hashing:** размещает шарды и ключи на хеш-кольце (`0..2³²-1`) с **виртуальными узлами (vnodes)**. При добавлении или падении 1 узла из `N` переезжает только **`~1/N` ключей**, а не почти 100%, как при `hash(key) % N`.
- **Иерархия моделей консистентности (от слабой к сильной):**
  1. **Eventual Consistency** — со временем реплики сойдутся (проекции каталога).
  2. **Read-Your-Own-Writes** — пользователь сразу видит *свои* правки (роутим его чтения на primary на 5 сек или передаём watermark версии).
  3. **Monotonic Reads** — время для клиента не идёт «назад» (липкая привязка к одной реплике).
  4. **Linearizability (Strong Consistency)** — система ведёт себя как единая копия данных (дорого по задержке, нужно для списания баланса и уникального резерва VIN).

## 5. Как это выглядит в БД (пример строк)

Таблица `outbox_messages` (PostgreSQL — практический **Fencing** через `lease_id` (идентификатор/срок временной аренды — суффикс _until чётко задаёт верхнюю границу времени владения пачкой) и `leased_until` в Leased Outbox: «зомби-воркер» после паузы GC не сможет отметить чужую запись как отправленную):

| id | aggregate_id | event_type | status | lease_id | fencing_epoch | leased_until |
| --- | --- | --- | --- | --- | --- | --- |
| `10401` | `7c1a…01` | `OrderConfirmed` | `Processing` | `pod-2#9f1` | `42` | `2026-04-02 10:30:30Z` |
| `10402` | `7c1a…02` | `OrderConfirmed` | `Published` | `pod-1#4a0` | `41` | `2026-04-02 10:29:55Z` |
| `10403` | `7c1a…03` | `PaymentFailed` | `Pending` | `NULL` | `0` | `NULL` |

## 6. Код в проекте ProductsFlow

- [`backend/libs/ProductsFlow.Kernel.Platform/Outbox/ILeasedOutbox.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Kernel.Platform/Outbox/ILeasedOutbox.cs) — контракт аренды и fencing-закрытия сообщений Outbox (защита от зомби-воркеров).
- [`backend/libs/ProductsFlow.Persistence.Postgres/Outbox/PostgresOutboxFactory.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Persistence.Postgres/Outbox/PostgresOutboxFactory.cs) — реализация конкурентного захвата пачек и проверки `lease_id` при подтверждении.
- [`backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.ReadModel.MongoDb/MongoInventoryReadModelStore.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.ReadModel.MongoDb/MongoInventoryReadModelStore.cs) — защита от out-of-order событий в Eventual Consistency Read-Model через monotonic version / watermark upsert.
- [`backend/tests/ProductsFlow.Infrastructure.IntegrationTests/EventStoreConcurrencyIntegrationTests.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/tests/ProductsFlow.Infrastructure.IntegrationTests/EventStoreConcurrencyIntegrationTests.cs) — проверка оптимистического fencing по `expected_version` при параллельной записи в Event Store.

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. CAP и PACELC в реальной архитектуре (~1 мин).**
> «В распределённых системах сетевой разрыв (Partition) не является опцией — он рано или поздно случается. Поэтому на практике мы всегда мыслим через PACELC: что делаем при разрыве (CP или AP) и за что платим в нормальном режиме (Latency или Consistency). В наших проектах эти режимы спокойно живут рядом в одной системе: для подтверждения заказа, списания денег и уникального резерва VIN мы выбираем строгую консистентность на primary PostgreSQL (CP), а для публичной витрины каталога и кэша в Redis — доступность и минимальную задержку (AP/EL) с eventual consistency и деградацией Fail-Open».
>
> **2. Кворумы и Raft (~1 мин).**
> «Когда нужна отказоустойчивая согласованность без единой точки отказа (etcd, Kafka KRaft, Patroni), работает консенсус вроде Raft и кворум `W + R > N`. Всегда разворачиваем нечётное число узлов — 3 или 5: 3 узла переживают отказ одного, 5 — двух, а чётные 4 узла не дают лишней отказоустойчивости и создают риск патовой ситуации 2-на-2 при сетевом сплите. Split-Brain предотвращается тем, что меньшая часть кластера не может набрать кворум и перестаёт принимать записи».
>
> **3. Distributed Locks и Fencing Token (~1 мин).**
> «Один из самых полезных инсайтов DDIA — почему нельзя слепо доверять распределённой блокировке вроде Redis `SET NX EX` или Redlock для защиты целостности данных. Любой процесс может замереть на паузе GC или CPU-троттлинге дольше TTL замка; второй воркер перехватит замок и обновит данные, а проснувшийся первый «зомби» перезапишет их поверх. Поэтому замок хорош только для экономии лишней работы (efficiency), а для корректности (correctness) нужен **Fencing Token** — проверка `lease_id` или монотонной версии прямо на стороне БД. Именно так устроен наш `ILeasedOutbox` (публикатор исходящих сообщений — Publisher читает пачку из Outbox и доставляет в брокер; префикс Leased в ILeasedOutbox означает работу по временной аренде без долгой SQL-транзакции) и `EventStore`: при коммите мы проверяем `WHERE id = @id AND lease_id = @lease_id` или `expected_version` (версия корзины — монотонный счётчик для оптимистической проверки, что состав корзины не изменился до Checkout)».
>
> **4. Ненадёжность часов и порядок событий (~1 мин).**
> «Вторая классическая ловушка — доверять `DateTime.UtcNow` для таймаутов или разрешения конфликтов. Настенные часы синхронизируются по NTP и могут прыгать как вперёд, так и назад. Поэтому для замера таймаутов, Circuit Breaker и lease-окон используем монотонные часы (`Stopwatch.GetTimestamp` / `TimeProvider` (абстракция времени в .NET 8+ — позволяет подменять реальные часы на FakeTimeProvider в юнит-тестах без Thread.Sleep)), а для порядка событий в асинхронной проекции — монотонный номер версии агрегата. Например, в `MongoInventoryReadModelStore.cs` мы применяем условный upsert по версии: если запоздалое старое событие пришло из Kafka позже нового, MongoDB его просто игнорирует».
>
> **5. Read-Your-Own-Writes и Consistent Hashing (~1 мин).**
> «Наконец, при масштабировании шардов и кэша мы используем Consistent Hashing с виртуальными узлами, чтобы при добавлении узла переезжала только `1/N` ключей, а для комфорта пользователя в системах с read-репликами и CQRS обеспечиваем **Read-Your-Own-Writes** — возвращая клиенту обновлённый объект прямо из ответа команды или кратковременно маршрутизируя его чтения на primary».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `Fencing Token` / Redlock | «Когда всё-таки допустимо использовать простой Redis `SET NX EX` без Fencing Token?» | Только для **efficiency** (чтобы два крон-воркера не делали одну и ту же идемпотентную работу по обновлению кэша), но **никогда** для correctness финансовых списаний. |
| `Read-Your-Own-Writes` | «Как обеспечить Read-Your-Own-Writes, если у тебя CQRS с проекцией в MongoDB/OpenSearch с лагом 300 мс?» | 1) Вернуть свежее состояние/версию прямо в ответе команды; 2) Поллинг/WebSocket по `expectedVersion`; 3) Временный fallback на Write-store, если `user_last_write_version > read_model_version`. |
| `Split-Brain` в PostgreSQL | «Как Patroni защищает PostgreSQL от двух одновременно пишущих primary?» | Через распределённый консенсус (etcd/Raft): старый primary при потере связи с etcd обязан сам перевести себя в read-only (demote), плюс на уровне сети/STONITH закрывается доступ. |
| `Consistent Hashing` | «Зачем на кольце Consistent Hashing нужны виртуальные узлы (vnodes)?» | Без vnodes 3–5 физических серверов распределяются по кольцу неравномерно (перекос нагрузки до ×3) и при падении 1 узла вся его нагрузка валится на одного соседа вместо равномерного размазывания по всем. |
| `2PC` vs `Saga` | «Почему в микросервисах почти не используют двухфазный коммит (2PC / XA)?» | 2PC — блокирующий протокол: при падении координатора после фазы Prepare участники держат блокировки строк БД бесконечно, что убивает доступность и пропускную способность. Подробнее → `saga-checkout-optimistic-concurrency.md`. |
