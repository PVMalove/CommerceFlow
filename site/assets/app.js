(function () {
  const GITHUB_BLOB_BASE = "https://github.com/PVMalove/CommerceFlow/blob/main/";
  const siteAssets = new URL(".", document.currentScript.src);

  const CHAPTERS = [
    // Group 1: C# & .NET 10 (01–08: от базы языка и ASP.NET Core к CLR, потокам, Linux и профилированию)
    { id: "index", num: "01", href: "index.html", group: "dotnet", title: "Обзор и карта платформы" },
    { id: "csharp-fundamentals", num: "02", href: "csharp-fundamentals.html", group: "dotnet", title: "Язык C# 13/14 и типовая система" },
    { id: "csharp-linq-collections-generics", num: "03", href: "csharp-linq-collections-generics.html", group: "dotnet", title: "Коллекции, Generics, LINQ, JSON" },
    { id: "aspnet-di-middleware", num: "04", href: "aspnet-di-middleware.html", group: "dotnet", title: "ASP.NET Core 10, DI и Hardening" },
    { id: "dotnet-runtime-async", num: "05", href: "dotnet-runtime-async.html", group: "dotnet", title: "CLR, Память, GC и async/await" },
    { id: "concurrency-multithreading-dotnet", num: "06", href: "concurrency-multithreading-dotnet.html", group: "dotnet", title: "Многопоточность и Lock-Free" },
    { id: "linux-os-internals", num: "07", href: "linux-os-internals.html", group: "dotnet", title: "Linux, Контейнеры, Kestrel, Channels" },
    { id: "profiling-diagnostics", num: "08", href: "profiling-diagnostics.html", group: "dotnet", title: "Профилирование и диагностика .NET" },

    // Group 2: Databases & Storage (09–14: SQL → MS SQL → Redis → MongoDB → Поиск/S3 → Шардирование)
    { id: "databases-sql", num: "09", href: "databases-sql.html", group: "storage", title: "PostgreSQL 18, SQL, EF Core, Dapper" },
    { id: "mssql-deep-dive", num: "10", href: "mssql-deep-dive.html", group: "storage", title: "MS SQL Server: RCSI, READPAST, ES" },
    { id: "redis-deep-dive", num: "11", href: "redis-deep-dive.html", group: "storage", title: "Redis 8.2: Eviction, AOF/RDB, Cache" },
    { id: "mongodb-deep-dive", num: "12", href: "mongodb-deep-dive.html", group: "storage", title: "MongoDB: BSON, WiredTiger, Upsert" },
    { id: "nosql-search-storage", num: "13", href: "nosql-search-storage.html", group: "storage", title: "OpenSearch, MinIO S3 и выбор БД" },
    { id: "database-sharding", num: "14", href: "database-sharding.html", group: "storage", title: "Партиции, шарды и реплики" },

    // Group 3: Architecture, DDD & Messaging (15–23: SOLID → Clean Arch → DDD → DDIA → Messaging → Брокеры → Саги)
    { id: "patterns-solid", num: "15", href: "patterns-solid.html", group: "arch", title: "SOLID и Паттерны GoF в проекте" },
    { id: "architecture", num: "16", href: "architecture.html", group: "arch", title: "Чистая архитектура и Bulkhead" },
    { id: "ddd-cqrs-es", num: "17", href: "ddd-cqrs-es.html", group: "arch", title: "DDD, CQRS и Event Sourcing" },
    { id: "distributed-systems-ddia", num: "18", href: "distributed-systems-ddia.html", group: "arch", title: "Распределённые системы (DDIA)" },
    { id: "messaging-sagas", num: "19", href: "messaging-sagas.html", group: "arch", title: "Dual-Write, Outbox/Inbox и Saga" },
    { id: "rabbitmq-deep-dive", num: "20", href: "rabbitmq-deep-dive.html", group: "arch", title: "RabbitMQ 4.1: AMQP, Confirms, DLQ" },
    { id: "kafka-deep-dive", num: "21", href: "kafka-deep-dive.html", group: "arch", title: "Apache Kafka: Партиции, ISR, DLT" },
    { id: "masstransit-deep-dive", num: "22", href: "masstransit-deep-dive.html", group: "arch", title: "MassTransit: State Machine и Саги" },
    { id: "saga-visualizer", num: "23", href: "saga-visualizer.html", group: "arch", title: "Визуализатор Saga и Checkout" },

    // Group 4: Networking, Security, Ops & Highload (24–34: Сети → API → Security → BFF → Тесты → CI/CD → OTel → Highload → k6 → Кейсы)
    { id: "networking-protocols-grpc", num: "24", href: "networking-protocols-grpc.html", group: "systems", title: "Сети, TCP/TLS, HTTP/2–3 и gRPC" },
    { id: "api-design-contracts", num: "25", href: "api-design-contracts.html", group: "systems", title: "API Design и Эволюция контрактов" },
    { id: "security-auth-cryptography", num: "26", href: "security-auth-cryptography.html", group: "systems", title: "Безопасность, Криптография, OIDC" },
    { id: "storefront-auth", num: "27", href: "storefront-auth.html", group: "systems", title: "Storefront (BFF), PKCE, AES-GCM" },
    { id: "testing-practice", num: "28", href: "testing-practice.html", group: "systems", title: "Тестирование, Guardrails и Квиз" },
    { id: "cicd-k8s-gitops", num: "29", href: "cicd-k8s-gitops.html", group: "systems", title: "Docker, K8s, Helm, ArgoCD, CI/CD" },
    { id: "observability-devops", num: "30", href: "observability-devops.html", group: "systems", title: "Observability: OTel, RED/USE, SLO" },
    { id: "storage-resilience", num: "31", href: "storage-resilience.html", group: "systems", title: "Outbox, Inbox, autovacuum и кэш" },
    { id: "highload-p0-p4", num: "32", href: "highload-p0-p4.html", group: "systems", title: "Highload P0–P4: Кэш, БД, Resilience" },
    { id: "k6-load-testing", num: "33", href: "k6-load-testing.html", group: "systems", title: "Практика k6: JWT, пул IP и checkout" },
    { id: "deeper-theory", num: "34", href: "deeper-theory.html", group: "systems", title: "Углублённый курс и статьи Habr" },

    // Group 5: Interview Preparation (35–47: от глоссария и плана → к теории, практике, SD, Staff и финальному симулятору)
    { id: "glossary", num: "35", href: "glossary.html", group: "interview", title: "Инженерный глоссарий A–Z (85)" },
    { id: "study-plan-14days", num: "36", href: "study-plan-14days.html", group: "interview", title: "План подготовки за 14 дней" },
    { id: "interview-theory", num: "37", href: "interview-theory.html", group: "interview", title: "Теория по крючкам и SVG-схемы" },
    { id: "interview-qa", num: "38", href: "interview-qa.html", group: "interview", title: "Банк вопросов (48 Q&A)" },
    { id: "livecoding-sql-csharp", num: "39", href: "livecoding-sql-csharp.html", group: "interview", title: "Live-coding: 10 SQL + 8 C# задач" },
    { id: "algorithms-backend-csharp", num: "40", href: "algorithms-backend-csharp.html", group: "interview", title: "Алгоритмы Backend на C# 13 (10)" },
    { id: "interview-livecoding", num: "41", href: "interview-livecoding.html", group: "interview", title: "Code Review, Инциденты, Экзамен" },
    { id: "interview-leasing", num: "42", href: "interview-leasing.html", group: "interview", title: "Мой опыт и лизинговый кейс" },
    { id: "interview-system-design", num: "43", href: "interview-system-design.html", group: "interview", title: "System Design и Pitch проекта" },
    { id: "sd-calculator", num: "44", href: "sd-calculator.html", group: "interview", title: "Калькулятор System Design" },
    { id: "interview-behavioral-leadership", num: "45", href: "interview-behavioral-leadership.html", group: "interview", title: "Behavioral, Staff раунд и RFC" },
    { id: "interview-cheatsheet", num: "46", href: "interview-cheatsheet.html", group: "interview", title: "Шпаргалка «30 мин» + Печать PDF" },
    { id: "interview-simulator", num: "47", href: "interview-simulator.html", group: "interview", title: "Симулятор 45-мин собеседования" },

    // Group 6: TechCertify.pro Track (T0–T7: сжатый спринт от C# к Ops + разбор Попытки 1)
    { id: "techcertify-interview", num: "T0", href: "techcertify-interview.html", group: "techcertify", title: "TechCertify.pro: Хаб и Кейсы" },
    { id: "tc-dotnet-clr", num: "T1", href: "tc-dotnet-clr.html", group: "techcertify", title: "C#, CLR, GC, Коллекции и DI" },
    { id: "tc-async-concurrency", num: "T2", href: "tc-async-concurrency.html", group: "techcertify", title: "Async, Параллелизм + 5 SVG" },
    { id: "tc-databases-sql", num: "T3", href: "tc-databases-sql.html", group: "techcertify", title: "БД, SQL, N+1, EF Core, Mongo" },
    { id: "tc-messaging-sagas", num: "T4", href: "tc-messaging-sagas.html", group: "techcertify", title: "Outbox/Inbox, Kafka, Rabbit, Saga" },
    { id: "tc-resilience-security", num: "T5", href: "tc-resilience-security.html", group: "techcertify", title: "Redis, Resilience, gRPC, Security" },
    { id: "tc-ops-testing-project", num: "T6", href: "tc-ops-testing-project.html", group: "techcertify", title: "Тесты, K8s, Big-O и Аудит" },
    { id: "tc-attempt1-review", num: "T7", href: "tc-attempt1-review.html", group: "techcertify", title: "Разбор Попытки 1 + практика Reserve" },

    // Group 7: Knowledge Base (База знаний — 35 конспектов по порядку от лёгкого к сложному K1 → K35)
    { id: "knowledge-base", num: "KB", href: "knowledge-base.html", group: "knowledge", title: "База знаний: маршрут K1 → K35" },
    { id: "learn-harness", num: "LH", href: "learn-harness.html", group: "knowledge", title: "LearnHarness: Граф и Тренажёр" },
    { id: "naming-glossary", num: "NM", href: "naming-glossary.html", group: "knowledge", title: "Словарь имён и переменных (76)" },
    { id: "kb-csharp-basics", num: "K1", href: "kb-csharp-oop-types-collections-linq.html", group: "knowledge", title: "C#: типы, ООП, коллекции, LINQ" },
    { id: "kb-csharp-strings-gc", num: "K2", href: "kb-csharp-strings-exceptions-idisposable-gc-basics.html", group: "knowledge", title: "Строки, исключения, IDisposable, GC" },
    { id: "kb-csharp-delegates", num: "K3", href: "kb-csharp-delegates-events-lambdas-yield-patterns.html", group: "knowledge", title: "Делегаты, event, yield, NRT, Patterns" },
    { id: "kb-http-rest-basics", num: "K4", href: "kb-http-rest-json-auth-basics.html", group: "knowledge", title: "HTTP/REST, JSON, CORS, Cookies vs JWT" },
    { id: "kb-aspnet-basics", num: "K5", href: "kb-aspnet-core-di-middleware-rest-efcore.html", group: "knowledge", title: "ASP.NET Core: DI, Middleware, EF" },
    { id: "kb-git-docker-linux", num: "K6", href: "kb-git-docker-linux-cli-basics.html", group: "knowledge", title: "Git, Multi-Stage Docker, Linux CLI" },
    { id: "kb-sql-fundamentals", num: "K7", href: "kb-sql-fundamentals-joins-indexes-transactions.html", group: "knowledge", title: "SQL: JOIN, B-Tree, ACID, EXPLAIN" },
    { id: "kb-efcore-deep", num: "K8", href: "kb-efcore-deep-dive-migrations-concurrency-dapper.html", group: "knowledge", title: "EF Core 10, Infrastructure, Outbox, Dapper" },
    { id: "kb-di-lifetimes", num: "K9", href: "kb-dotnet-di-lifetimes-scope-pooling-practice.html", group: "knowledge", title: "Жизненные циклы DI, Pooling и ScopeFactory" },
    { id: "kb-patterns-solid", num: "K10", href: "kb-patterns-solid-testing-git-basics.html", group: "knowledge", title: "SOLID, GoF-паттерны, xUnit, Testcontainers" },
    { id: "kb-aspnet-ops", num: "K11", href: "kb-aspnet-configuration-options-logging-background-services.html", group: "knowledge", title: "Options, BackgroundService, HttpClient" },
    { id: "kb-multithreading", num: "K12", href: "kb-dotnet-multithreading-primitives-channels-parallel.html", group: "knowledge", title: "Memory Model, Interlocked, Channels" },
    { id: "kb-algorithms", num: "K13", href: "kb-algorithms-data-structures-backend-csharp.html", group: "knowledge", title: "Алгоритмы Backend C#: LRU, Heap, Keyset" },
    { id: "kb-gc-memory", num: "K14", href: "kb-dotnet-gc-datas-loh-poh-span.html", group: "knowledge", title: "Server GC, DATAS, LOH/POH, Span" },
    { id: "kb-async-dotnet9", num: "K15", href: "kb-async-await-dotnet9.html", group: "knowledge", title: "async/await в .NET 9 (5 SVG)" },
    { id: "kb-concurrency", num: "K16", href: "kb-dotnet-concurrency-starvation-lock-valuetask.html", group: "knowledge", title: "ThreadPool, lock vs SemaphoreSlim" },
    { id: "kb-profiling", num: "K17", href: "kb-profiling-diagnostics-dotnet-linux-k8s.html", group: "knowledge", title: "dotnet-trace/dump, cgroups v2, OOM 137" },
    { id: "kb-networking-grpc", num: "K18", href: "kb-networking-http-tls-grpc-contracts.html", group: "knowledge", title: "TCP/TLS, HTTP/2/3, gRPC и контракты" },
    { id: "kb-security-crypto", num: "K19", href: "kb-security-cryptography-owasp-jwt-jwks.html", group: "knowledge", title: "AES-GCM, HMAC, JWT/JWKS, OWASP Top-10" },
    { id: "kb-security", num: "K20", href: "kb-security-keycloak-token-exchange-middleware.html", group: "knowledge", title: "Keycloak RFC 8693 и Middleware" },
    { id: "kb-sql-dbs", num: "K21", href: "kb-databases-postgresql-vacuum-sharding-mssql.html", group: "knowledge", title: "PG VACUUM/Партиции и MS SQL N+1/ES" },
    { id: "kb-mongodb", num: "K22", href: "kb-mongodb-nosql-sharding-replication.html", group: "knowledge", title: "MongoDB: BSON, WiredTiger, Sharding" },
    { id: "kb-ddia", num: "K23", href: "kb-distributed-systems-ddia-quorums-consensus-fencing.html", group: "knowledge", title: "DDIA: CAP/PACELC, Raft, Fencing Token" },
    { id: "kb-brokers", num: "K24", href: "kb-outbox-inbox-idempotency-brokers.html", group: "knowledge", title: "Kafka, RabbitMQ, Leased Outbox, Inbox" },
    { id: "kb-saga-checkout", num: "K25", href: "kb-saga-checkout-optimistic-concurrency.html", group: "knowledge", title: "Saga, 3-фазный Checkout и OCC (4 SVG)" },
    { id: "kb-resilience", num: "K26", href: "kb-resilience-rate-limiter-bulkhead-circuit-breaker.html", group: "knowledge", title: "Rate Limiter, Bulkhead, CB (3 SVG)" },
    { id: "kb-observability", num: "K27", href: "kb-observability-opentelemetry-grafana-stack.html", group: "knowledge", title: "OpenTelemetry, Loki, Tempo, Prometheus" },
    { id: "kb-platform", num: "K28", href: "kb-ddd-grpc-redis-testing-cicd.html", group: "knowledge", title: "DDD, gRPC K8s, Redis, Testcontainers" },
    { id: "kb-migration", num: "K29", href: "kb-migration-strangler-fig-shadow-run.html", group: "knowledge", title: "Strangler Fig и Shadow-сверка" },
    { id: "kb-sd-capacity", num: "K30", href: "kb-system-design-capacity-patterns-tradeoffs.html", group: "knowledge", title: "System Design: каркас, расчёты, паттерны" },
    { id: "kb-sd-catalog", num: "K31", href: "kb-system-design-highload-catalog-caching-search.html", group: "knowledge", title: "SD: Витрина каталога на 10 000 RPS" },
    { id: "kb-sd-ratelimit-webhooks", num: "K32", href: "kb-system-design-distributed-rate-limiter-webhooks.html", group: "knowledge", title: "SD: Rate Limiter (20 подов) & Webhooks" },
    { id: "kb-leasing-pitch", num: "K33", href: "kb-leasing-pitch-and-hooks.html", group: "knowledge", title: "Питч лизинга и 15 крючков" },
    { id: "kb-mock-interview", num: "K34", href: "kb-mock-interview-and-system-design-script.html", group: "knowledge", title: "Сценарии: 14 Q&A + System Design" },
    { id: "kb-sd-staff-behavioral", num: "K35", href: "kb-system-design-behavioral-staff-rfc-postmortem.html", group: "knowledge", title: "Staff: Behavioral STAR, RFC/ADR, Postmortem" }
  ];

  const NAV_GROUPS = [
    { key: "knowledge", label: "База знаний (K1 → K35)" },
    { key: "dotnet", label: "1. C# и .NET 10 (01–08)" },
    { key: "storage", label: "2. БД и Хранилища (09–14)" },
    { key: "arch", label: "3. Архитектура & Messaging (15–23)" },
    { key: "systems", label: "4. Сети, Ops & Highload (24–34)" },
    { key: "techcertify", label: "5. Спринт TechCertify (T0–T7)" },
    { key: "interview", label: "6. Собеседование (35–47)" }
  ];

  const SEARCH_INDEX = [
    { title: "База знаний — 35 конспектов по порядку от лёгкого к сложному (K1 → K35)", href: "knowledge-base.html", desc: "Пошаговый маршрут от Junior до System Design & Staff: таблицы БД, реальный код ProductsFlow, 5-минутные ответы и ветки интервью" },
    { title: "LH. LearnHarness: Граф знаний (DAG) и активный тренажёр (Measure → Plan → Teach → Practice)", href: "learn-harness.html", desc: "Интерактивный DAG зависимостей K1–K35, диагностика пробелов пререквизитов, активный разбор (170 шагов), слепая практика, Spaced Repetition, 0 токенов + опциональный Ollama/BYOK" },
    { title: "T7. Разбор Попытки 1 TechCertify: 8 тем от лизинга + практика Reserve", href: "tc-attempt1-review.html", desc: "Singleton DbContext vs IDbContextFactory, AsNoTracking, Saga + Transactional Outbox, лизинговый кейс VB6→.NET, Kafka + Inbox, Redis Single-Flight/Eviction/PubSub, Rate Limiter/Bulkhead/Circuit Breaker Polly v8, Индексы B-Tree/INCLUDE/SARGable и Keyset (created_at, id), рефакторинг Reserve (ExecuteUpdateAsync, FOR UPDATE, UnitResult, Testcontainers)" },
    { title: "NM. Словарь имён и переменных — перевод и «Почему так названо» (76)", href: "naming-glossary.html", desc: "ReleaseAssetReservation, Released, AwaitingCapture, BffSessionCipher, published_at, livenessProbe — разбор по словам, схемы Verb+Noun, Past Participle, DDD и SQL" },
    { title: "K1. C# фундамент: типы, ООП, коллекции, Generics, IEnumerable vs IQueryable и LINQ", href: "kb-csharp-oop-types-collections-linq.html", desc: "Junior → Middle: struct, record, class, boxing, sealed, override vs new, Equals/GetHashCode, List, Dictionary, FrozenDictionary, замыкания" },
    { title: "K2. Строки, исключения, IDisposable и основы GC в C#", href: "kb-csharp-strings-exceptions-idisposable-gc-basics.html", desc: "Junior → Middle: string immutability, StringBuilder, interning, throw vs throw ex, Result, IAsyncDisposable, SafeHandle, Gen0/1/2, LOH" },
    { title: "K3. Делегаты, event, замыкания, yield return, NRT и Pattern Matching в C#", href: "kb-csharp-delegates-events-lambdas-yield-patterns.html", desc: "Junior → Middle: Action/Func, утечки event, DisplayClass, IAsyncEnumerable, Nullable Reference Types, switch-выражения" },
    { title: "K4. HTTP, REST, JSON, валидация и базовые схемы аутентификации", href: "kb-http-rest-json-auth-basics.html", desc: "Junior → Middle: Safe/Idempotent методы, статус-коды, CORS, ETag/Cache-Control, System.Text.Json, FluentValidation, Cookies vs JWT" },
    { title: "K5. ASP.NET Core: DI Lifetimes, Captive Dependency, Middleware, REST и EF Core", href: "kb-aspnet-core-di-middleware-rest-efcore.html", desc: "Junior → Middle: Singleton/Scoped/Transient, ValidateOnBuild, конвейер Middleware, ProblemDetails, AsNoTracking, N+1" },
    { title: "K6. Git, Docker и базовый Linux для .NET-разработчика", href: "kb-git-docker-linux-cli-basics.html", desc: "Junior → Middle: fetch/pull/rebase/cherry-pick/bisect, multi-stage Dockerfile, chiseled non-root, PID 1 SIGTERM vs SIGKILL, ss, ulimit" },
    { title: "K7. SQL фундамент: JOIN, B-Tree индексы, ACID, уровни изоляции и EXPLAIN ANALYZE", href: "kb-sql-fundamentals-joins-indexes-transactions.html", desc: "Middle: INNER/LEFT JOIN, SARGable, составные индексы, Read Committed, Repeatable Read, Serializable, Write Skew, Deadlock" },
    { title: "K8. EF Core глубоко: Change Tracker, миграции, конкурентность, N+1 и Dapper", href: "kb-efcore-deep-dive-migrations-concurrency-dapper.html", desc: "Middle: DbContextFactory, AsSplitQuery, ExecuteUpdate/ExecuteDelete, TPH/TPT/TPC, Expand-and-Contract миграции, EF vs Dapper" },
    { title: "K9. Жизненные циклы DI, Pooling и ScopeFactory на коде CommerceFlow", href: "kb-dotnet-di-lifetimes-scope-pooling-practice.html", desc: "Middle: Singleton, Scoped, Transient, Captive Dependency, ValidateOnBuild, ValidateScopes, IServiceScopeFactory.CreateAsyncScope, AddPooledDbContextFactory, NpgsqlDataSource, Scrutor, IHttpClientFactory, IOptionsMonitor" },
    { title: "K10. SOLID, паттерны GoF, архитектура и тестирование в .NET (xUnit, Testcontainers)", href: "kb-patterns-solid-testing-git-basics.html", desc: "Middle: SRP/OCP/LSP/ISP/DIP, Decorator, Strategy, Adapter, Repository, Unit vs Integration Tests, FakeTimeProvider, NetArchTest" },
    { title: "K11. ASP.NET Core на практике: Options, BackgroundService, [LoggerMessage] и HttpClientFactory", href: "kb-aspnet-configuration-options-logging-background-services.html", desc: "Middle: IOptions/Snapshot/Monitor, ValidateOnStart, PeriodicTimer, StopHost, Source-Gen Logging, SocketsHttpHandler, DNS rotation" },
    { title: "K12. Многопоточность в .NET: Memory Model, Interlocked, ConcurrentDictionary, Channels", href: "kb-dotnet-multithreading-primitives-channels-parallel.html", desc: "Middle: volatile, Acquire/Release, CAS, GetOrAdd Single-Flight, BoundedChannel Backpressure, Parallel.ForEachAsync, False Sharing" },
    { title: "K13. Алгоритмы, Big-O и структуры данных для Backend-интервью на C#", href: "kb-algorithms-data-structures-backend-csharp.html", desc: "Middle: LRU Cache O(1), Sliding Window, PriorityQueue Top-K, Merge Intervals, Topological Sort Kahn, Keyset Cursor Pagination" },
    { title: "K14. Память .NET: Server GC, DATAS, LOH, POH, Span<T>, ArrayPool", href: "kb-dotnet-gc-datas-loh-poh-span.html", desc: "Senior: DOTNET_GCDynamicAdaptationMode, Exit 137 vs CPU Throttling, 85KB LOH, POH, stackalloc, SafeHandle, Channel<T>, IHttpClientFactory" },
    { title: "K15. Как работает async/await в .NET 9", href: "kb-async-await-dotnet9.html", desc: "Senior (5 SVG): IAsyncStateMachine struct, MoveNext(), Fast/Slow-Path IsCompleted, AsyncStateMachineBox, AwaitUnsafeOnCompleted, ExecutionContext, ValueTask, IValueTaskSource" },
    { title: "K15. AsyncStateMachineBox: почему 10 await дают один box", href: "kb-async-await-dotnet9.html#sec-3", desc: "Порядок записи m_task до копирования структуры в box.StateMachine, MoveNextAction" },
    { title: "K15. ValueTask<T>, IValueTaskSource<T> и пулинг (Socket, Channel, Pipelines, Npgsql)", href: "kb-async-await-dotnet9.html#sec-6", desc: "ManualResetValueTaskSourceCore, short token, однократное потребление, AsTask(), PoolingAsyncValueTaskMethodBuilder" },
    { title: "K16. Многопоточность .NET: ThreadPool Starvation, lock vs SemaphoreSlim, Task vs ValueTask", href: "kb-dotnet-concurrency-starvation-lock-valuetask.html", desc: "Senior: Sync-over-Async, Hill Climbing, CS1996, WaitAsync до try, IOCP/epoll, async void, eliding, запреты ValueTask" },
    { title: "K17. Профилирование и диагностика .NET в Linux и Kubernetes", href: "kb-profiling-diagnostics-dotnet-linux-k8s.html", desc: "Senior: dotnet-counters, dotnet-trace Flamegraph, dotnet-gcdump, dotnet-dump, BenchmarkDotNet, cgroups v2 CFS Throttling, OOMKill 137" },
    { title: "K18. Сети для бэкенда: TCP/TLS, HTTP/1.1 vs HTTP/2 vs HTTP/3, gRPC и контракты", href: "kb-networking-http-tls-grpc-contracts.html", desc: "Senior: TCP handshake, TIME_WAIT, TLS 1.3, HOL Blocking, QUIC, Protobuf wire format, reserved поля, L4 vs L7 балансировка" },
    { title: "K19. Безопасность, криптография и OWASP API Top-10 в .NET", href: "kb-security-cryptography-owasp-jwt-jwks.html", desc: "Senior: AES-256-GCM, HMAC FixedTimeEquals, RS256/JWKS, alg:none, Argon2id, BOLA/IDOR, Mass Assignment, SSRF, __Host- cookie" },
    { title: "K20. Keycloak Token Exchange (RFC 8693) и порядок Middleware", href: "kb-security-keycloak-token-exchange-middleware.html", desc: "Senior: Confused Deputy, OIDC PKCE, BFF AES-256-GCM, UseForwardedHeaders до UseRateLimiter, KnownNetworks, ForwardLimit, IP-спуфинг" },
    { title: "K21. PostgreSQL (VACUUM, партиции, пул) и MS SQL Server (N+1, INCLUDE, Event Sourcing)", href: "kb-databases-postgresql-vacuum-sharding-mssql.html", desc: "Senior: Закон Литтла, dead tuples, XID Wraparound, VACUUM FULL vs pg_repack, RANGE/DROP TABLE, Citus, Key Lookup, RCSI, catalog_events" },
    { title: "K22. MongoDB и NoSQL: BSON, WiredTiger, репликация и шардирование", href: "kb-mongodb-nosql-sharding-replication.html", desc: "Senior: SQL vs NoSQL, Polyglot Persistence, 16MB limit, Replica Set majority, mongos, CSRS, Ranged vs Hashed Shard Key, Jumbo Chunks" },
    { title: "K23. Теория распределённых систем (DDIA): CAP/PACELC, кворумы, Raft, Fencing Token", href: "kb-distributed-systems-ddia-quorums-consensus-fencing.html", desc: "Senior: W+R>N, Split-Brain, Redlock vs Fencing Token, Consistent Hashing vnodes, Clock Skew NTP, Read-Your-Own-Writes, Linearizability" },
    { title: "K24. Kafka vs RabbitMQ, Leased Outbox (SKIP LOCKED), Inbox и Idempotency-Key", href: "kb-outbox-inbox-idempotency-brokers.html", desc: "Senior: EnableAutoCommit=false, Poison Pill DLT, FOR UPDATE SKIP LOCKED, lease_id fencing, ON CONFLICT DO NOTHING, Inbox vs HTTP Idempotency-Key" },
    { title: "K25. Saga, трёхфазный Checkout и оптимистическая конкуренция", href: "kb-saga-checkout-optimistic-concurrency.html", desc: "Senior (4 SVG): Pivot СЭД, 3-фазный Checkout, закон Литтла, Idempotency-Key, PostgreSQL xmin, частичный индекс VIN, SQL Server rowversion, RCSI, MassTransit, Outbox/Inbox" },
    { title: "K25. Оптимистическая конкуренция: PostgreSQL xmin, SQL Server rowversion и Event Sourcing", href: "kb-saga-checkout-optimistic-concurrency.html#sec-3", desc: "READ COMMITTED, RCSI, IsRowVersion, DbUpdateConcurrencyException, частичный уникальный индекс VIN 23505, expected_version потока" },
    { title: "K25. Отказ VIN в MassTransit и таймаут при прохождении Pivot", href: "kb-saga-checkout-optimistic-concurrency.html#sec-5", desc: "ReserveAssetCommand, AssetReservationFailed, AwaitingManualResolution, сверка по OperationId, RefundRequestId, CompensationVersion" },
    { title: "K26. Rate Limiter, Bulkhead и Circuit Breaker в .NET (Polly 8.6.3)", href: "kb-resilience-rate-limiter-bulkhead-circuit-breaker.html", desc: "Senior (3 SVG): Порядок барьеров, ConcurrencyLimiter, SemaphoreSlim, Half-Open зависание, OnUnhandledOutcomeAsync, Retry Budget 5%, Full Jitter, таймаут мутации, K8s probes" },
    { title: "K26. Half-Open: зависание пробы и Polly.Core 8.6.3", href: "kb-resilience-rate-limiter-bulkhead-circuit-breaker.html#sec-3", desc: "Closed, Open, Half-Open, OperationCanceledException, ShouldHandle false, probeId, watchdog" },
    { title: "K26. Polly v8: ResiliencePipelineBuilder, Retry Budget и таймаут мутации", href: "kb-resilience-rate-limiter-bulkhead-circuit-breaker.html#sec-4", desc: "AddConcurrencyLimiter, AddCircuitBreaker, AddTimeout, TimeoutRejectedException, BrokenCircuitException, Full Jitter, OperationId" },
    { title: "K27. Сквозная наблюдаемость: OpenTelemetry, W3C traceparent, Loki, Tempo, Prometheus", href: "kb-observability-opentelemetry-grafana-stack.html", desc: "Senior: Circuit Breaker OnOpened, Derived Fields, Cardinality Explosion, RED/USE, Tail-based Sampling" },
    { title: "K28. DDD, gRPC HTTP/2 в K8s, Redis Single-Flight и Testcontainers", href: "kb-ddd-grpc-redis-testing-cicd.html", desc: "Senior: Агрегаты, ValidateOnBuild, Scrutor, Headless Service Round-Robin, Cache Stampede, WaitAsync(callerCt), K8s Probes, Expand & Contract" },
    { title: "K29. Миграция VB6 → .NET: Strangler Fig и Shadow-сверка", href: "kb-migration-strangler-fig-shadow-run.html", desc: "Senior: 4 фазы Strangler Fig, Diff Engine, MidpointRounding.ToEven vs AwayFromZero, високосные годы, защита от side effects" },
    { title: "K30. System Design: методология 45 мин, Back-of-the-Envelope расчёты и паттерны", href: "kb-system-design-capacity-patterns-tradeoffs.html", desc: "System Design: требования, расчёт RPS/памяти/дисков, закон Литтла, Cache-Aside, шардирование, очереди, SLO и компромиссы" },
    { title: "K31. System Design кейс: Витрина каталога на 10 000 RPS (CQRS, OpenSearch, S3, кэш)", href: "kb-system-design-highload-catalog-caching-search.html", desc: "System Design: Back-of-the-Envelope, BM25, Zero-Downtime Alias Swap, Presigned URLs MinIO, Cache Stampede, LISTEN/NOTIFY инвалидация" },
    { title: "K32. System Design кейсы: Распределённый Rate Limiter и приёмник Webhooks", href: "kb-system-design-distributed-rate-limiter-webhooks.html", desc: "System Design: Redis Lua Token Bucket / Sliding Window, Fail-Open, Local Quota Batching, HMAC webhook_inbox, SKIP LOCKED, Replay & SSRF" },
    { title: "K33. Питч о работе в лизинговой ERP и 15 слов-крючков", href: "kb-leasing-pitch-and-hooks.html", desc: "System Design / Питч: Готовый рассказ для собеседования, карта 15 триггеров и разбор каждого крючка: механика, кейс, компромисс" },
    { title: "K34. Полные сценарии собеседований: 14 Q&A + System Design (Checkout Service)", href: "kb-mock-interview-and-system-design-script.html", desc: "System Design / Симуляция: Диалог интервьюера и кандидата по 6 блокам Senior .NET + 6 этапов System Design на 5000/500 RPS" },
    { title: "K35. Staff / Tech Lead раунд: Behavioral (STAR), RFC/ADR, Postmortem и культура команды", href: "kb-system-design-behavioral-staff-rfc-postmortem.html", desc: "System Design / Staff: STAR-истории, One-Way vs Two-Way Doors, Blameless Postmortem, Error Budget, техдолг vs бизнес, Code Review" },
    { title: "Технологии из питча: теория и SVG-схемы", href: "interview-theory.html", desc: "Лизинг, .NET Framework, REST API, gRPC, DDD, SOLID, CQRS, Event Sourcing, SQL Server, PostgreSQL, Kafka, Redis, observability и CI/CD" },
    { title: "Гарантии доставки: Kafka, RabbitMQ и MassTransit", href: "interview-theory.html#brokers", desc: "Партиции, consumer groups, offsets, ACK, retry, DLQ и Transactional Outbox/Inbox" },
    { title: "Observability и поставка: OpenTelemetry, Prometheus, Grafana, Jenkins", href: "interview-theory.html#telemetry", desc: "Метрики, логи, трейсы, xUnit, Testcontainers, k6, Kubernetes, GitOps и CI/CD" },
    { title: "Мой опыт: лизинговая ERP на C#/.NET", href: "interview-leasing.html#experience", desc: "Рассказ о себе, миграция VB6, WebSocket, MS SQL Server, gRPC, RabbitMQ и производственная аналитика" },
    { title: "ProductsFlow в лизинге: оформление сделки", href: "interview-leasing.html#leasing-case", desc: "System Design, заявка, резерв техники, график, аванс, идемпотентность, Outbox/Inbox и Saga" },
    { title: "Стек ProductsFlow в лизинговом сценарии", href: "interview-leasing.html#leasing-stack", desc: "Версионирование REST API, EF Core, Dapper, SQL Server, PostgreSQL, Kafka, RabbitMQ, Keycloak, Redis, OpenTelemetry, CI/CD и Kubernetes" },
    { title: "Кейсы компаний и пошаговая практика", href: "deeper-theory.html#practice-directory", desc: "43 учебных сценария, кейсы компаний с первоисточниками, команды Python и задания для самопроверки" },
    { title: "Углублённая теория ProductsFlow", href: "deeper-theory.html", desc: ".NET, базы данных, репликация, DDD, брокеры, Highload, тестирование и System Design" },
    { title: "Отобранные статьи Habr для ProductsFlow", href: "deeper-theory.html#reading", desc: "Async, PostgreSQL, кэш, Kafka, Outbox, OAuth, Kubernetes, k6, SLO" },
    { title: "Графики нагрузки: дренирование очереди и burn rate", href: "deeper-theory.html#operations", desc: "Скорость обработки, глубина очереди, допустимая доля ошибок и SLO" },
    { title: "Практика k6 с JWT и пулом IP", href: "k6-load-testing.html", desc: "Keycloak PKCE, iOS, пользователи, X-Forwarded-For, Docker" },
    { title: "Нагрузочная проверка checkout", href: "k6-load-testing.html#checkout-smoke", desc: "Котировка, Idempotency-Key, восстановление заказа, Location, сага" },
    { title: "Как измерять 5 000–20 000 RPS в k6", href: "k6-load-testing.html#metrics", desc: "constant-arrival-rate, dropped_iterations, PromQL, P95/P99, ingress" },
    { title: "Outbox, Inbox и доставка после сбоя", href: "storage-resilience.html#outbox-inbox", desc: "ACK, offset, дедупликация, SKIP LOCKED, аренда, очередь" },
    { title: "Autovacuum PostgreSQL для Outbox и Inbox", href: "storage-resilience.html#autovacuum", desc: "MVCC, dead tuples, VACUUM FULL, ANALYZE, pg_stat_user_tables" },
    { title: "Защита от cache stampede", href: "storage-resilience.html#stampede", desc: "Холодный ключ, single-flight, Redis-аренда, джиттер TTL, stale-while-revalidate" },
    { title: "Локальный стенд Outbox, Inbox, autovacuum и cache stampede", href: "storage-resilience.html#local-lab", desc: "Docker, Bash, RabbitMQ, PostgreSQL, Redis, запуск и проверка" },
    { title: "Партиции, шарды и реплики PostgreSQL и MongoDB", href: "database-sharding.html", desc: "LIST, RANGE, HASH, partition pruning, EXPLAIN, postgres_fdw, логическая репликация" },
    { title: "Шардирование Catalog по категориям", href: "database-sharding.html#catalog", desc: "Смена категории, REPLICA IDENTITY FULL, перенос карточки, симулятор маршрутизации" },
    { title: "Партиции PostgreSQL и MongoDB-шарды Inventory", href: "database-sharding.html#inventory", desc: "Горячий SKU, inventory_shards.stock, HASH по product_id, mongos, hashed _id" },
    { title: "01. Карта 6 микросервисов и сквозной путь Checkout", href: "index.html#topology", desc: "Storefront, Catalog, Order, Inventory, Identity, Support и libs/" },
    { title: "02. C# 13/14: readonly record struct, sealed, NRT, Result, Span, IAsyncDisposable", href: "csharp-fundamentals.html#t2-1", desc: "Money, RyuJIT, FixedTimeEquals, [LoggerMessage], await using" },
    { title: "03. Коллекции, Generics, LINQ, System.Text.Json, UTF-8 u8 и Замыкания", href: "csharp-linq-collections-generics.html#t4-1", desc: "Dictionary buckets, FrozenDictionary, IQueryable vs IEnumerable, Closures" },
    { title: "04. ASP.NET Core 10: DI, Captive Dependency, Middleware, Minimal API, Rate Limiting", href: "aspnet-di-middleware.html#t4-1", desc: "ValidateOnBuild, HttpContext.Features, IOptionsMonitor, KnownIPNetworks" },
    { title: "05. CLR, async/await, ThreadPool, C# 13 Lock, Single-Flight, GC DATAS 0x4B", href: "dotnet-runtime-async.html#t3-1", desc: "State Machine, AsyncLocal, TimeProvider, SocketsHttpHandler" },
    { title: "06. Многопоточность и Lock-Free в .NET 10: Memory Model, CAS, ConcurrentDictionary", href: "concurrency-multithreading-dotnet.html#t-conc-1", desc: "False Sharing, volatile, Interlocked, SemaphoreSlim, Parallel.ForEachAsync" },
    { title: "07. Linux Internals, cgroups v2, Kestrel epoll, System.Threading.Channels, ArrayPool", href: "linux-os-internals.html#t7-1", desc: "CFS CPU Throttling vs OOMKill Exit 137, Pipelines, ulimit, Backpressure" },
    { title: "08. Профилирование .NET 10: dotnet-counters, trace, gcdump, dump, BenchmarkDotNet", href: "profiling-diagnostics.html#t6-1", desc: "Flamegraph, поиск утечек памяти, ThreadPool Starvation, kubectl debug" },
    { title: "09. PostgreSQL 18: MVCC, SKIP LOCKED, B-Tree/Keyset, EF vs Dapper, Read-Replica", href: "databases-sql.html#t5-1", desc: "Write Skew, NpgsqlDataSource, Little's Law, pg_advisory_xact_lock" },
    { title: "10. MS SQL Server 2022: Clustered Index, RCSI, UPDLOCK/READPAST, Event Store", href: "mssql-deep-dive.html#t7-1", desc: "Page Splits, Lock Escalation, коды 2601/2627/1205, DELETE TOP ROWLOCK" },
    { title: "11. Redis 8.2: Event Loop, Eviction (noeviction vs LRU), RDB/AOF, Cluster, Fail-Open", href: "redis-deep-dive.html#t9-1", desc: "Запрет KEYS *, fork COW, 16384 slots, StackExchange.Redis Multiplexer, AES-GCM" },
    { title: "12. MongoDB: BSON, WiredTiger, Atomic Watermark Upsert, код 11000, IMongoClient", href: "mongodb-deep-dive.html#t8-1", desc: "Embedding vs Referencing, WriteConcern majority, Inventory Read-Model" },
    { title: "13. OpenSearch (Lucene, BM25, Alias Swap), MinIO S3 (MultipartReader, Presigned URL)", href: "nosql-search-storage.html#t10-1", desc: "Асинхронная индексация, без LOH и сводная матрица выбора хранилища" },
    { title: "14. Партиции, шарды и реплики PostgreSQL и MongoDB", href: "database-sharding.html", desc: "LIST, RANGE, HASH, partition pruning, EXPLAIN, postgres_fdw, логическая репликация" },
    { title: "15. SOLID и GoF Паттерны в ProductsFlow: Decorator, Adapter, Repository, State, Strategy", href: "patterns-solid.html#t14-1", desc: "Scrutor pipeline, UoW, антипаттерны Service Locator и Anemic Domain" },
    { title: "16. 3-зонная Clean Architecture и Bulkhead-изоляция хостов", href: "architecture.html#zones", desc: "Core / Infrastructure / Hosts, Dependency Inversion, aspnet vs runtime" },
    { title: "17. DDD, CQRS без MediatR (Scrutor) и Event Sourcing в Catalog", href: "ddd-cqrs-es.html#ddd", desc: "Агрегаты, декораторы, Polyglot CQRS, 3-фазный Checkout" },
    { title: "18. Теория распределённых систем (DDIA): Raft, Split-Brain, Fencing Tokens, Hashing", href: "distributed-systems-ddia.html#t16-1", desc: "Redlock, Consistent Hashing, Sharding, Clock Skew NTP, Linearizability" },
    { title: "19. Dual-Write, Transactional Outbox/Inbox, паттерн Saga и Telegram Webhook", href: "messaging-sagas.html#outbox", desc: "Polling vs Debezium CDC, Choreography vs Orchestration, SKIP LOCKED" },
    { title: "20. RabbitMQ 4.1: Exchanges, Quorum Queues (Raft), Publisher Confirms, mandatory, DLQ", href: "rabbitmq-deep-dive.html#t15-1", desc: "prefetch_count QoS, retry-лестница, IChannel thread-safety, traceparent" },
    { title: "21. Apache Kafka: Commit Log, Zero-Copy, Partition Key, acks=all, CooperativeSticky, DLT", href: "kafka-deep-dive.html#t14-1", desc: "EnableIdempotence, EnableAutoCommit=false, EnableAutoOffsetStore=false, Poison Pill" },
    { title: "22. MassTransit: OrderSagaStateMachine, Concurrency, Pivot AwaitingCapture, Таймауты", href: "masstransit-deep-dive.html#t16-1", desc: "Send vs Publish, CompensationVersion, OrderSagaTimeoutWorker, _error/_skipped" },
    { title: "23. Интерактивный визуализатор Saga и 3-фазного Checkout (сбои до/после Pivot)", href: "saga-visualizer.html", desc: "Пошаговая симуляция Order DB, Outbox, Inventory, Payment, компенсации и ретраи" },
    { title: "24. Сети, TCP/TLS 1.3, HTTP/1.1 vs HTTP/2 vs HTTP/3 (QUIC), Protobuf и gRPC", href: "networking-protocols-grpc.html#t17-1", desc: "Varint, optional proto3, Deadlines, L4 ClusterIP vs L7 Envoy, REST коды" },
    { title: "25. API Design, RFC 9457 ProblemDetails, Protobuf reserved и Schema Registry", href: "api-design-contracts.html#t-api-1", desc: "Backward/Forward/Full compatibility, Upcasting, Sunset, REST vs gRPC vs GraphQL" },
    { title: "26. Безопасность, Криптография (AES-GCM, HMAC, RS256), JWT/JWKS, OAuth2/OIDC, OWASP", href: "security-auth-cryptography.html#t18-1", desc: "alg:none, MaximumTokenSizeInBytes, BOLA/IDOR, __Host-, CPM Pinning" },
    { title: "27. Storefront API (Web/iOS), OIDC PKCE, AES-GCM и Checkout v2", href: "storefront-auth.html#channels", desc: "__Host-pf_session, google.rpc.Status, 7d/90d идемпотентность" },
    { title: "28. Пирамида тестирования, Architecture Guardrails, Testcontainers и Квиз", href: "testing-practice.html#pyramid", desc: "461 быстрый тест без Docker + PostgreSQL 18 / Redis 8.2" },
    { title: "29. Docker, Kubernetes, Helm, ArgoCD GitOps, Jenkins CI/CD и k6 SLO Gate", href: "cicd-k8s-gitops.html#t12-1", desc: "Multi-stage, preStop sleep 5, HPA/PDB/NetworkPolicy, PreSync Migrator" },
    { title: "30. Observability: OpenTelemetry, RED/USE, High Cardinality, PrometheusRule, SLO", href: "observability-devops.html#otel", desc: "W3C traceparent через Outbox, P99 Tail Latency, Grafana" },
    { title: "31. Outbox, Inbox, autovacuum и защита от cache stampede", href: "storage-resilience.html#outbox-inbox", desc: "ACK, offset, SKIP LOCKED, MVCC, dead tuples, single-flight, стенд" },
    { title: "32. Highload P0–P4: Circuit Breaker, 5% Retry Budget, LISTEN/NOTIFY, Pruning", href: "highload-p0-p4.html#resilience", desc: "Single-Flight, Read-Replica, Rate Limiting, Server GC DATAS" },
    { title: "33. Практика k6 с JWT и пулом IP (5 000–20 000 RPS)", href: "k6-load-testing.html", desc: "Keycloak PKCE, iOS, constant-arrival-rate, dropped_iterations, PromQL, checkout" },
    { title: "34. Углублённый курс, 43 кейса компаний и статьи Habr", href: "deeper-theory.html", desc: "Схемы «до и после», графики нагрузки, практикум и первоисточники" },
    { title: "35. Инженерный глоссарий A–Z (85 терминов Senior/Staff)", href: "glossary.html", desc: "Мгновенный поиск по CLR, MVCC, Raft, Fencing Token, Zero-Copy, PKCE" },
    { title: "36. Интерактивный план подготовки к собеседованию за 14 дней", href: "study-plan-14days.html", desc: "Пошаговый спринт по всем главам с трекером прогресса" },
    { title: "37. Технологии из питча: теория и SVG-схемы", href: "interview-theory.html", desc: "Лизинг, .NET Framework, REST API, gRPC, DDD, SOLID, CQRS, Event Sourcing, SQL Server, PostgreSQL, Kafka, Redis" },
    { title: "38. Банк из 48 вопросов на собеседование (.NET, БД, Highload, K8s)", href: "interview-qa.html#qa-bank", desc: "Флешкарточки с подвохами, примерами ProductsFlow и Red Flags" },
    { title: "39. Live-coding: 10 SQL-задач (PostgreSQL) и 8 системных C#-задач", href: "livecoding-sql-csharp.html#sql-tasks", desc: "Оконные функции, SKIP LOCKED, Keyset, Single-Flight, Rate Limiter, Channels" },
    { title: "40. Алгоритмы и структуры данных для Backend на C# 13 (10 паттернов)", href: "algorithms-backend-csharp.html#alg-1", desc: "LRU Cache O(1), Sliding Window, Top-K PriorityQueue, Kahn TopoSort, Trie, Deque" },
    { title: "41. Code Review (6 задач), Инциденты (5), STAR и Mock Exam (15)", href: "interview-livecoding.html#codereview", desc: "Поиск багов, сценарии «Прод горит» и итоговый Senior/Staff экзамен" },
    { title: "42. Мой опыт: лизинговая ERP на C#/.NET и оформление сделки", href: "interview-leasing.html#experience", desc: "Рассказ о себе, миграция VB6, WebSocket, MS SQL Server, gRPC, RabbitMQ и Saga" },
    { title: "43. Elevator Pitch, Trade-offs и 4 System Design кейса с расчётами", href: "interview-system-design.html#pitch", desc: "Checkout, Витрина 10k RPS, Zero-Trust BFF, Webhooks, Little's Law" },
    { title: "44. Интерактивный калькулятор System Design (Capacity Estimation)", href: "sd-calculator.html", desc: "Peak RPS, Little's Law, пулы PG, трафик, диск RF=3, Redis 80/20, партиции Kafka" },
    { title: "45. Behavioral, Staff / Tech Lead раунд, RFC/ADR, Postmortem и вопросы интервьюеру", href: "interview-behavioral-leadership.html#t-beh-1", desc: "Конфликты, техдолг vs фичи, факапы, Code Review, Blameless Postmortem" },
    { title: "46. Шпаргалка «За 30 минут до собеседования» + Печать PDF", href: "interview-cheatsheet.html", desc: "Все формулы, коды ошибок PG/MSSQL/Mongo/HTTP, GC 0x4B и CLI-команды" },
    { title: "47. Интерактивный симулятор 45-минутного собеседования", href: "interview-simulator.html", desc: "Таймер, генератор случайного билета (Middle+/Senior/Staff), самооценка" },
    { title: "T0. TechCertify.pro: управляемый питч и карта крючков", href: "techcertify-interview.html#hooks-map", desc: "Лизинговая ERP как основной питч, ProductsFlow как запасной. DDD, CQRS, Kafka, SQL Server, Redis и observability" },
    { title: "T1. C#, CLR, GC, Value-типы, Делегаты, Коллекции, DI и SOLID", href: "tc-dotnet-clr.html", desc: "SafeHandle, IDisposable, GC Mark Sweep Compact, LOH 85KB, 0x4B, Exit 137, WeakReference, struct record boxing Span, Equals ==, Multicast delegate, override vs new, throw vs throw ex, yield, Dictionary, Captive Dependency, AddHttpClient, IOptionsMonitor" },
    { title: "T2. Асинхронность, Параллелизм и Многопоточность — 5 SVG-схем и 6 подвохов", href: "tc-async-concurrency.html", desc: "Sync vs Concurrency vs Parallelism, IAsyncStateMachine, epoll IOCP, ThreadPool Starvation, AB-BA Deadlock, Race Condition count++, CPU L1 Visibility, volatile, Interlocked, C# 13 Lock, SemaphoreSlim, AsyncLocal, Bounded Channel Backpressure" },
    { title: "T3. БД, SQL, Индексы, N+1 (Catalog Batch), EF Core 10 и MongoDB", href: "tc-databases-sql.html", desc: "PostgreSQL MVCC, Write Skew, FOR UPDATE SKIP LOCKED, B-Tree Partial Covering Keyset, CTE Window Functions, N+1 проблема, GetCheckoutQuotesBatchQueryHandler WHERE id IN, Connection Pool PgBouncer, CAP PACELC, EF Core AsSplitQuery EntityState TPH TPT TPC Savepoints, MongoDB ObjectId" },
    { title: "T4. Dual-Write, Leased Outbox/Inbox, Kafka, RabbitMQ и MassTransit Saga", href: "tc-messaging-sagas.html", desc: "Effectively-Once, PostgresOutboxFactory ILeasedOutbox jsonb_to_recordset partial flush, Kafka vs RabbitMQ AMQP Exchanges Quorum Confirms Poison Pill, Inventory MongoDB watermark 11000, OrderSagaStateMachine Pivot AwaitingCapture CompensationVersion" },
    { title: "T5. Redis, Resilience, gRPC/ASP.NET Core, Zero-Trust Security и k6", href: "tc-resilience-security.html", desc: "Redis Event Loop Eviction RDB AOF Stampede, Single-Flight WaitAsync, Retry Storm 5% Retry Budget Circuit Breaker HalfOpen deadlock Bulkhead, gRPC HTTP/2 K8s L4 vs L7, Middleware vs 5 MVC Filters, BFF OIDC PKCE AES-GCM RFC 8693 Token Exchange, LISTEN/NOTIFY, k6-summary-9 97.85% 68.5s" },
    { title: "T6. Тестирование, K8s/Ops, Git/CI, Big-O и Полный аудит ProductsFlow", href: "tc-ops-testing-project.html", desc: "Test Doubles Dummy Stub Spy Fake Mock WebApplicationFactory Testcontainers, K8s liveness readiness startupProbe preStop sleep 5 Expand Contract Rolling Blue-Green Canary, Git fetch pull rebase TBD CI CD, Big-O LRU PriorityQueue, аудит 491 тестов Топ-5 решений Failure Modes P0-P3" }
  ];

  const ICONS = {
    menu: '<svg class="icon" viewBox="0 0 24 24" aria-hidden="true"><line x1="4" y1="7" x2="20" y2="7"/><line x1="4" y1="12" x2="20" y2="12"/><line x1="4" y1="17" x2="20" y2="17"/></svg>',
    search: '<svg class="icon" viewBox="0 0 24 24" aria-hidden="true"><circle cx="11" cy="11" r="7"/><line x1="16.5" y1="16.5" x2="21" y2="21"/></svg>',
    sun: '<svg class="icon" viewBox="0 0 24 24" aria-hidden="true"><circle cx="12" cy="12" r="4"/><path d="M12 2v2M12 20v2M4.93 4.93l1.41 1.41M17.66 17.66l1.41 1.41M2 12h2M20 12h2M4.93 19.07l1.41-1.41M17.66 6.34l1.41-1.41"/></svg>',
    moon: '<svg class="icon" viewBox="0 0 24 24" aria-hidden="true"><path d="M21 12.79A9 9 0 1 1 11.21 3a7 7 0 0 0 9.79 9.79z"/></svg>',
    chevronRight: '<svg class="nav-group-chevron" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><polyline points="9 6 15 12 9 18"/></svg>',
    ext: '<svg class="icon" style="width:12px;height:12px;" viewBox="0 0 24 24" aria-hidden="true"><path d="M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6"/><polyline points="15 3 21 3 21 9"/><line x1="10" y1="14" x2="21" y2="3"/></svg>'
  };

  const PROGRESS_KEY = "pf_academy_done_chapters";
  const QA_MASTERED_KEY = "pf_academy_qa_mastered";
  const CHECKLIST_KEY = "pf_academy_sd_checklist";
  const COLLAPSED_GROUPS_KEY = "pf_academy_collapsed_groups";
  const THEME_KEY = "pf_academy_theme";

  const html = document.documentElement;

  function resolveTheme() {
    const saved = localStorage.getItem(THEME_KEY);
    if (saved === "light" || saved === "dark") return saved;
    return window.matchMedia("(prefers-color-scheme: light)").matches ? "light" : "dark";
  }

  html.setAttribute("data-theme", resolveTheme());

  function applyTheme(theme) {
    html.setAttribute("data-theme", theme);
    const btn = document.getElementById("themeToggle");
    if (btn) {
      const nextLabel = theme === "dark" ? "Светлая тема" : "Тёмная тема";
      btn.innerHTML = `${theme === "dark" ? ICONS.sun : ICONS.moon}<span>${theme === "dark" ? "Светлая" : "Тёмная"}</span>`;
      btn.setAttribute("aria-label", `Переключить на: ${nextLabel}`);
      btn.setAttribute("title", nextLabel);
    }
  }

  function readSet(key) {
    try {
      return new Set(JSON.parse(localStorage.getItem(key) || "[]"));
    } catch {
      return new Set();
    }
  }

  function saveSet(key, set) {
    localStorage.setItem(key, JSON.stringify([...set]));
  }

  function ensureSkipLink() {
    const main = document.querySelector("main.main");
    if (main && !main.id) main.id = "main-content";
    if (!document.querySelector(".skip-link")) {
      const skip = document.createElement("a");
      skip.className = "skip-link";
      skip.href = "#main-content";
      skip.textContent = "Перейти к содержимому";
      document.body.prepend(skip);
    }
  }

  function renderSidebar() {
    const currentId = document.body.dataset.page || "index";
    const done = readSet(PROGRESS_KEY);
    const collapsed = readSet(COLLAPSED_GROUPS_KEY);
    const sidebar = document.getElementById("sidebarNav");
    if (!sidebar) return;

    sidebar.setAttribute("aria-label", "Навигация по главам");

    const currentChapter = CHAPTERS.find((c) => c.id === currentId);
    const activeGroupKey = currentChapter ? currentChapter.group : "dotnet";

    const renderList = (list) =>
      list
        .map((ch) => {
          const isActive = ch.id === currentId;
          const isDone = done.has(ch.id);
          return `
        <a class="nav-link ${isActive ? "active" : ""} ${isDone ? "done" : ""}" href="${ch.href}" ${isActive ? 'aria-current="page"' : ""}>
          <span class="nav-link-main">
            <span class="nav-num">${ch.num}</span>
            <span>${ch.title}</span>
          </span>
          <span class="nav-check" aria-hidden="true">${isDone ? "✓" : ""}</span>
        </a>`;
        })
        .join("");

    const allCollapsed = NAV_GROUPS.every((g) => g.key !== activeGroupKey && collapsed.has(g.key));

    const groupsHtml = NAV_GROUPS.map((g) => {
      const items = CHAPTERS.filter((c) => c.group === g.key);
      const doneInGroup = items.filter((c) => done.has(c.id)).length;
      const hasActive = g.key === activeGroupKey;
      const isOpen = hasActive || !collapsed.has(g.key);

      return `
        <details class="nav-group ${hasActive ? "has-active" : ""}" data-group="${g.key}" ${isOpen ? "open" : ""}>
          <summary class="nav-group-head">
            <span class="nav-group-left">
              ${ICONS.chevronRight}
              <span>${g.label}</span>
            </span>
            <span class="nav-group-count" title="Изучено в разделе">${doneInGroup}/${items.length}</span>
          </summary>
          <div class="nav-group-body">
            ${renderList(items)}
          </div>
        </details>`;
    }).join("");

    const pct = Math.round((done.size / CHAPTERS.length) * 100);
    sidebar.innerHTML = `
      <div class="sidebar-controls">
        <span class="sidebar-controls-title">Главы (${CHAPTERS.length})</span>
        <button type="button" class="sidebar-toggle-all" id="toggleAllGroupsBtn">
          ${allCollapsed ? "Развернуть все" : "Свернуть все"}
        </button>
      </div>
      ${groupsHtml}
      <div class="progress-card">
        <div style="display:flex;justify-content:space-between;font-weight:620;" class="tabular">
          <span>Прогресс</span>
          <span>${done.size}/${CHAPTERS.length} (${pct}%)</span>
        </div>
        <div class="progress-bar-track" role="progressbar" aria-valuenow="${pct}" aria-valuemin="0" aria-valuemax="100">
          <div class="progress-bar-fill" style="width:${pct}%"></div>
        </div>
        <div style="margin-top:10px;">
          <button type="button" class="btn" id="markChapterBtn" style="width:100%;justify-content:center;font-size:12.5px;">
            ${done.has(currentId) ? "✓ Глава изучена" : "Отметить изученной"}
          </button>
          <div class="progress-sync-row">
            <button type="button" class="progress-sync-btn" id="exportProgressBtn" title="Скачать прогресс в JSON">Экспорт JSON</button>
            <button type="button" class="progress-sync-btn" id="importProgressBtn" title="Загрузить прогресс из JSON">Импорт JSON</button>
            <input type="file" id="importProgressInput" accept=".json,application/json" style="display:none;" />
          </div>
        </div>
      </div>`;

    const exportBtn = document.getElementById("exportProgressBtn");
    const importBtn = document.getElementById("importProgressBtn");
    const importInput = document.getElementById("importProgressInput");
    const SYNC_KEYS = [PROGRESS_KEY, QA_MASTERED_KEY, CHECKLIST_KEY, COLLAPSED_GROUPS_KEY, "pf_academy_sim_history"];

    if (exportBtn) {
      exportBtn.addEventListener("click", () => {
        const payload = { version: 1, exportedAt: new Date().toISOString(), data: {} };
        SYNC_KEYS.forEach((k) => {
          const val = localStorage.getItem(k);
          if (val !== null) payload.data[k] = val;
        });
        const blob = new Blob([JSON.stringify(payload, null, 2)], { type: "application/json" });
        const url = URL.createObjectURL(blob);
        const a = document.createElement("a");
        a.href = url;
        a.download = "productsflow-progress.json";
        a.click();
        URL.revokeObjectURL(url);
      });
    }

    if (importBtn && importInput) {
      importBtn.addEventListener("click", () => importInput.click());
      importInput.addEventListener("change", async () => {
        const file = importInput.files && importInput.files[0];
        if (!file) return;
        try {
          const parsed = JSON.parse(await file.text());
          const src = parsed && parsed.data ? parsed.data : parsed;
          let restored = 0;
          SYNC_KEYS.forEach((k) => {
            if (typeof src[k] === "string") {
              localStorage.setItem(k, src[k]);
              restored++;
            }
          });
          if (restored > 0) window.location.reload();
        } catch {
          alert("Не удалось прочитать JSON-файл прогресса.");
        }
      });
    }

    sidebar.querySelectorAll("details.nav-group").forEach((det) => {
      det.addEventListener("toggle", () => {
        const key = det.dataset.group;
        const set = readSet(COLLAPSED_GROUPS_KEY);
        if (det.open) set.delete(key);
        else set.add(key);
        saveSet(COLLAPSED_GROUPS_KEY, set);
      });
    });

    const toggleAllBtn = document.getElementById("toggleAllGroupsBtn");
    if (toggleAllBtn) {
      toggleAllBtn.addEventListener("click", () => {
        const groups = Array.from(sidebar.querySelectorAll("details.nav-group"));
        const shouldOpen = groups.some((g) => !g.open);
        const set = new Set();
        groups.forEach((g) => {
          g.open = shouldOpen;
          if (!shouldOpen) set.add(g.dataset.group);
        });
        saveSet(COLLAPSED_GROUPS_KEY, set);
        toggleAllBtn.textContent = shouldOpen ? "Свернуть все" : "Развернуть все";
      });
    }

    const markBtn = document.getElementById("markChapterBtn");
    if (markBtn) {
      markBtn.addEventListener("click", () => {
        const set = readSet(PROGRESS_KEY);
        if (set.has(currentId)) set.delete(currentId);
        else set.add(currentId);
        saveSet(PROGRESS_KEY, set);
        renderSidebar();
      });
    }
  }

  function linkifyCodeHeaders() {
    document.querySelectorAll(".code-header > span:first-child").forEach((span) => {
      if (span.querySelector("a")) return;
      const explicitPath = span.dataset.repoPath;
      const rawText = span.textContent.trim();
      let repoPath = explicitPath;
      if (!repoPath) {
        const match = rawText.match(/((?:backend|\.github)\/[^\s—()]+?\.(?:cs|sql|proto|yaml|yml|js|json|props|csproj|Dockerfile)|(?:backend\/services\/[A-Za-z]+\/(?:Dockerfile|ci\/Jenkinsfile)))/);
        if (match) repoPath = match[1];
      }
      if (!repoPath) return;

      const a = document.createElement("a");
      a.className = "repo-header-link";
      a.href = GITHUB_BLOB_BASE + repoPath.replace(/^\/+/, "");
      a.target = "_blank";
      a.rel = "noopener noreferrer";
      a.title = "Открыть файл на GitHub";
      a.innerHTML = `<span>${rawText}</span>${ICONS.ext}`;
      span.replaceChildren(a);
    });
  }

  function initCommandPalette() {
    const legacyBox = document.querySelector(".search-box");
    let trigger = document.getElementById("searchTrigger");
    if (!trigger && legacyBox) {
      trigger = document.createElement("button");
      trigger.type = "button";
      trigger.id = "searchTrigger";
      trigger.className = "search-trigger";
      trigger.setAttribute("aria-label", "Открыть поиск по разделам");
      trigger.innerHTML = `<span class="search-trigger-left">${ICONS.search}<span class="search-trigger-label">Поиск по разделам</span></span><kbd>Ctrl+K</kbd>`;
      legacyBox.replaceWith(trigger);
    }

    let dialog = document.getElementById("cmdDialog");
    if (!dialog) {
      dialog = document.createElement("dialog");
      dialog.id = "cmdDialog";
      dialog.className = "cmd-dialog";
      dialog.setAttribute("aria-label", "Поиск по справочнику ProductsFlow");
      dialog.innerHTML = `
        <div class="cmd-head">
          ${ICONS.search}
          <input class="cmd-input" id="cmdInput" type="search" placeholder="Найти тему, C#, SQL, Redis, gRPC, OAuth2, K8s..." autocomplete="off" />
          <kbd>Esc</kbd>
        </div>
        <div class="cmd-list" id="cmdList" role="listbox"></div>
        <div class="cmd-foot">
          <span>↑↓ навигация · Enter перейти</span>
          <span class="tabular" id="cmdCount"></span>
        </div>`;
      document.body.appendChild(dialog);
    }

    const input = dialog.querySelector("#cmdInput");
    const list = dialog.querySelector("#cmdList");
    const count = dialog.querySelector("#cmdCount");
    let selectedIdx = 0;
    let currentHits = [];

    const renderList = (query) => {
      const q = query.trim().toLowerCase();
      currentHits = q
        ? SEARCH_INDEX.filter(
            (item) => item.title.toLowerCase().includes(q) || item.desc.toLowerCase().includes(q)
          ).slice(0, 14)
        : SEARCH_INDEX.slice(0, 12);

      selectedIdx = 0;
      if (count) count.textContent = `${currentHits.length} из ${SEARCH_INDEX.length}`;

      if (!currentHits.length) {
        list.innerHTML = '<div class="cmd-item"><div class="cmd-item-desc">Ничего не найдено — попробуйте другое ключевое слово</div></div>';
        return;
      }

      list.innerHTML = currentHits
        .map(
          (item, i) => `
          <a class="cmd-item ${i === 0 ? "selected" : ""}" href="${item.href}" role="option" aria-selected="${i === 0}" data-idx="${i}">
            <div class="cmd-item-title">${item.title}</div>
            <div class="cmd-item-desc">${item.desc}</div>
          </a>`
        )
        .join("");
    };

    const syncSelection = () => {
      const items = list.querySelectorAll("a.cmd-item");
      items.forEach((el, i) => {
        const active = i === selectedIdx;
        el.classList.toggle("selected", active);
        el.setAttribute("aria-selected", String(active));
        if (active) el.scrollIntoView({ block: "nearest" });
      });
    };

    const openPalette = () => {
      if (!dialog.open) {
        renderList("");
        input.value = "";
        dialog.showModal();
        input.focus();
      }
    };

    if (trigger) trigger.addEventListener("click", openPalette);
    dialog.addEventListener("click", (e) => {
      if (e.target === dialog) dialog.close();
    });

    input.addEventListener("input", (e) => renderList(e.target.value));
    input.addEventListener("keydown", (e) => {
      const items = list.querySelectorAll("a.cmd-item");
      if (!items.length) return;
      if (e.key === "ArrowDown") {
        e.preventDefault();
        selectedIdx = (selectedIdx + 1) % items.length;
        syncSelection();
      } else if (e.key === "ArrowUp") {
        e.preventDefault();
        selectedIdx = (selectedIdx - 1 + items.length) % items.length;
        syncSelection();
      } else if (e.key === "Enter") {
        const target = items[selectedIdx];
        if (target) {
          e.preventDefault();
          dialog.close();
          window.location.href = target.getAttribute("href");
        }
      }
    });

    document.addEventListener("keydown", (e) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "k") {
        e.preventDefault();
        if (dialog.open) dialog.close();
        else openPalette();
      }
    });
  }

  function initTopbar() {
    const brandName = document.querySelector(".brand > span:nth-child(2)");
    if (brandName && brandName.textContent.trim() === "ProductsFlow Academy") {
      brandName.textContent = "ProductsFlow";
    }

    const menuBtn = document.getElementById("menuToggle");
    const sidebar = document.getElementById("sidebar");
    if (menuBtn) {
      menuBtn.innerHTML = `${ICONS.menu}<span>Меню</span>`;
      menuBtn.setAttribute("aria-expanded", "false");
      menuBtn.setAttribute("aria-controls", "sidebar");
      if (sidebar) {
        menuBtn.addEventListener("click", () => {
          const isOpen = sidebar.classList.toggle("open");
          menuBtn.setAttribute("aria-expanded", String(isOpen));
        });
        document.addEventListener("click", (e) => {
          if (
            sidebar.classList.contains("open") &&
            !e.target.closest("#sidebar") &&
            !e.target.closest("#menuToggle")
          ) {
            sidebar.classList.remove("open");
            menuBtn.setAttribute("aria-expanded", "false");
          }
        });
      }
    }

    applyTheme(resolveTheme());

    const themeBtn = document.getElementById("themeToggle");
    if (themeBtn) {
      themeBtn.addEventListener("click", () => {
        const current = html.getAttribute("data-theme") || resolveTheme();
        const next = current === "light" ? "dark" : "light";
        localStorage.setItem(THEME_KEY, next);
        applyTheme(next);
      });
    }
  }

  function initCopyButtons() {
    document.querySelectorAll(".copy-btn").forEach((btn) => {
      btn.addEventListener("click", async () => {
        const block = btn.closest(".code-block");
        const code = block ? block.querySelector("pre code")?.innerText || "" : "";
        const old = btn.textContent;
        try {
          await navigator.clipboard.writeText(code);
          btn.textContent = "Скопировано";
          setTimeout(() => (btn.textContent = old), 1500);
        } catch {
          btn.textContent = "Недоступно";
          setTimeout(() => (btn.textContent = old), 1500);
        }
      });
    });
  }

  function initTabs() {
    document.querySelectorAll(".tabs").forEach((container) => {
      const list = container.querySelector(".tab-list");
      const buttons = Array.from(container.querySelectorAll(".tab-btn"));
      const panels = Array.from(container.querySelectorAll(".tab-panel"));
      if (list) list.setAttribute("role", "tablist");

      const activate = (idx) => {
        buttons.forEach((b, i) => {
          const active = i === idx;
          b.classList.toggle("active", active);
          b.setAttribute("role", "tab");
          b.setAttribute("aria-selected", String(active));
          b.setAttribute("tabindex", active ? "0" : "-1");
        });
        panels.forEach((p, i) => {
          p.classList.toggle("active", i === idx);
          p.setAttribute("role", "tabpanel");
        });
      };

      const initial = Math.max(0, buttons.findIndex((b) => b.classList.contains("active")));
      activate(initial);

      buttons.forEach((btn, idx) => {
        btn.addEventListener("click", () => activate(idx));
        btn.addEventListener("keydown", (e) => {
          if (e.key === "ArrowRight") {
            e.preventDefault();
            const next = (idx + 1) % buttons.length;
            activate(next);
            buttons[next].focus();
          } else if (e.key === "ArrowLeft") {
            e.preventDefault();
            const prev = (idx - 1 + buttons.length) % buttons.length;
            activate(prev);
            buttons[prev].focus();
          }
        });
      });
    });
  }

  function initQuiz() {
    const scoreBox = document.getElementById("quizScore");
    const resetBtn = document.getElementById("quizReset");
    const questions = document.querySelectorAll(".quiz-q");
    if (!questions.length) return;

    if (scoreBox) scoreBox.setAttribute("aria-live", "polite");

    let answered = 0;
    let correct = 0;
    const lockedMap = new Map();

    const updateScore = () => {
      if (!scoreBox) return;
      if (answered === 0) {
        scoreBox.textContent = `Результат: ответьте на вопросы ниже (0 из ${questions.length})`;
      } else {
        const pct = Math.round((correct / answered) * 100);
        scoreBox.textContent = `Результат: ${correct} из ${answered} (${pct}%) · всего вопросов: ${questions.length}`;
      }
    };

    questions.forEach((q, idx) => {
      const opts = q.querySelectorAll(".quiz-opt");
      const explain = q.querySelector(".quiz-explain");
      lockedMap.set(idx, false);

      opts.forEach((opt) => {
        opt.addEventListener("click", () => {
          if (lockedMap.get(idx)) return;
          lockedMap.set(idx, true);
          answered++;
          const isCorrect = opt.dataset.correct === "true";
          if (isCorrect) {
            correct++;
            opt.classList.add("correct");
          } else {
            opt.classList.add("wrong");
            q.querySelector('.quiz-opt[data-correct="true"]')?.classList.add("correct");
          }
          if (explain) explain.classList.add("show");
          updateScore();
        });
      });
    });

    if (resetBtn) {
      resetBtn.addEventListener("click", () => {
        answered = 0;
        correct = 0;
        questions.forEach((q, idx) => {
          lockedMap.set(idx, false);
          q.querySelectorAll(".quiz-opt").forEach((o) => o.classList.remove("correct", "wrong"));
          q.querySelector(".quiz-explain")?.classList.remove("show");
        });
        updateScore();
      });
    }
  }

  function initInterviewQA() {
    const cards = Array.from(document.querySelectorAll(".qa-card"));
    if (!cards.length) return;

    let activeCategory = "all";
    let activeLevel = "all";
    let onlyUnmastered = false;
    const mastered = readSet(QA_MASTERED_KEY);

    const statsEl = document.getElementById("qaStatsText");
    if (statsEl) statsEl.setAttribute("aria-live", "polite");

    const catBtns = document.querySelectorAll("[data-filter-cat]");
    const lvlBtns = document.querySelectorAll("[data-filter-lvl]");
    const unmasteredBtn = document.getElementById("filterUnmastered");
    const expandAllBtn = document.getElementById("qaExpandAll");
    const collapseAllBtn = document.getElementById("qaCollapseAll");
    const randomBtn = document.getElementById("qaRandomBtn");
    const searchInput = document.getElementById("qaFilterSearch");

    const setCardOpen = (card, isOpen) => {
      if (card.tagName === "DETAILS") card.open = isOpen;
      else card.classList.toggle("open", isOpen);
    };

    const syncMasterUI = () => {
      let visibleCount = 0;
      let masteredCount = 0;
      const query = (searchInput?.value || "").trim().toLowerCase();

      cards.forEach((card) => {
        const id = card.dataset.qaId;
        const isMastered = mastered.has(id);
        if (isMastered) masteredCount++;
        card.classList.toggle("mastered", isMastered);

        const mBtn = card.querySelector(".master-btn");
        if (mBtn) {
          mBtn.classList.toggle("is-mastered", isMastered);
          mBtn.textContent = isMastered ? "✓ Уверенно отвечаю" : "Отметить «Знаю уверенно»";
        }

        const catMatch = activeCategory === "all" || card.dataset.cat === activeCategory;
        const lvlMatch = activeLevel === "all" || card.dataset.lvl === activeLevel;
        const masteryMatch = !onlyUnmastered || !isMastered;
        const textMatch = !query || card.textContent.toLowerCase().includes(query);

        const show = catMatch && lvlMatch && masteryMatch && textMatch;
        card.classList.toggle("hidden-by-filter", !show);
        if (show) visibleCount++;
      });

      if (statsEl) {
        const pct = Math.round((masteredCount / cards.length) * 100);
        statsEl.innerHTML = `Показано: <strong>${visibleCount}</strong> из ${cards.length} · Выучено: <strong style="color:var(--green)">${masteredCount}/${cards.length} (${pct}%)</strong>`;
      }
    };

    cards.forEach((card) => {
      if (card.tagName !== "DETAILS") {
        const head = card.querySelector(".qa-head");
        if (head) head.addEventListener("click", () => card.classList.toggle("open"));
      }
      const mBtn = card.querySelector(".master-btn");
      if (mBtn) {
        mBtn.addEventListener("click", (e) => {
          e.stopPropagation();
          const id = card.dataset.qaId;
          if (mastered.has(id)) mastered.delete(id);
          else mastered.add(id);
          saveSet(QA_MASTERED_KEY, mastered);
          syncMasterUI();
        });
      }
    });

    catBtns.forEach((btn) => {
      btn.addEventListener("click", () => {
        catBtns.forEach((b) => b.classList.remove("active"));
        btn.classList.add("active");
        activeCategory = btn.dataset.filterCat;
        syncMasterUI();
      });
    });

    lvlBtns.forEach((btn) => {
      btn.addEventListener("click", () => {
        lvlBtns.forEach((b) => b.classList.remove("active"));
        btn.classList.add("active");
        activeLevel = btn.dataset.filterLvl;
        syncMasterUI();
      });
    });

    if (unmasteredBtn) {
      unmasteredBtn.addEventListener("click", () => {
        onlyUnmastered = !onlyUnmastered;
        unmasteredBtn.classList.toggle("active", onlyUnmastered);
        syncMasterUI();
      });
    }

    if (searchInput) searchInput.addEventListener("input", syncMasterUI);

    if (expandAllBtn) {
      expandAllBtn.addEventListener("click", () => {
        cards.forEach((c) => {
          if (!c.classList.contains("hidden-by-filter")) setCardOpen(c, true);
        });
      });
    }

    if (collapseAllBtn) {
      collapseAllBtn.addEventListener("click", () => {
        cards.forEach((c) => setCardOpen(c, false));
      });
    }

    if (randomBtn) {
      randomBtn.addEventListener("click", () => {
        const visible = cards.filter((c) => !c.classList.contains("hidden-by-filter"));
        if (!visible.length) return;
        const pick = visible[Math.floor(Math.random() * visible.length)];
        cards.forEach((c) => setCardOpen(c, false));
        pick.scrollIntoView({ behavior: "smooth", block: "center" });
        pick.classList.add("flash-highlight");
        setTimeout(() => pick.classList.remove("flash-highlight"), 2000);
      });
    }

    syncMasterUI();
  }

  function initChecklists() {
    const items = Array.from(document.querySelectorAll(".checklist-item[data-check-id]"));
    if (!items.length) return;
    const saved = readSet(CHECKLIST_KEY);
    const planFill = document.getElementById("planProgressFill");
    const planText = document.getElementById("planProgressText");
    const planResetBtn = document.getElementById("planResetBtn");

    const syncPlanProgress = () => {
      if (!planFill && !planText) return;
      const checkedCount = items.filter((lbl) => {
        const cb = lbl.querySelector('input[type="checkbox"]');
        return cb && cb.checked;
      }).length;
      const pct = Math.round((checkedCount / items.length) * 100);
      if (planFill) planFill.style.width = `${pct}%`;
      if (planText) planText.textContent = `Выполнено ${checkedCount} из ${items.length} шагов (${pct}%)`;
    };

    items.forEach((label) => {
      const id = label.dataset.checkId;
      const input = label.querySelector('input[type="checkbox"]');
      if (!input) return;
      if (saved.has(id)) {
        input.checked = true;
        label.classList.add("checked");
      }
      input.addEventListener("change", () => {
        if (input.checked) {
          saved.add(id);
          label.classList.add("checked");
        } else {
          saved.delete(id);
          label.classList.remove("checked");
        }
        saveSet(CHECKLIST_KEY, saved);
        syncPlanProgress();
      });
    });

    if (planResetBtn) {
      planResetBtn.addEventListener("click", () => {
        items.forEach((label) => {
          const id = label.dataset.checkId;
          const input = label.querySelector('input[type="checkbox"]');
          saved.delete(id);
          if (input) input.checked = false;
          label.classList.remove("checked");
        });
        saveSet(CHECKLIST_KEY, saved);
        syncPlanProgress();
      });
    }

    syncPlanProgress();
  }

  function initGlossary() {
    const grid = document.getElementById("glossaryGrid");
    if (!grid) return;

    const cards = Array.from(grid.querySelectorAll(".glossary-card"));
    const searchInput = document.getElementById("glossarySearch");
    const catBtns = Array.from(document.querySelectorAll("[data-gcat]")).filter((el) => el.tagName === "BUTTON");
    const alphaBar = document.getElementById("glossaryAlphaBar");
    const statsEl = document.getElementById("glossaryStats");

    let activeCat = "all";
    let activeLetter = "all";

    if (alphaBar) {
      const letters = [...new Set(cards.map((c) => c.dataset.gletter).filter(Boolean))].sort();
      alphaBar.innerHTML = `<button type="button" class="alpha-btn active" data-gletter="all">Все</button>` +
        letters.map((l) => `<button type="button" class="alpha-btn" data-gletter="${l}">${l}</button>`).join("");
      alphaBar.querySelectorAll(".alpha-btn").forEach((btn) => {
        btn.addEventListener("click", () => {
          alphaBar.querySelectorAll(".alpha-btn").forEach((b) => b.classList.remove("active"));
          btn.classList.add("active");
          activeLetter = btn.dataset.gletter;
          applyFilter();
        });
      });
    }

    const applyFilter = () => {
      const q = (searchInput ? searchInput.value : "").trim().toLowerCase();
      let visible = 0;
      cards.forEach((card) => {
        const catOk = activeCat === "all" || card.dataset.gcat === activeCat;
        const letterOk = activeLetter === "all" || card.dataset.gletter === activeLetter;
        const textOk = !q || card.textContent.toLowerCase().includes(q);
        const show = catOk && letterOk && textOk;
        card.classList.toggle("hidden-by-filter", !show);
        if (show) visible++;
      });
      if (statsEl) {
        statsEl.innerHTML = `Показано терминов: <strong>${visible}</strong> из ${cards.length}`;
      }
    };

    catBtns.forEach((btn) => {
      btn.addEventListener("click", () => {
        catBtns.forEach((b) => b.classList.remove("active"));
        btn.classList.add("active");
        activeCat = btn.dataset.gcat;
        applyFilter();
      });
    });

    if (searchInput) searchInput.addEventListener("input", applyFilter);
    applyFilter();
  }

  function initInterviewSimulator() {
    const root = document.getElementById("simRoot");
    const container = document.getElementById("simTicketContainer");
    if (!root || !container) return;

    const SIM_HISTORY_KEY = "pf_academy_sim_history";

    const THEORY_BANK = [
      { lvl: "middle", cat: ".NET / CLR", q: "В чём разница между ValueTask<T> и Task<T>, и какие 2 вещи категорически запрещено делать с ValueTask?", a: "ValueTask<T> — структура, избегающая аллокации Task<T> на горячих синхронных путях (>80% hit rate). Запрещено: 1) await-ить дважды; 2) вызывать .Result/.GetAwaiter().GetResult() до IsCompleted (может вернуть IValueTaskSource обратно в пул).", href: "dotnet-runtime-async.html#t3-2" },
      { lvl: "middle", cat: "ASP.NET Core", q: "Что такое Captive Dependency в DI и как механически поймать её на старте приложения?", a: "Singleton захватывает Scoped-зависимость (например DbContext), из-за чего она живёт вечно и ломает потокобезопасность. Ловится через ValidateScopes = true и ValidateOnBuild = true (или автотест DI-контейнера).", href: "aspnet-di-middleware.html#t4-1" },
      { lvl: "senior", cat: ".NET / GC", q: "Зачем в контейнере Kubernetes задавать DOTNET_GCHeapHardLimitPercent=0x4B и что произойдёт без него?", a: "0x4B = 75% в HEX. Без лимита управляемая куча + нативная память (JIT, стеки потоков, Npgsql/OpenSSL буферы) превысят memory.max cgroups v2, и Linux OOM Killer убьёт под с Exit Code 137.", href: "dotnet-runtime-async.html#t3-6" },
      { lvl: "senior", cat: "Профилирование", q: "В проде на поде .NET память линейно растёт до OOMKill, а CPU в норме. Назовите точный пошаговый план диагностики без рестарта.", a: "1) dotnet-counters (смотреть GC Heap Size, Gen 2, LOH); 2) снять два dotnet-gcdump с интервалом 5–10 мин и сравнить diff retention path в Visual Studio / PerfView; 3) если нативная утечка (Working Set >> Managed Heap) — проверять HttpClient/Unmanaged/MemoryStream.", href: "profiling-diagnostics.html#t6-3" },
      { lvl: "staff", cat: "Linux / K8s", q: "Почему слишком жёсткий limits.cpu в Kubernetes взрывает P99 latency в .NET API даже при средней утилизации CPU 35%?", a: "CFS CPU Throttling в cgroups v2 делит квоту на 100 мс периоды. Многопоточный Server GC или всплеск ThreadPool сжигает квоту за 15 мс, после чего ядро замораживает все потоки процесса на оставшиеся 85 мс.", href: "linux-os-internals.html#t7-2" },
      { lvl: "middle", cat: "PostgreSQL", q: "Как работает MVCC в PostgreSQL (xmin/xmax) и почему долгая idle-in-transaction сессия опасна для всей базы?", a: "Каждая версия строки хранит xmin/xmax. Долгая открытая транзакция удерживает глобальный горизонт видимости, не давая autovacuum удалять мёртвые кортежи → table bloat, деградация индексов и риск XID wraparound.", href: "databases-sql.html#t5-1" },
      { lvl: "senior", cat: "PostgreSQL", q: "Чем Keyset (Cursor) Pagination лучше OFFSET на 100-тысячной странице, и как корректно обработать неуникальный created_at?", a: "OFFSET заставляет БД сканировать и выбрасывать N строк (O(N)) и даёт дубли/пропуски при вставках. Keyset использует составной индекс (created_at DESC, id DESC) с условием (created_at, id) < ($1, $2) за O(log N).", href: "databases-sql.html#t5-3" },
      { lvl: "senior", cat: "MS SQL Server", q: "В чём ключевое отличие Read Committed в MS SQL по умолчанию от PostgreSQL, и что такое Lock Escalation?", a: "В MS SQL Read Committed пессимистичный (читатели берут Shared locks и блокируются писателями) — нужно включать RCSI (версии в tempdb). При ~5000 строчных блокировках MS SQL повышает их до TAB lock — поэтому массовый DELETE делают батчами TOP (1000) WITH (ROWLOCK).", href: "mssql-deep-dive.html#t7-2" },
      { lvl: "senior", cat: "MongoDB", q: "Как сделать идемпотентную проекцию Read-модели в MongoDB при доставке событий не по порядку (out-of-order)?", a: "Атомарный Watermark Upsert: фильтр { _id: id, lastVersion: { $lt: evt.Version } } с upsert: true. Если пришло старое или повторное событие, MongoDB пытается вставить дубль _id и бросает код 11000 (DuplicateKey), который безопасно игнорируется.", href: "mongodb-deep-dive.html#t8-3" },
      { lvl: "middle", cat: "Redis", q: "Почему в продакшен Redis нельзя вызывать KEYS * и какую политику eviction выбрать для хранилища сессий vs кэша витрины?", a: "Redis исполняет команды в одном потоке — KEYS * O(N) заморозит весь кластер. Для сессий — noeviction (нельзя молча выкидывать активных пользователей), для кэша витрины — allkeys-lru / allkeys-lfu.", href: "redis-deep-dive.html#t9-2" },
      { lvl: "senior", cat: "Kafka", q: "Какие 4 настройки продюсера и консьюмера Kafka обязательны в финансовом/заказном контуре, чтобы не терять сообщения и не ловить стоп-мир?", a: "Producer: acks=all + EnableIdempotence=true (+ min.insync.replicas=2 на брокере). Consumer: PartitionAssignmentStrategy=CooperativeSticky + EnableAutoCommit=false + EnableAutoOffsetStore=false (ручной commit строго после обработки/Inbox).", href: "kafka-deep-dive.html#t14-3" },
      { lvl: "senior", cat: "RabbitMQ", q: "Зачем в RabbitMQ одновременно нужны Publisher Confirms, mandatory: true и ограничение prefetch_count (QoS)?", a: "Publisher Confirms подтверждают запись на диск/Quorum; mandatory: true ловит немаршрутизируемые сообщения (BasicReturn); prefetch_count не даёт брокеру залить тысячи сообщений в RAM одного медленного консьюмера (backpressure).", href: "rabbitmq-deep-dive.html#t15-3" },
      { lvl: "staff", cat: "MassTransit / Saga", q: "Что такое Pivot Transaction в OrderSagaStateMachine и как защититься от гонки компенсации с поздним ответом оплаты?", a: "Pivot (AwaitingCapture) — точка невозврата: до неё при ошибке выполняем компенсирующие транзакции (ReleaseStock), после — только forward-ретраи. Гонки отсекаются оптимистической версией саги + CompensationVersion / таймаут-воркером.", href: "masstransit-deep-dive.html#t16-4" },
      { lvl: "staff", cat: "DDIA / Distributed", q: "Почему распределённой блокировки в Redis (даже Redlock) недостаточно для гарантии эксклюзивной записи в БД, и как решает проблему Fencing Token?", a: "Клиент А может уйти в Stop-the-World GC-паузу, TTL лока истечёт, клиент B возьмёт лок и запишет данные, после чего проснувшийся A перезапишет их. Нужен монотонный Fencing Token, который проверяет само хранилище.", href: "distributed-systems-ddia.html#t16-2" },
      { lvl: "middle", cat: "C# / Паттерны", q: "Как реализован CQRS в ProductsFlow без MediatR и какие преимущества даёт связка Scrutor + декораторы?", a: "Тонкие интерфейсы ICommandHandler / IQueryHandler + регистрация через Scrutor и декораторы (Logging, Validation, Metrics). Ноль скрытой рефлексии на каждом вызове, явный стек вызовов, простая отладка и AOT-дружелюбность.", href: "patterns-solid.html#t14-2" },
      { lvl: "middle", cat: "Сети / gRPC", q: "Почему стандартный Kubernetes Service (ClusterIP) плохо балансирует gRPC-трафик между подами?", a: "ClusterIP (iptables/IPVS) работает на L4 (TCP): HTTP/2 мультиплексирует тысячи RPC внутри одного долгоживущего TCP-соединения, поэтому все запросы прилипают к одному поду. Нужен L7 балансировщик (Envoy/Linkerd) или клиентский round-robin по Headless Service.", href: "networking-protocols-grpc.html#t17-5" },
      { lvl: "senior", cat: "Security / BFF", q: "Почему Storefront хранит токены Web-пользователей в Redis (AES-256-GCM) за __Host- cookie, а не в localStorage браузера?", a: "Любая XSS-уязвимость мгновенно крадёт токены из localStorage. HttpOnly + Secure + SameSite + __Host- cookie недоступна JS, а шифрование в Redis защищает токены даже при компрометации кэша. Дополнительно проверяются Origin + CSRF-токен.", href: "storefront-auth.html#channels" },
      { lvl: "staff", cat: "Highload / Resilience", q: "Что такое Retry Storm и как 5% Retry Budget + Circuit Breaker спасают платформу при деградации downstream?", a: "Если 3 слоя сервисов делают по 3 ретрая, при частичном отказе трафик умножается в 3³ = 27 раз, добивая downstream. Retry Budget разрешает ретраи только если их доля < 5% от живых запросов, а Circuit Breaker мгновенно обрубает трафик в Open.", href: "highload-p0-p4.html#resilience" },
      { lvl: "senior", cat: "Observability", q: "Почему добавление user_id или order_id в лейблы Prometheus-метрики может уронить мониторинг, и как правильно связывать метрики с логами?", a: "High Cardinality создаёт миллионы time series и вызывает OOM в Prometheus TSDB. В метриках — только низкокардинальные лейблы (route template, status class), а user_id/order_id живут в structured logs и OpenTelemetry trace spans (связь через traceparent / Exemplars).", href: "observability-devops.html#otel" },
      { lvl: "middle", cat: "Kubernetes / CI/CD", q: "Зачем в Deployment нужен preStop: sleep 5 при rolling update, если у приложения уже есть graceful shutdown по SIGTERM?", a: "Удаление пода из Endpoints (kube-proxy / Ingress) происходит асинхронно параллельно отправке SIGTERM. Без preStop sleep 5 Kestrel закроет сокет раньше, чем балансировщик перестанет слать новые запросы → всплеск 502/504 при каждом деплое.", href: "cicd-k8s-gitops.html#t12-2" }
    ];

    const CODEREVIEW_BANK = [
      {
        title: "Найди 4 бага в фоновом воркере Outbox",
        code: `public async Task RunAsync(CancellationToken ct)\n{\n    while (!ct.IsCancellationRequested)\n    {\n        var msgs = await _db.Outbox.Where(x => !x.Sent).Take(50).ToListAsync();\n        foreach (var m in msgs)\n        {\n            await _broker.PublishAsync(m.Payload);\n            m.Sent = true;\n        }\n        await _db.SaveChangesAsync();\n    }\n}`,
        answer: "1) Нет FOR UPDATE SKIP LOCKED — 2 реплики отправят дубли. 2) Нет ORDER BY — недетерминированный порядок. 3) Нет ct в EF/Publish и нет паузы/LISTEN при пустом батче (hot spin loop 100% CPU). 4) SaveChangesAsync вне цикла по одному/батчи без транзакции и без Retry/DLQ: падение на 30-м сообщении повторно отправит 1–29.",
        href: "interview-livecoding.html#codereview"
      },
      {
        title: "Найди 3 критических бага в HTTP-клиенте и кэше",
        code: `public async Task<ProductDto> GetProduct(Guid id)\n{\n    if (_cache.TryGetValue(id, out ProductDto dto)) return dto;\n    using var http = new HttpClient();\n    var resp = http.GetAsync($"http://catalog/items/{id}").Result;\n    dto = await resp.Content.ReadFromJsonAsync<ProductDto>();\n    _cache.Set(id, dto, TimeSpan.FromMinutes(10));\n    return dto;\n}`,
        answer: "1) new HttpClient() на каждый запрос → Socket Exhaustion (TIME_WAIT). 2) .Result блокирует поток ThreadPool → ThreadPool Starvation / Deadlock. 3) Нет Single-Flight (Cache Stampede на горячем ключе) и нет CancellationToken / проверки resp.IsSuccessStatusCode.",
        href: "dotnet-runtime-async.html#t3-5"
      },
      {
        title: "Найди 3 уязвимости в проверке вебхука и авторизации",
        code: `app.MapGet("/api/orders/{id}", async (Guid id, OrderDb db, HttpRequest req) =>\n{\n    var sig = req.Headers["X-Sig"].ToString();\n    if (sig != ComputeHmac(id.ToString())) return Results.Unauthorized();\n    var order = await db.Orders.FirstOrDefaultAsync(x => x.Id == id);\n    return Results.Ok(order);\n});`,
        answer: "1) Строковое сравнение sig != ... уязвимо к Timing Attack — нужен CryptographicOperations.FixedTimeEquals. 2) BOLA/IDOR: не проверяется принадлежность заказа текущему пользователю. 3) Возврат доменной сущности EF напрямую (Over-posting / утечка внутренних полей) и возврат 200 null вместо 404.",
        href: "security-auth-cryptography.html#t18-4"
      },
      {
        title: "Найди 3 проблемы в массовой очистке таблицы MS SQL / PostgreSQL",
        code: `DELETE FROM outbox_messages WHERE processed_at < NOW() - INTERVAL '7 days';`,
        answer: "1) Один гигантский DELETE держит блокировки и раздувает WAL / Lock Escalation в MS SQL. 2) Может положить репликацию (replication lag) и забить диск WAL. 3) Правильно: батчевое удаление по 1000–5000 строк в цикле (DELETE TOP (1000) WITH (ROWLOCK) в MSSQL или CTE LIMIT 1000 в PG) либо партиционирование по дате + DROP PARTITION.",
        href: "mssql-deep-dive.html#t7-6"
      }
    ];

    const INCIDENT_BANK = [
      {
        title: "Прод горит: после релиза Order API резко вырос P99 с 80 мс до 4.5 сек, поды перезапускаются с Exit 137",
        answer: "Проверяем: 1) kubectl describe pod (OOMKilled = 137) и метрики RAM vs DOTNET_GCHeapHardLimitPercent=0x4B; 2) dotnet-counters (LOH, Gen 2, % Time in GC) и diff двух dotnet-gcdump; 3) проверяем limits.cpu (CFS throttling) и последние PR на предмет кэша без eviction / ToListAsync() без LIMIT / утечки Stream.",
        href: "profiling-diagnostics.html#t6-3"
      },
      {
        title: "Прод горит: Redis упал на 3 минуты — Storefront Web отдаёт 500, но iOS и публичный каталог тоже легли",
        answer: "Нарушена изоляция отказа (Blast Radius). Для каталога нужен Fail-Open (деградация в кэш памяти / gRPC Catalog с Circuit Breaker и Single-Flight), для iOS Bearer JWT не должен зависеть от Redis-сессий Web. В StackExchange.Redis обязательно AbortOnConnectFail=false и короткий syncTimeout/asyncTimeout.",
        href: "redis-deep-dive.html#t9-6"
      },
      {
        title: "Прод горит: Consumer Lag в Kafka у Inventory вырос до 200k сообщений, 1 из 6 партиций стоит колом",
        answer: "Классический Poison Pill в одной партиции: одно битое сообщение бесконечно падает и перезапускает ретрай, блокируя коммит offset для всей партиции. Лечение: разделить transient vs non-transient ошибки, ограничить число ретраев, отправлять poison pill в DLT (Dead-Letter Topic) с сохранением заголовков и двигать offset дальше.",
        href: "kafka-deep-dive.html#t14-6"
      },
      {
        title: "Прод горит: во время распродажи с одного пользователя дважды списались деньги и создались два заказа",
        answer: "Двойной клик или ретрай сети без идемпотентности. Решение: обязательный Idempotency-Key с хэшем payload в одной ACID-транзакции с созданием заказа (UNIQUE constraint → PG 23505), плюс оптимистическая блокировка cart_version, плюс идемпотентный ключ на стороне платежного шлюза.",
        href: "storefront-auth.html#checkout"
      }
    ];

    const SD_BANK = [
      {
        title: "Спроектировать Checkout на 500 RPS пик с защитой от двойного списания и падения Catalog/Payment",
        answer: "Ключевые блоки: 1) Little's Law: 500 RPS × 0.1с = 50 concurrent (пул PG 60–80). 2) 3-фазный Checkout: идемпотентность (7d Redis / 90d PG) → вызов Catalog вне транзакции БД (нет удержания коннекта PG на сети) → одна ACID-транзакция Order + Idempotency + Outbox. 3) Сага MassTransit с Pivot AwaitingCapture, CompensationVersion и таймаутами.",
        href: "interview-system-design.html#sd-checkout"
      },
      {
        title: "Спроектировать публичную витрину каталога на 10 000 RPS чтения и 20 RPS записи (обновление цен)",
        answer: "Ключевые блоки: 1) CQRS Read-модель (PostgreSQL Read-Replicas + OpenSearch для полнотекста). 2) Многослойный кэш: CDN/ETag 304 → L1 MemoryCache (короткий TTL + jitter) → L2 Redis (Single-Flight против Cache Stampede, Fail-Open). 3) Кросс-под инвалидация через RabbitMQ / PostgreSQL LISTEN/NOTIFY.",
        href: "interview-system-design.html#sd-catalog"
      },
      {
        title: "Спроектировать распределённый Rate Limiter для Storefront API на 20 подах в Kubernetes",
        answer: "Ключевые блоки: 1) ForwardedHeaders + KnownIPNetworks (реальный IP клиента, защита от спуфинга X-Forwarded-For). 2) Алгоритм Sliding Window Counter или Token Bucket на атомарном Lua-скрипте в Redis (1 RTT). 3) Раздельные политики (strict-write / search / upload), 429 + Retry-After, Fail-Open локальный fallback при отказе Redis.",
        href: "aspnet-di-middleware.html#t4-5"
      },
      {
        title: "Спроектировать масштабируемый приёмник Webhooks (Telegram / Payment) на 4+ репликах без потери событий",
        answer: "Ключевые блоки: 1) Быстрый HTTP-приёмник: проверка HMAC FixedTimeEquals → быстрая запись в webhook_inbox (UNIQUE по external_event_id) → немедленный 200 OK (<50 мс). 2) Пул воркеров разбирает батчи через SELECT ... FOR UPDATE SKIP LOCKED с экспоненциальным backoff и DLQ.",
        href: "messaging-sagas.html#outbox"
      }
    ];

    let selectedLevel = "senior";
    let totalSeconds = 45 * 60;
    let remainingSeconds = totalSeconds;
    let timerId = null;
    let currentTicketCount = 8;

    const timerDisplay = document.getElementById("simTimerDisplay");
    const startBtn = document.getElementById("simStartBtn");
    const pauseBtn = document.getElementById("simPauseBtn");
    const resetBtn = document.getElementById("simResetBtn");
    const genBtn = document.getElementById("simGenerateBtn");
    const saveBtn = document.getElementById("simSaveResultBtn");
    const scorePill = document.getElementById("simScorePill");
    const progressFill = document.getElementById("simProgressFill");
    const verdictEl = document.getElementById("simVerdict");
    const historyEl = document.getElementById("simHistoryList");

    const formatTime = (sec) => {
      const m = Math.floor(sec / 60);
      const s = sec % 60;
      return `${String(m).padStart(2, "0")}:${String(s).padStart(2, "0")}`;
    };

    const updateTimerUI = () => {
      if (!timerDisplay) return;
      timerDisplay.textContent = formatTime(remainingSeconds);
      timerDisplay.classList.toggle("urgent", remainingSeconds > 0 && remainingSeconds <= 300);
    };

    const stopTimer = () => {
      if (timerId) {
        clearInterval(timerId);
        timerId = null;
      }
    };

    if (startBtn) {
      startBtn.addEventListener("click", () => {
        if (timerId) return;
        if (remainingSeconds <= 0) remainingSeconds = totalSeconds;
        timerId = setInterval(() => {
          remainingSeconds = Math.max(0, remainingSeconds - 1);
          updateTimerUI();
          if (remainingSeconds === 0) {
            stopTimer();
            if (verdictEl) verdictEl.textContent = "Время вышло! Сверьтесь с чекпоинтами и зафиксируйте результат попытки.";
          }
        }, 1000);
      });
    }

    if (pauseBtn) pauseBtn.addEventListener("click", stopTimer);

    if (resetBtn) {
      resetBtn.addEventListener("click", () => {
        stopTimer();
        remainingSeconds = totalSeconds;
        updateTimerUI();
      });
    }

    document.querySelectorAll("[data-sim-level]").forEach((btn) => {
      btn.addEventListener("click", () => {
        document.querySelectorAll("[data-sim-level]").forEach((b) => b.classList.remove("active"));
        btn.classList.add("active");
        selectedLevel = btn.dataset.simLevel;
        generateTicket();
      });
    });

    document.querySelectorAll("[data-sim-min]").forEach((btn) => {
      btn.addEventListener("click", () => {
        document.querySelectorAll("[data-sim-min]").forEach((b) => b.classList.remove("active"));
        btn.classList.add("active");
        stopTimer();
        totalSeconds = Number(btn.dataset.simMin) * 60;
        remainingSeconds = totalSeconds;
        updateTimerUI();
      });
    });

    const shuffle = (arr) => {
      const copy = [...arr];
      for (let i = copy.length - 1; i > 0; i--) {
        const j = Math.floor(Math.random() * (i + 1));
        [copy[i], copy[j]] = [copy[j], copy[i]];
      }
      return copy;
    };

    const escapeHtml = (str) =>
      str.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;");

    const updateScoreUI = () => {
      const checks = Array.from(container.querySelectorAll(".sim-item-check"));
      const confident = checks.filter((c) => c.checked).length;
      const total = checks.length || currentTicketCount;
      const pct = Math.round((confident / total) * 100);

      if (scorePill) scorePill.textContent = `Уверенных ответов: ${confident} / ${total} (${pct}%)`;
      if (progressFill) progressFill.style.width = `${pct}%`;

      if (verdictEl) {
        if (confident === 0) {
          verdictEl.textContent = "Отмечайте галочкой пункты, на которые вы уверенно ответили вслух до открытия подсказки.";
        } else if (pct >= 85) {
          verdictEl.innerHTML = `<strong style="color:var(--green)">Отличный уровень (${pct}%)</strong> — уверенная готовность к интервью уровня ${selectedLevel.toUpperCase()}.`;
        } else if (pct >= 60) {
          verdictEl.innerHTML = `<strong style="color:var(--amber)">Рабочий уровень (${pct}%)</strong> — закройте 2–3 просевших пункта по ссылкам на главы.`;
        } else {
          verdictEl.innerHTML = `<strong style="color:var(--red)">Нужно усилить базу (${pct}%)</strong> — разберите проваленные темы и прогоните новый билет.`;
        }
      }
    };

    const generateTicket = () => {
      let pool = THEORY_BANK;
      if (selectedLevel === "middle") {
        pool = THEORY_BANK.filter((q) => q.lvl === "middle" || q.lvl === "senior");
      } else if (selectedLevel === "staff") {
        pool = THEORY_BANK.filter((q) => q.lvl === "senior" || q.lvl === "staff");
      }
      const pickedTheory = shuffle(pool).slice(0, 5);
      const pickedCR = shuffle(CODEREVIEW_BANK)[0];
      const pickedInc = shuffle(INCIDENT_BANK)[0];
      const pickedSD = shuffle(SD_BANK)[0];

      const theoryHtml = pickedTheory
        .map(
          (item, i) => `
          <article class="sim-ticket-card">
            <div class="sim-ticket-head">
              <div class="sim-ticket-meta">
                <span class="badge blue">Вопрос ${i + 1} · ${item.cat}</span>
                <span class="badge">${item.lvl.toUpperCase()}</span>
              </div>
              <label class="sim-check-label"><input type="checkbox" class="sim-item-check" /> Ответил уверенно</label>
            </div>
            <h3 style="margin:4px 0 10px;font-size:16.5px;">${escapeHtml(item.q)}</h3>
            <details class="reveal-box">
              <summary class="reveal-trigger">Показать чекпоинты сильного ответа</summary>
              <div class="reveal-body">
                <p style="margin:0 0 8px;">${escapeHtml(item.a)}</p>
                <a class="repo-link" href="${item.href}">Открыть полный разбор в главе →</a>
              </div>
            </details>
          </article>`
        )
        .join("");

      container.innerHTML = `
        <div class="sim-ticket-section">
          <h2>Часть 1. Теория и глубина (5 вопросов · ~15 мин)</h2>
          ${theoryHtml}
        </div>

        <div class="sim-ticket-section">
          <h2>Часть 2. Code Review (1 задача · ~8 мин)</h2>
          <article class="sim-ticket-card">
            <div class="sim-ticket-head">
              <span class="badge blue">Пункт 6 · Code Review</span>
              <label class="sim-check-label"><input type="checkbox" class="sim-item-check" /> Нашёл ключевые баги</label>
            </div>
            <h3 style="margin:4px 0 10px;font-size:16.5px;">${escapeHtml(pickedCR.title)}</h3>
            <div class="code-block" style="margin:10px 0;">
              <div class="code-header"><span>Snippet для ревью</span></div>
              <pre><code>${escapeHtml(pickedCR.code)}</code></pre>
            </div>
            <details class="reveal-box">
              <summary class="reveal-trigger">Показать эталонный разбор багов</summary>
              <div class="reveal-body">
                <p style="margin:0 0 8px;">${escapeHtml(pickedCR.answer)}</p>
                <a class="repo-link" href="${pickedCR.href}">Больше задач Code Review →</a>
              </div>
            </details>
          </article>
        </div>

        <div class="sim-ticket-section">
          <h2>Часть 3. Продакшен-инцидент «Прод горит» (1 кейс · ~7 мин)</h2>
          <article class="sim-ticket-card">
            <div class="sim-ticket-head">
              <span class="badge">Пункт 7 · Troubleshooting</span>
              <label class="sim-check-label"><input type="checkbox" class="sim-item-check" /> Назвал план диагностики</label>
            </div>
            <h3 style="margin:4px 0 10px;font-size:16.5px;">${escapeHtml(pickedInc.title)}</h3>
            <details class="reveal-box">
              <summary class="reveal-trigger">Показать чекпоинты расследования</summary>
              <div class="reveal-body">
                <p style="margin:0 0 8px;">${escapeHtml(pickedInc.answer)}</p>
                <a class="repo-link" href="${pickedInc.href}">Перейти к разбору темы →</a>
              </div>
            </details>
          </article>
        </div>

        <div class="sim-ticket-section">
          <h2>Часть 4. System Design мини-кейс (1 задача · ~15 мин)</h2>
          <article class="sim-ticket-card">
            <div class="sim-ticket-head">
              <span class="badge green">Пункт 8 · System Design</span>
              <label class="sim-check-label"><input type="checkbox" class="sim-item-check" /> Спроектировал с цифрами</label>
            </div>
            <h3 style="margin:4px 0 10px;font-size:16.5px;">${escapeHtml(pickedSD.title)}</h3>
            <details class="reveal-box">
              <summary class="reveal-trigger">Показать ключевые архитектурные блоки</summary>
              <div class="reveal-body">
                <p style="margin:0 0 8px;">${escapeHtml(pickedSD.answer)}</p>
                <a class="repo-link" href="${pickedSD.href}">Подробный System Design разбор →</a>
              </div>
            </details>
          </article>
        </div>`;

      container.querySelectorAll(".sim-item-check").forEach((cb) => {
        cb.addEventListener("change", () => {
          const card = cb.closest(".sim-ticket-card");
          if (card) card.classList.toggle("confident", cb.checked);
          updateScoreUI();
        });
      });

      updateScoreUI();
    };

    const renderHistory = () => {
      if (!historyEl) return;
      let rows = [];
      try {
        rows = JSON.parse(localStorage.getItem(SIM_HISTORY_KEY) || "[]");
      } catch {
        rows = [];
      }
      if (!rows.length) {
        historyEl.innerHTML = '<div class="sim-history-row"><span class="muted">Пока нет сохранённых попыток. Пройдите билет и нажмите «Зафиксировать результат попытки».</span></div>';
        return;
      }
      historyEl.innerHTML = rows
        .map(
          (r) => `
          <div class="sim-history-row tabular">
            <span><strong>${r.date}</strong> · Грейд: <span class="badge">${r.level.toUpperCase()}</span></span>
            <span>Результат: <strong>${r.score}/${r.total} (${r.pct}%)</strong> · Остаток таймера: ${r.left}</span>
          </div>`
        )
        .join("");
    };

    if (genBtn) genBtn.addEventListener("click", generateTicket);

    if (saveBtn) {
      saveBtn.addEventListener("click", () => {
        const checks = Array.from(container.querySelectorAll(".sim-item-check"));
        const score = checks.filter((c) => c.checked).length;
        const total = checks.length || 8;
        const pct = Math.round((score / total) * 100);
        let rows = [];
        try {
          rows = JSON.parse(localStorage.getItem(SIM_HISTORY_KEY) || "[]");
        } catch {
          rows = [];
        }
        rows.unshift({
          date: new Date().toLocaleString("ru-RU", { day: "2-digit", month: "2-digit", hour: "2-digit", minute: "2-digit" }),
          level: selectedLevel,
          score,
          total,
          pct,
          left: formatTime(remainingSeconds)
        });
        localStorage.setItem(SIM_HISTORY_KEY, JSON.stringify(rows.slice(0, 10)));
        renderHistory();
      });
    }

    updateTimerUI();
    generateTicket();
    renderHistory();
  }

  function initSdCalculator() {
    const root = document.getElementById("sdCalcRoot");
    if (!root) return;

    const PRESETS = {
      checkout: { dau: 500000, reqPerUser: 20, peakFactor: 4, writePct: 15, latencyMs: 80, payloadKb: 4, years: 3, rf: 3 },
      catalog: { dau: 4000000, reqPerUser: 60, peakFactor: 4, writePct: 2, latencyMs: 25, payloadKb: 12, years: 2, rf: 3 },
      webhooks: { dau: 2000000, reqPerUser: 150, peakFactor: 5, writePct: 80, latencyMs: 40, payloadKb: 2, years: 1, rf: 3 },
      b2b: { dau: 25000, reqPerUser: 40, peakFactor: 3, writePct: 25, latencyMs: 120, payloadKb: 8, years: 5, rf: 3 }
    };

    const el = (id) => document.getElementById(id);
    const inputs = {
      dau: el("calcDau"),
      reqPerUser: el("calcReqPerUser"),
      peakFactor: el("calcPeakFactor"),
      writePct: el("calcWritePct"),
      latencyMs: el("calcLatencyMs"),
      payloadKb: el("calcPayloadKb"),
      years: el("calcYears"),
      rf: el("calcRf")
    };

    const fmtNum = (n) => {
      if (n >= 1e6) return (n / 1e6).toFixed(2) + "M";
      if (n >= 1e3) return (n / 1e3).toFixed(1) + "K";
      return Math.round(n).toString();
    };

    const fmtBytesGb = (gb) => (gb >= 1024 ? `${(gb / 1024).toFixed(2)} ТБ` : `${gb.toFixed(1)} ГБ`);

    const recalc = () => {
      const dau = Math.max(1, Number(inputs.dau.value) || 0);
      const reqPerUser = Math.max(1, Number(inputs.reqPerUser.value) || 0);
      const peakFactor = Math.max(1, Number(inputs.peakFactor.value) || 1);
      const writePct = Math.min(100, Math.max(1, Number(inputs.writePct.value) || 1));
      const latencyMs = Math.max(1, Number(inputs.latencyMs.value) || 1);
      const payloadKb = Math.max(0.1, Number(inputs.payloadKb.value) || 1);
      const years = Math.max(0.5, Number(inputs.years.value) || 1);
      const rf = Math.max(1, Number(inputs.rf.value) || 1);

      const reqPerDay = dau * reqPerUser;
      const avgRps = reqPerDay / 86400;
      const peakRps = avgRps * peakFactor;
      const peakWriteRps = peakRps * (writePct / 100);
      const peakReadRps = peakRps - peakWriteRps;

      const concurrency = peakRps * (latencyMs / 1000);
      const pgPool = Math.max(10, Math.ceil(concurrency * 1.4));
      const apiPods = Math.max(2, Math.ceil(peakRps / 800));

      const peakMbSec = (peakRps * payloadKb) / 1024;
      const peakMbps = peakMbSec * 8;

      const writesPerDay = reqPerDay * (writePct / 100);
      const rawGbPerYear = (writesPerDay * payloadKb * 365) / (1024 * 1024);
      const totalGb = rawGbPerYear * years * 1.4 * rf; // 1.4x indexes + overhead

      const hotDailyReadsGb = (reqPerDay * (1 - writePct / 100) * payloadKb * 0.2) / (1024 * 1024);
      const redisRamGb = Math.max(0.5, Math.min(512, hotDailyReadsGb * 1.3));

      const kafkaPartitions = Math.max(3, Math.ceil(peakWriteRps / 1000));

      el("outPeakRps").textContent = `${fmtNum(peakRps)} RPS`;
      el("outAvgRps").textContent = `Avg ${fmtNum(avgRps)} RPS · Read ${fmtNum(peakReadRps)} / Write ${fmtNum(peakWriteRps)}`;
      el("outConcurrency").textContent = `${Math.max(1, Math.ceil(concurrency))} in-flight`;
      el("outPoolHint").textContent = `Concurrency (Закон Литтла) · PG Pool ≈ ${pgPool}`;
      el("outBandwidth").textContent = `${peakMbSec.toFixed(1)} МБ/с`;
      el("outStorage").textContent = fmtBytesGb(totalGb);
      el("outStorageSub").textContent = `За ${years} г. (×1.4 индексы, RF=${rf})`;

      el("sdInfraList").innerHTML = `
        <li><strong>API-поды (.NET 10 Kestrel):</strong> минимум <strong>${apiPods} реплик</strong> (с запасом PDB + HPA по CPU 65%)</li>
        <li><strong>PostgreSQL пул соединений:</strong> суммарно ~<strong>${pgPool}</strong> активных соединений (или PgBouncer в Transaction mode)</li>
        <li><strong>Сетевая полоса:</strong> ~<strong>${peakMbSec.toFixed(1)} МБ/с</strong> (${peakMbps.toFixed(0)} Мбит/с) на пике</li>
        <li><strong>Redis 8.2 (правило 80/20):</strong> ~<strong>${redisRamGb.toFixed(1)} ГБ RAM</strong> (с запасом ×1.3 на структуры и COW <code>fork()</code>)</li>
        <li><strong>Apache Kafka:</strong> минимум <strong>${kafkaPartitions} партиций</strong> на топик событий (из расчёта ~1000 msg/s на консьюмер-поток)</li>
      `;

      el("sdFormulas").innerHTML = `
        <div class="formula-row">1. Req/day = ${fmtNum(dau)} × ${reqPerUser} = ${fmtNum(reqPerDay)} → Avg = ${avgRps.toFixed(1)} RPS</div>
        <div class="formula-row">2. Peak RPS = ${avgRps.toFixed(1)} × ${peakFactor} = ${peakRps.toFixed(1)} RPS (Write ${peakWriteRps.toFixed(1)} RPS)</div>
        <div class="formula-row">3. Little's Law: L = ${peakRps.toFixed(1)} × ${(latencyMs / 1000).toFixed(3)}s = ${concurrency.toFixed(1)} concurrent</div>
        <div class="formula-row">4. Disk = ${fmtNum(writesPerDay)} writes/d × ${payloadKb}KB × 365 × ${years}y × 1.4 × RF(${rf}) = ${fmtBytesGb(totalGb)}</div>
      `;
    };

    Object.values(inputs).forEach((inp) => {
      if (inp) inp.addEventListener("input", recalc);
    });

    document.querySelectorAll("[data-preset]").forEach((btn) => {
      btn.addEventListener("click", () => {
        document.querySelectorAll("[data-preset]").forEach((b) => b.classList.remove("active"));
        btn.classList.add("active");
        const p = PRESETS[btn.dataset.preset];
        if (!p) return;
        Object.keys(p).forEach((k) => {
          if (inputs[k]) inputs[k].value = p[k];
        });
        recalc();
      });
    });

    recalc();
  }

  function initSagaVisualizer() {
    const root = document.getElementById("sagaVisRoot");
    const pipelineEl = document.getElementById("sagaPipeline");
    if (!root || !pipelineEl) return;

    const SCENARIOS = {
      happy: [
        {
          phase: "Фаза 1 · Storefront BFF",
          title: "Проверка Auth + CSRF + Idempotency-Key",
          sub: "POST /api/web/v1/orders/checkout",
          status: "done",
          desc: "Storefront проверяет Origin, X-CSRF-Token, расшифровывает __Host-pf_session в Redis (AES-256-GCM) и обменивает токен через Keycloak Token Exchange V2 (Single-Flight).",
          inv: "Долгоживущие ключи идемпотентности (7d Redis / 90d PG) защищают от двойного клика ещё до старта саги.",
          ledger: { order: "Cart v14 (Draft)", outbox: "Пусто", inventory: "Available: 10, Reserved: 0", payment: "None" }
        },
        {
          phase: "Фаза 2 · Вне транзакции БД",
          title: "Авторитетная котировка в Catalog (gRPC)",
          sub: "QuoteCheckoutItems :8081",
          status: "done",
          desc: "Order вызывает Catalog по внутреннему gRPC h2c для проверки актуальных цен и доступности SKU. Соединение PostgreSQL при этом НЕ удерживается.",
          inv: "Запрет сетевых RPC внутри транзакции БД спасает пул Npgsql от исчерпания по закону Литтла.",
          ledger: { order: "Cart v14 (Quote OK: 12 900 ₽)", outbox: "Пусто", inventory: "Available: 10, Reserved: 0", payment: "None" }
        },
        {
          phase: "Фаза 3 · ACID-транзакция",
          title: "Order + Idempotency + Outbox в 1 COMMIT",
          sub: "OrderStatus = Pending",
          status: "done",
          desc: "В одной локальной транзакции PostgreSQL сохраняются заказ, Idempotency-Key (с хэшем payload), очистка корзины и запись StartOrderSaga в outbox_messages (с traceparent).",
          inv: "Transactional Outbox полностью исключает проблему Dual-Write между БД и Kafka.",
          ledger: { order: "Order #4821 · Pending", outbox: "StartOrderSaga (Pending → Kafka)", inventory: "Available: 10, Reserved: 0", payment: "None" }
        },
        {
          phase: "Шаг Саги 1 · Inventory",
          title: "ReserveStock (Мягкий резерв)",
          sub: "State: ReservingStock",
          status: "done",
          desc: "OrderSagaStateMachine отправляет команду ReserveStock в Inventory. Inventory через Inbox дедуплицирует сообщение и переводит 2 ед. товара в Reserved.",
          inv: "Идемпотентный Inbox в Inventory гарантирует, что дубль из Kafka не зарезервирует товар дважды.",
          ledger: { order: "Saga: ReservingStock", outbox: "StockReserved (Kafka)", inventory: "Available: 8, Reserved: 2", payment: "None" }
        },
        {
          phase: "Шаг Саги 2 · Payment",
          title: "AuthorizePayment (Холд средств)",
          sub: "State: AuthorizingPayment",
          status: "done",
          desc: "После StockReserved сага переходит в AuthorizingPayment и запрашивает авторизацию (холд) суммы 12 900 ₽ на карте покупателя.",
          inv: "До списания (Capture) мы всё ещё можем дёшево отменить холд и вернуть резерв.",
          ledger: { order: "Saga: AuthorizingPayment", outbox: "PaymentAuthorized", inventory: "Available: 8, Reserved: 2", payment: "Authorized (Hold 12 900 ₽)" }
        },
        {
          phase: "PIVOT · Точка невозврата",
          title: "AllocateStock → AwaitingCapture [PIVOT]",
          sub: "State: AwaitingCapture",
          status: "done",
          desc: "Inventory финализирует выделение товара со склада (Allocate). Сага достигла Pivot-транзакции AwaitingCapture: обратного пути через отмену уже нет.",
          inv: "После Pivot любая временная ошибка решается только идемпотентными forward-ретраями.",
          ledger: { order: "Saga: AwaitingCapture [PIVOT]", outbox: "CapturePayment Command", inventory: "Available: 8, Allocated: 2", payment: "Authorized (Hold 12 900 ₽)" }
        },
        {
          phase: "Финал · Completed",
          title: "CapturePayment → Order Completed",
          sub: "State: Completed",
          status: "done",
          desc: "Платёж успешно списан (Captured). OrderSagaStateMachine фиксирует терминальное состояние Completed и публикует OrderCompleted.",
          inv: "Клиент получает подтверждённый заказ, все сервисы консистентны.",
          ledger: { order: "Order #4821 · Completed", outbox: "OrderCompleted", inventory: "Available: 8, Allocated: 2", payment: "Captured (12 900 ₽)" }
        }
      ],
      "price-conflict": [
        {
          phase: "Фаза 1 · Storefront BFF",
          title: "Запрос Checkout с cart_version = 14",
          sub: "POST /api/web/v1/orders/checkout",
          status: "done",
          desc: "Клиент отправляет checkout с ожидаемой суммой 12 900 ₽ и версией корзины 14.",
          inv: "Передача cart_version + ожидаемой цены защищает покупателя от скрытого подорожания.",
          ledger: { order: "Cart v14 (Expected 12 900 ₽)", outbox: "Пусто", inventory: "Available: 10", payment: "None" }
        },
        {
          phase: "Фаза 2 · Конфликт цены",
          title: "Catalog вернул новую цену 14 500 ₽ → 409",
          sub: "HTTP 409 Conflict (PRICE_CHANGED)",
          status: "failed",
          desc: "На Фазе 2 Catalog возвращает актуальную котировку 14 500 ₽. Order прерывает checkout ДО начала транзакции БД и возвращает gRPC Rich Error → HTTP 409 Conflict.",
          inv: "Ноль записей в БД, ноль сообщений в Kafka, ноль запущенных саг — идеальный fail-fast.",
          ledger: { order: "Cart v14 (Без изменений)", outbox: "Пусто (0 записей)", inventory: "Available: 10 (Без изменений)", payment: "None" }
        }
      ],
      "auth-failed": [
        {
          phase: "Фазы 1–3 · Заказ создан",
          title: "Order + Outbox → StartOrderSaga",
          sub: "OrderStatus = Pending",
          status: "done",
          desc: "Заказ #4822 успешно записан в PostgreSQL вместе с Outbox-сообщением, сага стартовала.",
          inv: "ACID-граница соблюдена.",
          ledger: { order: "Order #4822 · Pending", outbox: "StartOrderSaga", inventory: "Available: 10", payment: "None" }
        },
        {
          phase: "Шаг Саги 1 · Inventory",
          title: "ReserveStock → StockReserved",
          sub: "Reserved: 2 ед.",
          status: "done",
          desc: "Inventory зарезервировал 2 единицы товара под заказ #4822.",
          inv: "Товар временно снят с витрины, чтобы избежать oversell.",
          ledger: { order: "Saga: AuthorizingPayment", outbox: "AuthorizePayment", inventory: "Available: 8, Reserved: 2", payment: "Pending" }
        },
        {
          phase: "Сбой ДО Pivot · Payment",
          title: "PaymentAuthorizationFailed (Недостаточно средств)",
          sub: "State: Compensating",
          status: "failed",
          desc: "Банк отклонил холд средств. Так как сага НЕ прошла Pivot (AwaitingCapture), переходим в ветку компенсации.",
          inv: "CompensationVersion инкрементируется для отсечения запоздалых сообщений.",
          ledger: { order: "Saga: Compensating (v1)", outbox: "ReleaseStock Command", inventory: "Available: 8, Reserved: 2", payment: "Declined" }
        },
        {
          phase: "Компенсация · Inventory",
          title: "ReleaseStock → Order Cancelled",
          sub: "State: Cancelled",
          status: "compensate",
          desc: "Inventory идемпотентно возвращает 2 единицы товара обратно в Available. Заказ переводится в Cancelled.",
          inv: "Остатки склада полностью восстановлены, деньги не списывались.",
          ledger: { order: "Order #4822 · Cancelled", outbox: "StockReleased", inventory: "Available: 10, Reserved: 0", payment: "Declined" }
        }
      ],
      "capture-retry": [
        {
          phase: "Шаги до Pivot",
          title: "Reserve → Authorize → Allocate [PIVOT]",
          sub: "State: AwaitingCapture",
          status: "done",
          desc: "Резерв, авторизация оплаты и окончательное выделение товара (Allocate) успешно завершены. Сага вошла в Pivot-состояние AwaitingCapture.",
          inv: "После Pivot откат (компенсация) запрещён бизнес-инвариантом.",
          ledger: { order: "Saga: AwaitingCapture [PIVOT]", outbox: "CapturePayment", inventory: "Available: 8, Allocated: 2", payment: "Authorized (Hold)" }
        },
        {
          phase: "Сбой ПОСЛЕ Pivot",
          title: "Сетевой таймаут 504 при CapturePayment",
          sub: "Transient failure → НЕ отменяем!",
          status: "failed",
          desc: "Шлюз оплаты не ответил за 5 секунд. Компенсировать заказ нельзя: шлюз мог уже списать деньги, но ответ потерялся в сети.",
          inv: "Forward-recovery: повторяем CapturePayment с тем же Idempotency-Key через backoff / OrderSagaTimeoutWorker.",
          ledger: { order: "Saga: AwaitingCapture (Retry #1)", outbox: "CapturePayment (Same Key)", inventory: "Available: 8, Allocated: 2", payment: "Unknown → Retrying" }
        },
        {
          phase: "Успешный Forward-Retry",
          title: "Идемпотентный Capture OK → Completed",
          sub: "State: Completed",
          status: "done",
          desc: "Повторный CapturePayment с тем же ключом возвращает подтверждение списания без двойного снятия средств. Сага завершена.",
          inv: "Идемпотентность на шлюзе + forward-retry гарантируют строго одно списание.",
          ledger: { order: "Order #4823 · Completed", outbox: "OrderCompleted", inventory: "Available: 8, Allocated: 2", payment: "Captured (1 раз)" }
        }
      ],
      timeout: [
        {
          phase: "Шаг Саги 1 · Зависание",
          title: "ReserveStock отправлен — ответа нет 5 мин",
          sub: "State: ReservingStock (Stuck)",
          status: "failed",
          desc: "Воркер Inventory упал или потерял связность с Kafka; сага зависла в ожидании ответа ReservingStock.",
          inv: "Ни одна сага не должна висеть в памяти или БД бесконечно — для этого работает OrderSagaTimeoutWorker.",
          ledger: { order: "Saga: ReservingStock (Expired)", outbox: "Timeout Due!", inventory: "Unknown", payment: "None" }
        },
        {
          phase: "Таймаут-воркер",
          title: "OrderSagaTimeoutWorker → Cancel + Release",
          sub: "CompensationVersion++",
          status: "compensate",
          desc: "Фоновый воркер по БД-индексу находит просроченный дедлайн, инкрементирует CompensationVersion и шлёт идемпотентный ReleaseStock.",
          inv: "Даже если поздний StockReserved дойдёт через час, он будет отброшен по устаревшему состоянию/версии.",
          ledger: { order: "Order #4824 · Cancelled (Timeout)", outbox: "ReleaseStock (Idempotent)", inventory: "Available: 10 (Safe)", payment: "None" }
        }
      ]
    };

    let activeScenario = "happy";
    let stepIdx = 0;
    let playTimer = null;

    const prevBtn = document.getElementById("sagaPrevBtn");
    const nextBtn = document.getElementById("sagaNextBtn");
    const playBtn = document.getElementById("sagaPlayBtn");
    const resetBtn = document.getElementById("sagaResetBtn");
    const counterEl = document.getElementById("sagaStepCounter");
    const titleEl = document.getElementById("sagaStepTitle");
    const badgeEl = document.getElementById("sagaStepBadge");
    const descEl = document.getElementById("sagaStepDesc");
    const invEl = document.getElementById("sagaStepInvariant");
    const ledgerEl = document.getElementById("sagaLedger");

    const stopPlay = () => {
      if (playTimer) {
        clearInterval(playTimer);
        playTimer = null;
        if (playBtn) playBtn.textContent = "Автопроигрывание";
      }
    };

    const render = () => {
      const steps = SCENARIOS[activeScenario];
      if (!steps || !steps.length) return;
      stepIdx = Math.max(0, Math.min(stepIdx, steps.length - 1));
      const cur = steps[stepIdx];

      pipelineEl.innerHTML = steps
        .map((st, i) => {
          let cls = "";
          if (i === stepIdx) cls = st.status === "failed" ? "active failed" : st.status === "compensate" ? "active compensate" : "active";
          else if (i < stepIdx) cls = st.status === "failed" ? "failed" : st.status === "compensate" ? "compensate" : "done";
          return `
            <div class="saga-node ${cls}" data-saga-step="${i}" role="button" tabindex="0">
              <div class="saga-node-num"><span>Шаг ${i + 1}</span><span>${i < stepIdx ? "✓" : i === stepIdx ? "●" : ""}</span></div>
              <div class="saga-node-title">${st.title}</div>
              <div class="saga-node-sub">${st.sub}</div>
            </div>`;
        })
        .join("");

      pipelineEl.querySelectorAll(".saga-node").forEach((node) => {
        const go = () => {
          stopPlay();
          stepIdx = Number(node.dataset.sagaStep);
          render();
        };
        node.addEventListener("click", go);
        node.addEventListener("keydown", (e) => {
          if (e.key === "Enter" || e.key === " ") {
            e.preventDefault();
            go();
          }
        });
      });

      if (counterEl) counterEl.textContent = `Шаг ${stepIdx + 1} / ${steps.length}`;
      if (titleEl) titleEl.textContent = cur.title;
      if (badgeEl) badgeEl.textContent = cur.phase;
      if (descEl) descEl.textContent = cur.desc;
      if (invEl) invEl.textContent = cur.inv;
      if (ledgerEl) {
        ledgerEl.innerHTML = `
          <div class="saga-ledger-item"><strong>Order DB</strong><span>${cur.ledger.order}</span></div>
          <div class="saga-ledger-item"><strong>Outbox / Kafka</strong><span>${cur.ledger.outbox}</span></div>
          <div class="saga-ledger-item"><strong>Inventory Stock</strong><span>${cur.ledger.inventory}</span></div>
          <div class="saga-ledger-item"><strong>Payment Gateway</strong><span>${cur.ledger.payment}</span></div>
        `;
      }

      if (prevBtn) prevBtn.disabled = stepIdx === 0;
      if (nextBtn) nextBtn.disabled = stepIdx === steps.length - 1;
    };

    document.querySelectorAll("[data-saga-sc]").forEach((btn) => {
      btn.addEventListener("click", () => {
        stopPlay();
        document.querySelectorAll("[data-saga-sc]").forEach((b) => b.classList.remove("active"));
        btn.classList.add("active");
        activeScenario = btn.dataset.sagaSc;
        stepIdx = 0;
        render();
      });
    });

    if (prevBtn) prevBtn.addEventListener("click", () => { stopPlay(); stepIdx--; render(); });
    if (nextBtn) nextBtn.addEventListener("click", () => { stopPlay(); stepIdx++; render(); });
    if (resetBtn) resetBtn.addEventListener("click", () => { stopPlay(); stepIdx = 0; render(); });
    if (playBtn) {
      playBtn.addEventListener("click", () => {
        if (playTimer) {
          stopPlay();
          return;
        }
        const steps = SCENARIOS[activeScenario];
        if (stepIdx >= steps.length - 1) stepIdx = 0;
        playBtn.textContent = "Пауза";
        render();
        playTimer = setInterval(() => {
          if (stepIdx < SCENARIOS[activeScenario].length - 1) {
            stepIdx++;
            render();
          } else {
            stopPlay();
          }
        }, 1800);
      });
    }

    render();
  }

  function renderInterviewExamples() {
    const hero = document.querySelector('main .hero');
    const page = document.body.dataset.page;
    if (!hero || page === "404") return;

    const chapter = CHAPTERS.find(({ id }) => id === page);
    if (chapter?.group === "knowledge") return;
    const caseByTopic = {
      storage: "case-batch",
      arch: "case-confirmation",
      systems: "case-resilience",
    };
    const caseByPage = {
      "tc-databases-sql": "case-batch",
      "tc-messaging-sagas": "case-confirmation",
      "tc-resilience-security": "case-resilience",
      "tc-ops-testing-project": "case-resilience",
      "storefront-auth": "case-interface",
      "redis-deep-dive": "case-interface",
      "interview-system-design": "case-confirmation",
    };
    const example = caseByPage[page] || caseByTopic[chapter?.group];
    const links = document.createElement("nav");
    links.className = "hero-actions";
    links.setAttribute("aria-label", "Варианты примеров для интервью");
    for (const [slug, label] of [["leasing", "Лизинг"], ["productsflow", "ProductsFlow"]]) {
      const link = document.createElement("a");
      link.className = "btn";
      link.href = `techcertify-interview.html#${example ? `${example}-${slug}` : `${slug}-pitch-full`}`;
      link.textContent = `Примеры для интервью: ${label}`;
      links.append(link);
    }
    hero.append(links);
  }

  function loadChapterTheory() {
    if (document.body.dataset.page === "404") return;

    const stylesheet = new URL("interview-theory.css", siteAssets).href;
    if (![...document.styleSheets].some(({ href }) => href === stylesheet)) {
      const link = document.createElement("link");
      link.rel = "stylesheet";
      link.href = stylesheet;
      document.head.append(link);
    }

    const script = document.createElement("script");
    script.src = new URL("chapter-theory.js", siteAssets).href;
    document.head.append(script);
  }

  function loadChapterStories() {
    const page = document.body.dataset.page;
    if (!page || page === "404") return;
    const chapter = CHAPTERS.find(({ id }) => id === page);
    if (chapter?.group === "knowledge") return;

    const script = document.createElement("script");
    script.src = new URL("chapter-stories.js", siteAssets).href;
    document.head.append(script);
  }

  function loadYoutubeShorts() {
    const page = document.body.dataset.page;
    if (!page || page === "404" || page === "knowledge-base" || page === "naming-glossary" || page === "learn-harness" || page === "tc-attempt1-review") return;

    const script = document.createElement("script");
    script.src = new URL("youtube-shorts.js", siteAssets).href;
    document.head.append(script);
  }

  function injectLearnHarnessKbButton() {
    const page = document.body.dataset.page;
    if (!page) return;
    if (page === "knowledge-base") {
      const heroActions = document.querySelector(".hero .hero-actions");
      if (heroActions && !heroActions.querySelector(".kb-lh-hub-btn")) {
        const link = document.createElement("a");
        link.className = "btn kb-lh-btn kb-lh-hub-btn";
        link.href = "learn-harness.html";
        link.textContent = "LearnHarness: Граф DAG и тренажёр →";
        heroActions.prepend(link);
      }
      return;
    }
    const chapter = CHAPTERS.find(({ id }) => id === page);
    if (!chapter || chapter.group !== "knowledge" || !/^K\d+$/.test(chapter.num)) return;

    const toolbarGroups = document.querySelectorAll(".kb-toolbar .kb-toolbar-group");
    const targetGroup = toolbarGroups.length ? toolbarGroups[toolbarGroups.length - 1] : null;
    if (!targetGroup || targetGroup.querySelector(".kb-lh-btn")) return;

    const link = document.createElement("a");
    link.className = "kb-ctrl-btn kb-lh-btn";
    link.href = `learn-harness.html?topic=${encodeURIComponent(chapter.num)}`;
    link.textContent = "Проверить в LearnHarness →";
    targetGroup.prepend(link);
  }

  function loadVoiceReader() {
    const page = document.body.dataset.page;
    if (!page || page === "404") return;

    const script = document.createElement("script");
    script.src = new URL("voice-reader.js", siteAssets).href;
    document.head.append(script);
  }

  function loadNamingGlossary() {
    const page = document.body.dataset.page;
    if (!page || page === "404") return;

    const script = document.createElement("script");
    script.src = new URL("naming-glossary.js", siteAssets).href;
    document.head.append(script);
  }

  function syncChapterMeta() {
    const currentId = document.body.dataset.page || "index";
    const idx = CHAPTERS.findIndex((c) => c.id === currentId);
    if (idx === -1) return;
    const ch = CHAPTERS[idx];
    const sub = document.querySelector(".brand-sub");
    if (sub && currentId !== "index") {
      sub.textContent = `${ch.num} · ${ch.title}`;
    }
    const eyebrow = document.querySelector(".hero-eyebrow");
    if (eyebrow && /^\s*Глава\s+\d+/.test(eyebrow.textContent)) {
      eyebrow.textContent = eyebrow.textContent.replace(/^\s*Глава\s+\d+/, `Глава ${ch.num}`);
    }
    const footer = document.querySelector(".chapter-footer");
    if (footer && currentId !== "index") {
      const prev = idx > 0 ? CHAPTERS[idx - 1] : null;
      const next = idx < CHAPTERS.length - 1 ? CHAPTERS[idx + 1] : null;
      footer.innerHTML = `
        ${prev ? `<a class="btn" href="${prev.href}">← ${prev.num}. ${prev.title}</a>` : "<span></span>"}
        ${next ? `<a class="btn btn-primary" href="${next.href}">${next.num}. ${next.title} →</a>` : `<a class="btn btn-primary" href="index.html">На главную</a>`}
      `;
    }
  }

  document.addEventListener("DOMContentLoaded", () => {
    ensureSkipLink();
    renderSidebar();
    syncChapterMeta();
    injectLearnHarnessKbButton();
    renderInterviewExamples();
    loadChapterTheory();
    loadChapterStories();
    loadYoutubeShorts();
    loadVoiceReader();
    loadNamingGlossary();
    initTopbar();
    initCommandPalette();
    linkifyCodeHeaders();
    initCopyButtons();
    initTabs();
    initQuiz();
    initInterviewQA();
    initChecklists();
    initGlossary();
    initInterviewSimulator();
    initSdCalculator();
    initSagaVisualizer();
  });
})();
