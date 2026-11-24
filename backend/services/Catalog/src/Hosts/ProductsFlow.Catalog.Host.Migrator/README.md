# ProductsFlow.Catalog.Host.Migrator — Памятка хоста (Kubernetes Pre-Deploy Job)

Выделенный консольный хост (CLI / Kubernetes Job) миграций схемы БД и административного обслуживания микросервиса `Catalog`. Запускается **до выкатки новых реплик API и воркеров** (в ArgoCD `PreSync` hook / `sync-wave: "0"`) с отдельными DDL-правами БД и завершает работу с кодом `0` после выполнения ровно одной команды.

---

## Структура хоста

```text
ProductsFlow.Catalog.Host.Migrator/
├── Program.cs                                             # Маршрутизация ровно 1 CLI-команды обслуживания с fail-fast проверкой
├── Inject.cs                                              # Изолированные DI-профили: PolyglotMigrator, StorageBootstrapper, SearchReindexMigrator, LegacyMigrator
└── ProductsFlow.Catalog.Host.Migrator.csproj              # Ссылки на SqlServer, ReadModel.Postgres, Storage, Search, Infrastructure
```

---

## Поддерживаемые команды CLI

| Команда | Что делает | Какие зависимости поднимает |
|---|---|---|
| **`--migrate`** (по умолчанию в K8s Job) | Применяет схему/миграции **обеих целевых БД**: MS SQL Server Write DB (`CatalogSqlServerDbContext`) и PostgreSQL Read-Model DB (`CatalogReadModelDbContext`). При флаге `CatalogMigrator:PersistenceProvider=PostgresLegacy` накатывает переходный `CatalogDbContext`. | Только `AddCatalogPolyglotMigrator()` (без MinIO, OpenSearch и RabbitMQ!). |
| **`--bootstrap-storage`** | Идемпотентно проверяет и создаёт приватный S3/MinIO-бакет изображений (`MinioProductImageStorage.EnsureBucketExistsAsync`). | Только `AddCatalogStorageBootstrapper()`. |
| **`--reindex-search`** | Выполняет **zero-downtime переиндексацию OpenSearch** через Alias Swap: `BeginReindexAsync()` → потоковое чтение активных владельцев и всех товаров из MS SQL Server (`AsNoTracking().AsAsyncEnumerable()`) → `IndexRebuildAsync(...)` → атомарный `CompleteReindexAsync()`. | Только `AddCatalogSearchReindexMigrator()` (SQL Server + OpenSearch без Redis). |
| **`--import-product-history`** | Однократный пакетный импорт legacy-товаров без истории Event Sourcing (`FOR UPDATE SKIP LOCKED`, переходный Postgres). | Только `AddCatalogMigrator(conn)`. |
| **`--rebuild-product-projections`** | Пересборка таблицы проекции из потока Event Sourcing (переходный Postgres). | Только `AddCatalogMigrator(conn)`. |

---

## Жёсткие правила хоста

1. **Принцип наименьших привилегий (DDL vs DML Separation):**
   - В Kubernetes `Host.Migrator` получает секрет `catalog-db-migrator-secret` с правами DDL (`CREATE/ALTER TABLE`, `CREATE INDEX`).
   - Рабочие поды `Host.Api` и воркеров получают отдельный секрет `catalog-db-runtime-secret` только с правами DML (`SELECT/INSERT/UPDATE/DELETE`) — даже при компрометации API атакующий не сможет выполнить `DROP TABLE`!
2. **Строго одна команда за запуск:** передача 0 или 2+ флагов немедленно завершает процесс исключением `ArgumentException` (fail-fast).
3. **Изолированные DI-профили под каждую команду:** при `--migrate` не требуются креды MinIO или OpenSearch, а при `--bootstrap-storage` не требуются строки подключения к SQL Server и PostgreSQL!
4. **Потоковая переиндексация без OOM:** в `--reindex-search` товары читаются из MS SQL Server через `db.Products.AsNoTracking().OrderBy(p => p.Id).AsAsyncEnumerable()` — **0 `ChangeTracker` и 0 выгрузки всей таблицы в `List<T>` в RAM**.

---

## Теоретическая основа хоста

### 1. Почему миграции БД и создание S3-бакетов вынесены в отдельный Kubernetes Job
Выполнение `Database.MigrateAsync()` и `EnsureBucketExistsAsync()` внутри `Host.Api/Program.cs` — один из самых частых источников аварий в продакшене:
- При rolling-update Kubernetes поднимает несколько новых подов API одновременно → параллельный запуск DDL-миграций приводит к гонкам блокировок метаданных и падению части подов.
- Если миграция занимает 90 секунд (например, создание индекса на большой таблице), `livenessProbe` убьёт под API по таймауту прямо посередине миграции!
- Выделенный `Job` (`helm/catalog/templates/job-migrator.yaml`) выполняется **ровно 1 раз** до обновления Deployment'ов (`argocd.argoproj.io/hook: PreSync`), имеет собственный `backoffLimit: 3` и `ttlSecondsAfterFinished: 600`.

### 2. Polyglot-миграция двух СУБД за один проход
При выкатках новых фич схема write-БД (MS SQL Server) и схема кросс-сервисной витрины (PostgreSQL Read-Model) должны эволюционировать согласованно. Команда `--migrate` последовательно применяет DDL обеих баз данных и завершается ненулевым кодом выхода при ошибке в любой из них, останавливая деплой до попадания живого трафика.

---

## Карта паттернов хоста

| Паттерн | Где реализован в коде | Зачем нужен |
|---|---|---|
| **Dedicated Pre-Deploy Migrator (K8s Job)** | `Program.cs` + `k8s/job-migrator.yaml` | Исключает гонки DDL при старте реплик и разделяет права DDL/DML. |
| **Command-Scoped DI Profiles** | [`Inject.cs`](Inject.cs) (`PolyglotMigrator`, `StorageBootstrapper`, `SearchReindexMigrator`) | Поднимает только нужные адаптеры для конкретной CLI-команды. |
| **Streaming Batch Reindex + Blue-Green Alias Swap** | `Program.cs` (`--reindex-search`) | Пересобирает индекс OpenSearch за константную память без единой секунды даунтайма поиска. |

---

## Конструкции C# и внутреннее устройство .NET в этом хосте

1. **`await foreach` по `IQueryable<T>.AsNoTracking().AsAsyncEnumerable()`:** EF Core потоково читает строки из сетевого буфера `SqlDataReader`, не накапливая десятки тысяч записей в `ChangeTracker` и не выгружая всю таблицу в управляемую кучу.
2. **Минимальный базовый образ `mcr.microsoft.com/dotnet/runtime:10.0`:** без ASP.NET Core (меньше поверхность атаки, быстрее pull образа в Kubernetes PreSync Job).
3. **`ValidateOnStart()` для выбранного профиля:** неверная строка подключения или отсутствующий ключ MinIO отлавливаются мгновенно до начала мутаций.

---

## Антипаттерны, которые мы рассмотрели и осознанно НЕ взяли

| Антипаттерн | В чём скрытая опасность | Что используем вместо него |
|---|---|---|
| **`Database.MigrateAsync()` при старте `Host.Api` / воркеров** | Гонка DDL-блокировок, убийство подов по `livenessProbe` и выдача DDL-прав публичному API. | Выделенный `Host.Migrator` (Pre-Deploy K8s Job) + отдельные DDL/DML секреты. |
| **Вызов `EnsureBucketExistsAsync()` на каждом `PUT /image`** | Лишний сетевой запрос к MinIO и гонки создания бакета на горячем пути API. | Однократная команда `--bootstrap-storage` из `Host.Migrator`. |
| **`await db.Products.ToListAsync()` при переиндексации OpenSearch** | Выгрузка 500 000 товаров в `List<T>` приводит к `OOMKilled` при лимите 384 MiB памяти Job. | Потоковое чтение `AsNoTracking().AsAsyncEnumerable()`. |
| **Регистрация всех зависимостей сразу для любой CLI-команды** | `--migrate` падал бы с ошибкой валидации опций MinIO/OpenSearch, если они не заданы в Job. | Раздельные методы регистрации в [`Inject.cs`](Inject.cs) под каждую команду. |
