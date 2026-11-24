# Identity

C#-реализация хранит учётные записи, аудит и исходящие события в PostgreSQL. Рабочий процесс `ProductsFlow.Identity.Host.Worker` публикует outbox и завершает деактивацию после подтверждения Catalog. В Python deactivation endpoint возвращал завершённое состояние сразу после локального коммита. В C# операция имеет отдельную фазу ожидания.

## Контракт деактивации

1. `IdentityDeactivationService.RequestAsync` принимает идентификатор проверенного субъекта. Сервис проверяет активного администратора в PostgreSQL и сохраняет `is_active = false`, `pending_deactivation_id`, запись аудита и `user.deactivation_requested.v1` одной транзакцией. Повтор запроса во время ожидания возвращает тот же идентификатор. Активация и удаление ждут завершения операции. HTTP endpoint возвращает `202 Accepted` и указывает статус операции в `Location`.
2. Identity направляет запрос прямо в durable-очередь владельцев Catalog. Catalog атомарно сохраняет inbox, неактивный статус в `owner_read_model` и подписанное `catalog.owner_write_barrier_committed.v1` в outbox. После коммита на этой write-БД ожидающие записи владельца отклоняются. Версия берётся из монотонного ID outbox Identity.
3. Publisher Catalog направляет подтверждение в `identity.catalog-barrier-events`. Identity проверяет HMAC, блокирует запись пользователя и сравнивает идентификатор операции с текущим `pending_deactivation_id`. Совпадение завершает операцию и сохраняет финальное `user.deactivated.v1` вместе с аудитом. Повтор доставки и запоздалое подтверждение не меняют состояние.

Таймаут, перезапуск и попадание в DLQ оставляют статус ожидания. После устранения причины доставку повторяют с исходным ID и телом. Для каталога с несколькими независимыми write-партициями понадобится подтверждение каждой затронутой партиции.

## Запуск

- Применить SQL-миграции Identity по порядку. Для существующей базы с исходной схемой начать с `002_catalog_deactivation_barrier.sql`. Миграции `003` и `004` создают индексы через `CREATE INDEX CONCURRENTLY` и выполняются отдельно в autocommit.
- Настроить `ConnectionStrings__Identity`, `RabbitMq__Address`, `RabbitMq__Username`, `RabbitMq__Password`, `RabbitMq__DeactivationProofKey` для нового worker. `RabbitMq__CatalogOwnerQueue` должен совпадать с `RabbitMq__QueueName` Catalog Owner Worker. По умолчанию используется `catalog.user-events`.
- Выделенный 32-байтный ключ в Base64 передаётся только Identity Worker и Catalog Owner Worker. Helm Catalog читает ключ `deactivation-proof-key` из существующего Secret, указанного в `secrets.deactivationProofSecretName`. При ротации сначала освободить очереди подтверждений и завершить операции в ожидании, поскольку текущий протокол проверяет один ключ.
- Для production выделить учётные записи RabbitMQ на сервис и применить AMQPS, ограничения на отправку пользовательских событий и прямую публикацию в очереди других сервисов. Во время cutover должен действовать один источник монотонных версий Identity.

```bash
dotnet run --project services/Identity/src/ProductsFlow.Identity.Host.Worker -c Release
```

## Подготовка к High-Throughput Enterprise

Worker захватывает ограниченные пакеты из outbox через `FOR UPDATE SKIP LOCKED` и аренду. Соединение PostgreSQL освобождается до публикации по сети. Истёкшая аренда может быть перевыдана, а старый издатель не может перезаписать результат нового. Ревизия записи пользователя защищает ожидающую операцию от сохранения устаревшего состояния.

Для эксплуатационного SLO нужны возраст старейшей незавершённой операции, интервал от коммита запроса до коммита Catalog и интервал до завершения в Identity. Возраст можно получить из `user_audit_logs` по действующим `pending_deactivation_id`. Отдельно измеряются DLQ, возраст outbox и истечения аренды. Нагрузочные измерения и отзыв сессий Keycloak остаются отдельными этапами. [Publisher confirms и consumer ACK](https://www.rabbitmq.com/docs/confirms)


## HTTP API и Keycloak

`ProductsFlow.Identity.Host.Api` принимает access token Keycloak с аудиторией `identity-api` на административных маршрутах. Активность и роль администратора проверяются в PostgreSQL. Требуются подписанный `pf_user_id` и `sub` доверенного realm. Роль, email и имя из JWT не определяют полномочия.

| Запрос | Успешный ответ |
| --- | --- |
| `PATCH /api/v1/users/{userId}/deactivate` | `202 Accepted`, `operation_id`, `status: pending` и `Location`. Повтор в ожидании даёт тот же ID. |
| `GET /api/v1/users/{userId}/deactivation-operations/{operationId}` | `200 OK` с `pending` или `completed`, `requested_at` и `completed_at`. После повторной активации прежний статус сохраняется. |
| `GET /api/v1/users/me` | Минимальный профиль `id`, `role`, `is_active` для обменянного JWT с аудиторией `identity-profile` и `azp=catalog-api`. |

Запрос без подходящего токена получает `401`. Отсутствие актуальных прав администратора даёт `403`. Несовпадение пользователя и операции даёт `404`. Повторная команда для уже деактивированного профиля возвращает `409`.

Перед запуском API и обновлением worker примените `005_identity_deactivation_operations.sql`. Миграция восстанавливает историю из сохранившегося outbox и добавляет текущие ожидающие операции из таблицы пользователей. Для API задайте `ConnectionStrings__Identity` и точный `Keycloak__Authority`, например `https://sso.example.test/realms/productsflow`. Схема API ожидает HTTPS для discovery. Для HTTPS между Catalog и Identity настройте сертификат Kestrel или внутренний TLS-прокси.

```bash
dotnet run --project services/Identity/src/ProductsFlow.Identity.Host.Api -c Release
```

Импорт realm и назначение `pf_user_id` описаны в [конфигурации Keycloak](keycloak/README.md). Коммит Catalog прекращает бизнес-записи владельца даже при действительном JWT. Управление сессиями и выдачей новых JWT внутри Keycloak не входит в текущий протокол.
