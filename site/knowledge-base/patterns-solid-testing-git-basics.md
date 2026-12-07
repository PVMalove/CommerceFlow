# SOLID, GoF-паттерны в .NET, пирамида тестирования (Test Doubles) и Git/CI

Конспект уровня **Middle и Senior** по проектированию поддерживаемого кода. Разбираем принципы SOLID на примерах из .NET, практические GoF-паттерны (Decorator через Scrutor, Strategy, Factory, Adapter, Repository и Unit of Work), частые антипаттерны (Service Locator, Anemic Domain), пять видов Test Doubles (Dummy, Stub, Spy, Fake, Mock), Architecture Guardrails и процессы Git и CI.

## 1. SOLID в реальных .NET-проектах

| Принцип | Суть | Практический пример в ProductsFlow / лизинге |
| --- | --- | --- |
| **S: Single Responsibility** | У класса одна ось изменений и одна зона ответственности. | Разделение `CheckoutCommandHandler` (оркестрация) и `GetCheckoutQuotesBatchQueryHandler` (котировки). Вынос логирования и метрик в отдельные декораторы. |
| **O: Open/Closed** | Поведение расширяется добавлением нового кода без правки старых `switch`. | Новые графики лизинговых платежей (аннуитет, убывающий, сезонный) подключаются как реализации `IScheduleStrategy`. |
| **L: Liskov Substitution** | Наследник или реализация соблюдает контракт и постусловия базового типа. | `PostgresProductRepository` и `SqlServerProductRepository` дают одинаковую семантику `IProductRepository` и кодов ошибок. |
| **I: Interface Segregation** | Тонкие целевые интерфейсы вместо «божественных» на 20 методов. | Раздельные `ICommandHandler<T>` и `IQueryHandler<T, R>`, узкие порты `IBffSessionStore` и `IBffTokenExchangeClient`. |
| **D: Dependency Inversion** | Верхние слои зависят от абстракций (портов), а инфраструктура их реализует. | `Domain` и `Application` определяют `IEventStore` и `IOutboxTransactionFactory`, а `Persistence.Postgres` и `SqlServer` дают реализации. |

## 2. GoF-паттерны в .NET (без избыточного оверинжиниринга)

- **Decorator через `Scrutor`** оборачивает `ICommandHandler` (обработчик команды CQRS на запись, отделённый от `IQueryHandler` на чтение ради разных цепочек декораторов) и `IQueryHandler` сквозной логикой: валидация, логирование, метрики, затем сам обработчик. Такой конвейер обходится без MediatR и скрытой рефлексии на каждом вызове.
- **Strategy** инкапсулирует взаимозаменяемый алгоритм: расчёт графика платежей, выбор адаптера PSP или политику retry.
- **Adapter и Facade** прячут внешний контракт (Keycloak Admin API, платёжный шлюз, COM-модуль VB6) за стабильным доменным интерфейсом.
- **Repository и Unit of Work** разделяют доступ к данным и границу транзакции. Репозиторий скрывает детали SQL или ORM за коллекцией агрегатов, а `IUnitOfWork` (единица работы, для которой фабрика вроде `PostgresCheckoutUnitOfWorkFactory` открывает новый `AsyncScope` на каждую операцию) фиксирует одну локальную транзакцию вместе с Outbox.

```csharp
// Пример паттерна Decorator поверх CQRS-обработчика в ProductsFlow:
// сквозные метрики живут отдельно от бизнес-логики команды (соблюдаем SRP и OCP).
public sealed class MetricsCommandHandlerDecorator<TCommand, TResult>(
    ICommandHandler<TCommand, TResult> inner, // Следующий слой цепочки (или сам бизнес-обработчик).
    CatalogMetrics metrics)                   // Singleton-счётчик OpenTelemetry без лишних аллокаций.
    : ICommandHandler<TCommand, TResult>
{
    public async Task<TResult> HandleAsync(TCommand command, CancellationToken ct)
    {
        var startedAt = Stopwatch.GetTimestamp();
        try
        {
            // Делегируем выполнение основному обработчику, не смешивая домен с телеметрией.
            var result = await inner.HandleAsync(command, ct);
            metrics.RecordCommandSuccess(typeof(TCommand).Name, Stopwatch.GetElapsedTime(startedAt));
            return result;
        }
        catch
        {
            metrics.RecordCommandFailure(typeof(TCommand).Name, Stopwatch.GetElapsedTime(startedAt));
            throw;
        }
    }
}
```

На код-ревью обычно ловят три главных антипаттерна:

- *Service Locator*: передача `IServiceProvider` в бизнес-сервис и скрытый вызов `GetRequiredService` внутри метода вместо явного списка зависимостей в конструкторе.
- *Anemic Domain*: бизнес-инварианты размазаны по сервисам, а доменные сущности превращены в пустые контейнеры с `public set`.
- *God Object и Fat Controller*: бизнес-логика, SQL-запросы и маппинг свалены в один HTTP-контроллер.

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
| `Dummy` | Заглушка для компиляции сигнатуры, которую код реально не вызывает. | `NullLogger<T>.Instance`, `CancellationToken.None`. |
| `Stub` | Возвращает заранее заданный ответ на вызов, чтобы проверить итоговое состояние или результат. | Фейковый `ICatalogQuoteClient`, всегда возвращающий цену 9 450 000 ₽. |
| `Spy` | Запоминает факты вызовов: сколько раз и с какими аргументами его вызвали. | `OutboxAppendFailureProbe`, записывающий перехваченные команды. |
| `Fake` | Рабочая упрощённая реализация в памяти. | `FakeTimeProvider` (.NET 8+), `InventoryTestClock`, `MockPspAdapter`. |
| `Mock` | Строго проверяет ожидания вызовов через `Verify` и привязывает тест к деталям реализации. | Используйте аккуратно: избыточные моки ломаются при рефакторинге. |

Автоматические **Architecture Guardrails** (ArchUnit и NetArchTest) закрепляют правила архитектуры в коде. Тесты запрещают слою `Domain` ссылаться на `Infrastructure` и `EntityFrameworkCore`, проверяют модификатор `sealed` на доменных классах и собирают DI-контейнер без Captive Dependency.

> **Главная ошибка:** подменять реальную СУБД через `EF InMemory` и обвешивать юнит-тесты жёсткими `Mock.Verify` на внутренние вызовы. `UseInMemoryDatabase()` пропускает ошибки SQL-транзакций, блокировок `FOR UPDATE SKIP LOCKED` и уникальных индексов, а избыточные моки ломаются при любом безопасном рефакторинге. В юнит-тестах проверяйте бизнес-результат через `Stub` и `Fake` (`FakeTimeProvider`), а работу с БД гоняйте на `Testcontainers`.

## 4. Git-процессы и Shift-Left CI/CD

- Команда `git fetch` безопасно забирает свежие метаданные с сервера и не меняет рабочую ветку. `git pull` объединяет `fetch` и `merge` (или `rebase`). Команда `git rebase` переписывает историю коммитов поверх свежего `main`, поэтому никогда не делайте `rebase` на общей ветке с чужими коммитами.
- **Trunk-Based Development (TBD)** опирается на короткоживущие ветки (1-2 дня), feature flags для незавершённых фич и обязательные Shift-Left гейты в CI. Сначала прогоняются `dotnet build -warnaserror` и 490+ быстрых тестов без Docker, затем интеграционные тесты на Testcontainers и нагрузочный k6 SLO Gate.

## 5. Как это выглядит в БД (пример строк)

Таблица `architecture_guardrails` (сводка проверок качества в CI/CD пайплайне ProductsFlow):

| check_name | layer / scope | test_double / engine | duration_ms | gate_policy | status |
| --- | --- | --- | --- | --- | --- |
| `OrderArchitectureTests` | `Domain` без ссылок на `Infrastructure` | Reflection / NetArchTest | `180` | Block PR | `Passed` |
| `CheckoutCommandHandlerTests` | `Order.Application` | Stub + `FakeTimeProvider` | `95` | Block PR | `Passed` |
| `OrderSagaOutboxIntegrationTests` | `PG + MassTransit` | Testcontainers Docker | `4 620` | Block Merge | `Passed` |

## 6. Код в проекте ProductsFlow

- [`backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Decorators/MetricsCommandHandlerDecorator.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Decorators/MetricsCommandHandlerDecorator.cs): паттерн Decorator для CQRS-обработчиков.
- [`backend/services/Support/src/Core/ProductsFlow.Support.Application/Decorators/SupportCqrsDecorators.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Support/src/Core/ProductsFlow.Support.Application/Decorators/SupportCqrsDecorators.cs): регистрация конвейера декораторов через Scrutor.
- [`backend/services/Order/tests/ProductsFlow.Order.Infrastructure.Tests/OrderArchitectureTests.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/tests/ProductsFlow.Order.Infrastructure.Tests/OrderArchitectureTests.cs): архитектурные guardrail-тесты границ слоёв.
- [`backend/services/Order/tests/ProductsFlow.Order.Application.Tests/CheckoutCommandHandlerTests.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/tests/ProductsFlow.Order.Application.Tests/CheckoutCommandHandlerTests.cs): модульные тесты бизнес-логики Checkout.
- [`backend/tests/ProductsFlow.Infrastructure.IntegrationTests/OutboxEndToEndTests.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/tests/ProductsFlow.Infrastructure.IntegrationTests/OutboxEndToEndTests.cs): интеграционные тесты на реальных контейнерах.

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. SOLID без догматизма (~1 мин).**
> «Для меня SOLID это способ спокойно менять код через год. В ежедневной .NET-разработке больше всего пользы приносят SRP, OCP и DIP. Благодаря Dependency Inversion ядро домена и прикладной слой определяют тонкие порты (`IEventStore`, `IProductRepository`, `IOutboxTransactionFactory`), а PostgreSQL, MS SQL или Keycloak подключаются снаружи как адаптеры. В лизинге Open/Closed и Strategy позволяли добавлять новые схемы расчёта графиков платежей без переписывания ядра. А Interface Segregation удерживал репозитории от разрастания в комбайны на 30 методов».
>
> **2. Практические паттерны в ProductsFlow (~1.5 мин).**
> «Вместо тяжёлых медиаторов со скрытой рефлексией мы реализовали в ProductsFlow CQRS через тонкие интерфейсы `ICommandHandler` и `IQueryHandler` и паттерн **Decorator** с регистрацией через `Scrutor`. Логирование, метрики OpenTelemetry и валидация `FluentValidation` оборачивают обработчик снаружи. Стек вызовов остаётся явным, отлаживается за секунду и не мешает AOT. Внешние зависимости вроде платёжных шлюзов или legacy-модулей мы прячем за **Adapter**, а штатные бизнес-отказы возвращаем через типизированный `Result` вместо исключений».
>
> **3. Пирамида тестов и почему не EF InMemory (~1.5 мин).**
> «Я строю пирамиду так, чтобы основная масса проверок (490+ юнит-, контрактных и архитектурных тестов) проходила за секунды без Docker. Для домена и прикладного слоя использую чистые Stub и Fake, включая `FakeTimeProvider` из .NET 8+, который мгновенно проверяет истечение 24-часового резерва без `Task.Delay`. Избыточных `Mock.Verify` я избегаю, потому что они цементируют внутреннюю реализацию и ломаются при рефакторинге. Всё, что касается SQL, блокировок `FOR UPDATE SKIP LOCKED`, частичных уникальных индексов и миграций, мы тестируем строго на **Testcontainers**. Метод `UseInMemoryDatabase()` создаёт ложное чувство безопасности, потому что не воспроизводит поведение реальной СУБД».
>
> **4. Механические гарантии в CI/CD (~1 мин).**
> «Зрелая инженерия заменяет устные договорённости в команде автоматическими проверками. В ProductsFlow границы Clean Architecture, отсутствие ссылок из Domain на EF Core, корректность DI-графа и сборка без предупреждений (`-warnaserror`) закреплены автотестами `ArchitectureTests`. Они запускаются как Shift-Left гейт на каждый PR в рамках Trunk-Based Development. Тяжёлые Testcontainers и нагрузочный k6 SLO Gate прогоняются перед выкаткой в прод и останавливают регрессии до пользователей».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| CQRS без MediatR + Scrutor | «Чем такой подход реально лучше MediatR и в чём его минус?» | Плюсы: явный стек вызовов, нет runtime-диспетчеризации и рефлексии, проще отладка и AOT. Минус: нужно один раз написать регистрацию декораторов в `Inject.cs`, и нет встроенного in-process pub/sub (для надёжных событий всё равно нужен Outbox). |
| Test Doubles (Mock vs Stub) | «Почему тест на `Mock.Verify` называют хрупким?» | Он проверяет *как* (порядок и число внутренних вызовов), а не *что* (наблюдаемый бизнес-результат и состояние). При безопасном рефакторинге такой тест падает. |
| `FakeTimeProvider` | «Как протестировать фоновый воркер или таймаут без `Thread.Sleep`?» | Инжектировать `TimeProvider`, передать его в `PeriodicTimer` или таймеры и сдвигать время методом `fakeTime.Advance(...)` внутри теста. |
| Architecture Guardrails | «Какие именно правила стоит проверять автотестами архитектуры?» | Направление зависимостей (`Domain` без ссылок на `Infrastructure`), `sealed` на обработчиках, отсутствие `DateTime.Now`, валидация DI (`ValidateOnBuild`) и запрет публичных сеттеров на агрегатах. |
| Trunk-Based Development | «Как мержить недоделанную большую фичу в `main`?» | Через **Feature Flags** (тёмный запуск, включение на тестовый филиал) и обратно совместимые миграции БД (**Expand & Contract**). Подробнее см. `ddd-grpc-redis-testing-cicd.md`. |
