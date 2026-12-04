# SOLID, GoF-паттерны в .NET, пирамида тестирования (Test Doubles) и Git/CI

Конспект уровня **Middle → Senior** по проектированию поддерживаемого кода: принципы SOLID на примерах из .NET, практические GoF-паттерны (Decorator через Scrutor, Strategy, Factory, Adapter, Repository/UoW), антипаттерны (Service Locator, Anemic Domain), классификация Test Doubles (Dummy, Stub, Spy, Fake, Mock), Architecture Guardrails и процессы Git/CI.

## 1. SOLID в реальных .NET-проектах

| Принцип | Суть | Практический пример в ProductsFlow / лизинге |
| --- | --- | --- |
| **S — Single Responsibility** | У класса одна ось изменений (одна зона ответственности). | Разделение `CheckoutCommandHandler` (оркестрация) и `GetCheckoutQuotesBatchQueryHandler` (котировки); вынос логирования и метрик в декораторы. |
| **O — Open/Closed** | Расширяем поведение добавлением кода, а не правкой существующих `switch`. | Новые графики лизинговых платежей (аннуитет, убывающий, сезонный) подключаются как реализации `IScheduleStrategy`. |
| **L — Liskov Substitution** | Наследник/реализация не нарушает контракт и постусловия базового типа. | `PostgresProductRepository` и `SqlServerProductRepository` соблюдают одинаковую семантику `IProductRepository` и кодов ошибок. |
| **I — Interface Segregation** | Тонкие целевые интерфейсы вместо «божественных» на 20 методов. | Раздельные `ICommandHandler<T>` и `IQueryHandler<T, R>`, узкие порты `IBffSessionStore` / `IBffTokenExchangeClient`. |
| **D — Dependency Inversion** | Верхние слои зависят от абстракций (портов), а инфраструктура их реализует. | `Domain`/`Application` определяют `IEventStore`, `IOutboxTransactionFactory`; `Persistence.Postgres` и `SqlServer` их реализуют. |

## 2. GoF-паттерны в .NET (без избыточного оверинжиниринга)

- **Decorator (через `Scrutor`):** оборачивает `ICommandHandler` (обработчик команды CQRS — разделение ICommandHandler (запись) и IQueryHandler (чтение) позволяет вешать разные цепочки декораторов) / `IQueryHandler` конвейером сквозной логики (валидация → логирование → метрики → обработчик) без MediatR и без скрытой рефлексии на каждом вызове.
- **Strategy:** инкапсулирует взаимозаменяемый алгоритм (расчёт графика платежей, выбор адаптера PSP, политика retry).
- **Adapter / Facade:** изолирует внешний контракт (Keycloak Admin API, платёжный шлюз, COM-модуль VB6) за стабильным доменным интерфейсом.
- **Repository + Unit of Work:** репозиторий скрывает детали SQL/ORM за коллекцией агрегатов, а `IUnitOfWork` (фабрика Unit of Work для PostgreSQL — суффикс Factory объясняет, почему класс зарегистрирован как Singleton: он сам создаёт новый AsyncScope на каждую транзакцию) фиксирует границу одной локальной транзакции вместе с Outbox.
- **Антипаттерны, которые ловят на ревью:**
  - *Service Locator* (передача `IServiceProvider` в бизнес-сервис и скрытый `GetRequiredService` вместо конструктора);
  - *Anemic Domain* (все инварианты размазаны по сервисам, а сущности — пустые наборы `public set`);
  - *God Object / Fat Controller* (бизнес-логика, SQL и маппинг свалены в один HTTP-контроллер).

## 3. Пирамида тестирования и 5 видов Test Doubles

```text
           /\          E2E / k6 (мало: критичные сквозные пути и SLO)
          /  \
         /----\        Integration (Testcontainers: реальные PG/MSSQL/Redis/RabbitMQ)
        /      \
       /--------\      Unit + Contract + Architecture Tests (сотни быстрых тестов без Docker)
```

| Test Double | Что делает | Пример в C# |
| --- | --- | --- |
| **Dummy** | Заглушка для компиляции сигнатуры, реально не вызывается. | `NullLogger<T>.Instance`, `CancellationToken.None`. |
| **Stub** | Возвращает заранее заданный ответ на вызов (проверяем состояние/результат). | Фейковый `ICatalogQuoteClient`, всегда возвращающий цену 9 450 000 ₽. |
| **Spy** | Запоминает факты вызовов (сколько раз и с какими аргументами вызвали). | `OutboxAppendFailureProbe`, записывающий перехваченные команды. |
| **Fake** | Рабочая упрощённая реализация в памяти. | `FakeTimeProvider` (.NET 8+), `InventoryTestClock`, `MockPspAdapter`. |
| **Mock** | Строго проверяет ожидания вызовов (`Verify`), привязывает тест к деталям реализации. | Использовать аккуратно: избыточные моки делают тесты хрупкими при рефакторинге. |

- **Architecture Guardrails (ArchUnit / NetArchTest):** автоматические тесты, запрещающие `Domain` ссылаться на `Infrastructure`/`EntityFrameworkCore`, проверяющие, что доменные классы `sealed`, а DI-контейнер строится без Captive Dependency.

## 4. Git-процессы и Shift-Left CI/CD

- **`git fetch` vs `git pull` vs `git rebase`:** `fetch` безопасно забирает метаданные без изменения рабочей ветки; `pull` = `fetch` + `merge` (или `rebase`); `rebase` переписывает историю поверх свежего `main` (никогда не делать `rebase` общей ветки с чужими коммитами).
- **Trunk-Based Development (TBD):** короткоживущие ветки (1–2 дня), feature flags для недоделанных фич, обязательные Shift-Left гейты в CI (`dotnet build -warnaserror`, 490+ быстрых тестов без Docker, затем интеграционные на Testcontainers и нагрузочный k6 SLO Gate).

## 5. Как это выглядит в БД (пример строк)

Таблица `architecture_guardrails` (пример сводки проверок качества в CI/CD пайплайне ProductsFlow):

| check_name | layer / scope | test_double / engine | duration_ms | gate_policy | status |
| --- | --- | --- | --- | --- | --- |
| `OrderArchitectureTests` | `Domain ↛ Infrastructure` | Reflection / NetArchTest | `180` | Block PR | `Passed` |
| `CheckoutCommandHandlerTests` | `Order.Application` | Stub + `FakeTimeProvider` | `95` | Block PR | `Passed` |
| `OrderSagaOutboxIntegrationTests` | `PG + MassTransit` | Testcontainers Docker | `4 620` | Block Merge | `Passed` |

## 6. Код в проекте ProductsFlow

- [`backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Decorators/MetricsCommandHandlerDecorator.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Decorators/MetricsCommandHandlerDecorator.cs) — паттерн Decorator для CQRS-обработчиков.
- [`backend/services/Support/src/Core/ProductsFlow.Support.Application/Decorators/SupportCqrsDecorators.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Support/src/Core/ProductsFlow.Support.Application/Decorators/SupportCqrsDecorators.cs) — регистрация конвейера декораторов через Scrutor.
- [`backend/services/Order/tests/ProductsFlow.Order.Infrastructure.Tests/OrderArchitectureTests.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/tests/ProductsFlow.Order.Infrastructure.Tests/OrderArchitectureTests.cs) — архитектурные guardrail-тесты границ слоёв.
- [`backend/services/Order/tests/ProductsFlow.Order.Application.Tests/CheckoutCommandHandlerTests.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/tests/ProductsFlow.Order.Application.Tests/CheckoutCommandHandlerTests.cs) — модульные тесты бизнес-логики Checkout.
- [`backend/tests/ProductsFlow.Infrastructure.IntegrationTests/OutboxEndToEndTests.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/tests/ProductsFlow.Infrastructure.IntegrationTests/OutboxEndToEndTests.cs) — интеграционные тесты на реальных контейнерах.

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. SOLID без догматизма (~1 мин).**
> «Для меня SOLID — это не абстрактные лозунги, а способ не бояться менять код через год. Самые полезные принципы в ежедневной .NET-разработке — это SRP, OCP и DIP. Благодаря Dependency Inversion ядро домена и прикладной слой определяют тонкие порты (`IEventStore`, `IProductRepository`, `IOutboxTransactionFactory`), а PostgreSQL, MS SQL или Keycloak подключаются снаружи как адаптеры. В лизинге Open/Closed и Strategy позволяли добавлять новые схемы расчёта графиков платежей без переписывания ядра, а Interface Segregation не давал раздувать репозитории до комбайнов на 30 методов».
>
> **2. Практические паттерны в ProductsFlow (~1.5 мин).**
> «Вместо того чтобы тянуть тяжёлые медиаторы со скрытой рефлексией, в ProductsFlow мы реализовали CQRS через тонкие интерфейсы `ICommandHandler` / `IQueryHandler` и паттерн **Decorator** с регистрацией через `Scrutor`. Логирование, метрики OpenTelemetry и валидация `FluentValidation` оборачивают обработчик снаружи — стек вызовов остаётся явным, дебажится за секунду и не мешает AOT. Внешние зависимости вроде платёжных шлюзов или legacy-модулей прячем за **Adapter**, а штатные бизнес-отказы возвращаем через типизированный `Result` вместо исключений».
>
> **3. Пирамида тестов и почему не EF InMemory (~1.5 мин).**
> «В тестировании я строю пирамиду так, чтобы большая часть проверок (490+ юнит-, контрактных и архитектурных тестов) проходила за секунды без Docker. Для домена и прикладного слоя использую чистые Stub/Fake — в том числе `FakeTimeProvider` из .NET 8+, чтобы мгновенно проверять истечение 24-часового резерва без `Task.Delay`. Избыточных `Mock.Verify` стараюсь избегать, потому что они цементируют внутреннюю реализацию и ломаются при любом рефакторинге. Всё, что касается SQL, блокировок `FOR UPDATE SKIP LOCKED`, частичных уникальных индексов и миграций, тестируем строго на **Testcontainers** — `UseInMemoryDatabase()` создаёт ложное чувство безопасности, потому что не воспроизводит реальную СУБД».
>
> **4. Механические гарантии в CI/CD (~1 мин).**
> «Главная идея зрелой инженерии — заменять устные договорённости в команде механическими проверками. В ProductsFlow границы Clean Architecture, отсутствие ссылок из Domain на EF Core, корректность DI-графа и сборка без предупреждений (`-warnaserror`) закреплены автотестами `ArchitectureTests` и запускаются как Shift-Left гейт на каждый PR в рамках Trunk-Based Development. Тяжёлые Testcontainers и нагрузочный k6 SLO Gate прогоняются перед выкаткой в прод, не давая регрессиям доехать до пользователей».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| CQRS без MediatR + Scrutor | «Чем такой подход реально лучше MediatR и в чём его минус?» | Плюсы: явный стек вызовов, нет runtime-диспетчеризации/рефлексии, проще отладка и AOT. Минус: нужно один раз написать регистрацию декораторов в `Inject.cs` и нет встроенного pub/sub in-process уведомлений (для них всё равно нужен Outbox). |
| Test Doubles (Mock vs Stub) | «Почему тест на `Mock.Verify` называют хрупким?» | Он проверяет *как* (порядок и число внутренних вызовов), а не *что* (наблюдаемый бизнес-результат и состояние). При безопасном рефакторинге тест краснеет. |
| `FakeTimeProvider` | «Как протестировать фоновый воркер или таймаут без `Thread.Sleep`?» | Инжектировать `TimeProvider`, передавать его в `PeriodicTimer`/таймеры и сдвигать время методом `fakeTime.Advance(...)` в тесте. |
| Architecture Guardrails | «Какие именно правила стоит проверять автотестами архитектуры?» | Направление зависимостей (`Domain ↛ Infrastructure`), `sealed` на обработчиках, отсутствие `DateTime.Now`, валидация DI (`ValidateOnBuild`), запрет публичных сеттеров на агрегатах. |
| Trunk-Based Development | «Как мержить недоделанную большую фичу в `main`?» | Через **Feature Flags** (тёмный запуск, включение на тестовый филиал) и совместимые миграции БД (**Expand & Contract**). Подробнее → `ddd-grpc-redis-testing-cicd.md`. |
