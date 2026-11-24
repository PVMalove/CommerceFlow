# Catalog

`ProductsFlow.Catalog.Domain` содержит товар, доменные ошибки и события, снимки и границы хранения. `ProductsFlow.Catalog.Application` содержит обработчики жизненного цикла товара, запросы карточки, аудита и checkout quote, контракт витрины и кодек курсоров. `ProductsFlow.Catalog.Infrastructure` реализует хранение через EF Core, аудит, проекцию владельцев и транзакционный outbox.

## Регистрация и транзакции

Зарегистрируйте `services.AddCatalogInfrastructure(connectionString)` в корне приложения. Получайте `ICatalogUnitOfWorkFactory` через DI; `BeginAsync` создаёт отдельную область и транзакцию. Все изменения репозиториев сохраняются внутри неё, а фиксация выполняется только через `CommitAsync`. Освобождение без фиксации отменяет изменения. Методы записи требуют активной транзакции.

Инициатор и trace context передаются явно:

```csharp
await using var unit = await factory.BeginAsync(
    cancellationToken, actorUserId: actor.Id, traceContext: traceContext);
var result = await unit.Products.CreateAsync(
    name, description, price, category, actor.Id, cancellationToken);
if (result.IsSuccess)
{
    await unit.CommitAsync(cancellationToken);
}
```

Кодек `ICatalogCursorCodec` внедряется через DI. `Decode` возвращает `Result` с именованной ошибкой для повреждённых курсоров и несовместимых сортировок. Формат — URL-safe Base64 от JSON-массива `[sort, value, product_id]`, совместимого с Python. Новые сервисы создаются контейнером; доменные фабрики ошибок остаются статическими. `TimeProvider` можно заменить до регистрации инфраструктуры.

## Сохранение и конкурентные изменения

- Товар, аудит и доменные события сохраняются под общим savepoint. При сбое операции откатываются все её записи; внешняя транзакция остаётся пригодной для продолжения.
- Изменения товара и его изображения используют блокировку строки товара через EF LINQ. Удаление товара каскадно удаляет метаданные изображения, сохраняя аудит и событие удаления.
- Витрина скрывает неактивные товары и товары неизвестных или неактивных владельцев. Сортировка newest/price_asc/price_desc использует UUID как второй ключ; поддерживаются оба направления навигации и фильтры категории/цены.
- Проекция владельца хранит отдельные версии роли и активности. Запоздавшая смена активности применяется независимо от более новой роли; устаревшее значение того же поля игнорируется. Неизвестная активность считается неактивной. Версия `0` предназначена для холодного добора неизвестных полей и проигрывает настоящим событиям.
- Инициатор аудита берётся из контекста unit of work; для изображений используется явный инициатор операции. Trace context записывается в outbox.

## Прикладные сценарии

`AddCatalogApplication()` регистрирует обработчики создания, изменения, активации, деактивации и удаления товара, чтения карточки и аудита, а также авторитетного checkout quote. Зарегистрируйте HTTP-адаптер `IIdentityGateway` через `AddCatalogIdentityClient` и инфраструктуру перед построением контейнера. Обработчики создаются через DI, ожидаемые отказы возвращаются через `Result` с именованными фабриками ошибок.

- `CatalogActor.Id` должен поступать из проверенного токена HTTP-адаптера. Токен исключён из строкового представления актора и вложенных команд. Роль администратора берётся из Identity, а субъект ответа сверяется с вызывающим.
- Создание при отсутствии владельца или неполной проекции запрашивает Identity и сохраняет снимок версии `0` вместе с товаром. Ошибка валидации отменяет и этот снимок; заполненная проекция не требует повторного запроса Identity.
- Изменять товар может владелец или активный администратор. Владелец не зависит от обращения к Identity в этой проверке, как в Python-версии.
- Карточку скрытого товара видит владелец или активный администратор. История удалённого товара доступна только активному администратору.
- Checkout quote не использует административный обход и не обращается к Identity: необходимы активный товар и известный активный владелец. Количество проверяется до открытия транзакции. Цена переводится из десятичного строкового представления рублей в целые копейки с округлением половины копейки вверх; непредставимая цена возвращает структурированную ошибку.

HTTP API Catalog запускается отдельным проектом `ProductsFlow.Catalog.Api`. Интеграционные проверки хранения и прикладных сценариев подменяют `IIdentityGateway`, сохраняя настоящие обработчики, DI, EF Core и PostgreSQL. Отдельные проверки HTTP-адаптера используют настоящий локальный Kestrel без подмены транспорта. Изображения в прикладных ответах пока не обогащаются подписанным URL.

## HTTP-клиент Identity

```csharp
services.AddCatalogApplication();
services.AddCatalogInfrastructure(connectionString);
services.AddCatalogIdentityClient(new Uri(identityBaseUrl), TimeSpan.FromSeconds(5));
```

`identityBaseUrl` задаётся конфигурацией, например `http://identity-api:8000`. Типизированный `HttpIdentityGateway` создаётся через DI и `IHttpClientFactory`. Он запрашивает `GET /api/v1/users/me` от корня указанного сервера и принимает snake_case-поля `id`, `role`, `is_active` как в конверте `data`, так и без конверта. Полномочия не кэшируются между вызовами; проверка соответствия субъекта вызывающему остаётся в `ProductAuthorizer`.

Статусы `401`, `403`, `404` возвращают `PRODUCT_ACCESS_DENIED`. Остальные неуспешные статусы, сетевой сбой, таймаут или повреждённый ответ возвращают `IDENTITY_UNAVAILABLE`. Отмена вызывающего распространяется как `OperationCanceledException`. Бесконечный таймаут не допускается; по умолчанию пять секунд охватывают заголовки и всё тело, размер которого ограничен 64 КБ.

Bearer-токен устанавливается в отдельном `HttpRequestMessage`. Общие cookies и автоматические редиректы отключены. Заголовки Authorization/Cookie/Set-Cookie редактируются в журнале; содержимое тела ответа и текст сетевого исключения не включаются в прикладную ошибку. Автоматические повторы запросов не настроены.

Этот адаптер запрашивает текущее состояние пользователя, но не выполняет локальную проверку подписи JWT по JWKS. Для HTTP API подключена общая библиотека `ProductsFlow.Security.Identity`: она проверяет JWT по JWKS, а этот адаптер получает актуальную роль. HTTP-адаптер Catalog отображает `IDENTITY_UNAVAILABLE` в `503`, как Python.

## Схема

Для новой отдельной C#-базы применяются EF Core-миграции `InitialCatalog` и `IdentityEventInbox`: общие таблицы inbox/outbox, inbox Identity и отдельные версии полей владельца. Для существующих строк владельцев nullable-версии используют прежний `LastAppliedOutboxId`, сохраняя порядок уже применённых изменений. Она проверена на применение, откат и повторное применение. Репозитории, миграция и новые интеграционные тесты Catalog не используют ручной SQL.

```bash
PRODUCTSFLOW_CATALOG_CONNECTION='<строка подключения>' dotnet ef database update \
  --project backend/services/Catalog/src/ProductsFlow.Catalog.Infrastructure
```

Приложение не применяет миграции автоматически. Перенос существующих данных Python, загрузка файла в S3 и поисковая проекция ещё не реализованы. Сохранение метаданных изображения само по себе не загружает файл в объектное хранилище. Отдельный издатель событий использует общий механизм outbox и периодический опрос БД; PostgreSQL LISTEN/NOTIFY для Catalog не настроен.

## Запуск HTTP API

```bash
export ConnectionStrings__Catalog='<строка подключения отдельной базы Catalog>'
export Identity__BaseAddress='http://identity-api:8000'
# Одноразовый процесс миграции: применяет EF-миграции и завершается без запуска HTTP.
dotnet run --project backend/services/Catalog/src/ProductsFlow.Catalog.Api -c Release -- --migrate
# Обычный старт не применяет миграции.
dotnet run --project backend/services/Catalog/src/ProductsFlow.Catalog.Api -c Release -- --urls http://localhost:8080
```

Режим `--migrate` требует только `ConnectionStrings__Catalog`. Для обычного запуска необходим и `Identity__BaseAddress`. Подключения и токены не записываются в репозиторий. Дополнительные параметры JWT доступны через `Identity__Token__Issuer`, `Identity__Token__Audience`, `Identity__Token__CacheLifetime` и другие свойства `IdentityTokenOptions`.

| Метод | Путь | Доступ |
| --- | --- | --- |
| POST | `/api/v1/products` | Подтверждённый пользователь; владелец берётся из `sub` |
| GET | `/api/v1/products` | Публичная витрина с курсорами и фильтрами |
| GET | `/api/v1/products/{id}` | Анонимно для видимого товара; владелец/администратор видят скрытый |
| PATCH | `/api/v1/products/{id}` | Владелец или активный администратор |
| PATCH | `/api/v1/products/{id}/activate` | Владелец или активный администратор |
| PATCH | `/api/v1/products/{id}/deactivate` | Владелец или активный администратор |
| DELETE | `/api/v1/products/{id}` | Владелец или активный администратор |
| GET | `/api/v1/products/{id}/audit` | Владелец/администратор; после удаления только администратор |
| GET | `/api/v1/products/{id}/quote?quantity=1` | Обязательный JWT; административный обход доступности запрещён |
| GET | `/health/live` | Живость HTTP-хоста, без проверки внешних зависимостей |

API сохраняет snake_case, `data/meta`, `error`, статус `201` создания и `data: null` удаления. Некорректная структура запроса возвращает `422`, доменная валидация — `400`. На маршруте необязательной аутентификации предъявленный невалидный токен даёт `401`, а не анонимное чтение. Роль из JWT не используется для административного обхода; она проверяется текущим запросом Identity.

Подпись, издатель, срок действия, UUID субъекта, ротация ключей и ограничение обновлений реализованы общей [библиотекой Identity](../../libs/ProductsFlow.Security.Identity/README.md). HTTP-сценарии проверены на настоящих RSA-токенах, локальных Kestrel-хостах Catalog/Identity и отдельной PostgreSQL-базе. CLI миграции также запускается отдельным процессом в тесте.

Поиск и маршруты загрузки изображений ещё требуют переноса. Список возвращает карточки без подписанных URL изображений.

## Проверка

```bash
dotnet test backend/ProductsFlow.sln -c Release
# HTTP-адаптер и локальный Kestrel: Docker не требуется
dotnet test backend/services/Catalog/tests/ProductsFlow.Catalog.Infrastructure.Tests -c Release
dotnet test backend/tests/ProductsFlow.Infrastructure.IntegrationTests -c Release \
  --filter 'FullyQualifiedName~CatalogPersistenceIntegrationTests|FullyQualifiedName~CatalogApplicationIntegrationTests|FullyQualifiedName~CatalogHttpApiIntegrationTests'
```

Интеграционные проверки поднимают отдельные контейнеры PostgreSQL и применяют настоящие EF-миграции.

## Worker проекции владельцев

`ProductsFlow.Catalog.Worker` использует ту же базу Catalog и отдельный процесс потребления RabbitMQ. Примените миграции перед запуском; обычный старт проверяет отсутствие ожидающих миграций и не меняет схему.

```bash
export ConnectionStrings__Catalog='<строка подключения отдельной базы Catalog>'
# Миграции требуют только подключения к базе; RabbitMQ не запускается.
dotnet run --project backend/services/Catalog/src/ProductsFlow.Catalog.Worker -c Release -- --migrate
export RabbitMq__Address='amqp://localhost:5672/'
export RabbitMq__Username='<пользователь>'
export RabbitMq__Password='<пароль>'
dotnet run --project backend/services/Catalog/src/ProductsFlow.Catalog.Worker -c Release
```

Адрес задаётся без учётных данных, vhost — путём URI. Очередь по умолчанию `catalog.user-events`, durable quorum; binding `user.*.v1`. `RabbitMq__QueueName` и `RabbitMq__ReconnectDelay` позволяют изменить имя и задержку восстановления соединения. Потребитель создаётся через DI, использует выделенные каналы доставок и подтверждаемой публикации повторов. После разрыва соединения worker заново создаёт подключение, топологию и подписку.

Поддерживаются `user.registered.v1`, `user.activated.v1`, `user.deactivated.v1`, `user.role_changed.v1`, `user.deleted.v1` и `user.password_changed.v1`. Удаление скрывает товары владельца; смена пароля фиксируется в inbox без изменения проекции. Положительный целочисленный AMQP `MessageId` соответствует Identity outbox ID. Тип берётся из AMQP `Type` или исходного routing key и сохраняется при повторах. Некорректные события проходят ограниченные повторы и попадают в DLQ.

Запись `processed_messages` и изменение владельца фиксируются одной транзакцией EF Core. Повторный ID не разбирает тело и не изменяет состояние; ошибка разбора или записи отменяет claim inbox. ACK отправляется после commit. По умолчанию этапы повторов имеют TTL 5 с, 30 с и 2 мин; публикация повтора подтверждается брокером до ACK исходной доставки. Повторная доставка возможна, её побочные эффекты подавляет транзакционный inbox. В inbox сохраняются только `traceparent` и `tracestate`; тела событий и секретные заголовки не журналируются.

Интеграционные проверки запускают настоящие PostgreSQL, RabbitMQ и HTTP API: сбой после изменения проекции откатывает inbox и владельца, retry завершает транзакцию, смена активности меняет видимость товара, дубликаты и устаревшие события не отменяют новое состояние, повреждённые события достигают DLQ, остановка и запуск приложения брокера проверяют переподключение. Отдельно проверяются обновление старой схемы владельцев и CLI миграций без настроек RabbitMQ.

## Издатель outbox

`ProductsFlow.Catalog.OutboxWorker` запускается отдельным процессом и использует ту же базу Catalog. Настройки подключения RabbitMQ совпадают с worker владельцев; интервалы и размер пакета задаются его собственными параметрами.

```bash
export ConnectionStrings__Catalog='<строка подключения отдельной базы Catalog>'
# Одноразовое применение схемы без подключения к RabbitMQ:
dotnet run --project backend/services/Catalog/src/ProductsFlow.Catalog.OutboxWorker -c Release -- --migrate
export RabbitMq__Address='amqp://localhost:5672/'
export RabbitMq__Username='<пользователь>'
export RabbitMq__Password='<пароль>'
dotnet run --project backend/services/Catalog/src/ProductsFlow.Catalog.OutboxWorker -c Release
```

Обычный старт проверяет применение миграций и не меняет схему. `RabbitMq__BatchSize` ограничивает пакет (по умолчанию 50, диапазон 1–1000), `RabbitMq__PublishTimeout` задаёт ожидание подтверждения одной отправки (5 с), `RabbitMq__PollInterval` — интервал опроса (1 с), `RabbitMq__ReconnectDelay` — задержку восстановления (5 с). Строки подключения и пароли передаются окружением или хранилищем секретов.

Перед первой публикацией издатель объявляет durable quorum-очередь `catalog.search-events`, её повторы и DLQ, как исходный Python worker. Подписки: `product.*.v2`, `user.registered.v1`, `user.activated.v1`, `user.deactivated.v1`, `user.deleted.v1`. Поэтому события товаров накапливаются даже до запуска поискового consumer. Сам поисковый индекс этим процессом не обновляется.

Каждый пакет выбирается EF LINQ с `ForUpdate(SkipLocked)` и сохраняется одной транзакцией. Незавершённые бизнес-транзакции не видны издателю; строки других издателей пропускаются. `published_at` заполняется только после publisher confirm и успешной маршрутизации с `mandatory`. Nack, отсутствие маршрута или таймаут увеличивают `attempts` и откладывают отправку экспоненциально от 1 с до 300 с, без окончательного отказа от строки. После разрыва соединения worker создаёт подключение и канал заново. Отмена откатывает незавершённую транзакцию; уже доставленное событие может прийти повторно после сбоя между подтверждением и commit, поэтому получателю нужен inbox.

AMQP-конверт сохраняет числовой outbox ID как `MessageId`, тип события, JSON, persistent delivery, время возникновения и разрешённый trace context. Проверки используют настоящие PostgreSQL и RabbitMQ: публикацию после commit, холодный запуск очереди, восстановление брокера, повтор после появления маршрута и пропуск заблокированной другим издателем строки. Новые worker и тесты не используют ручной SQL.

## Event Sourcing товара

`Product` восстанавливается из потока событий; `products` служит синхронной проекцией витрины. Миграция `ProductEventStore` добавляет общие таблицы истории. Для существующих строк C#-базы после `--migrate` выполните `--import-product-history`; обычный старт API проверяет завершение импорта. Команда `--rebuild-product-projections` восстанавливает витрину без повторной публикации событий. Подробные гарантии, ограничения и порядок обновления приведены в [описании Event Sourcing](../../../docs/refactoring/event-sourcing.md).
