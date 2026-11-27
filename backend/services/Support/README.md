# ProductsFlow Support

Адаптация BotFlow из локального репозитория `ai-engineering-intern-task`, коммит `3f75779`. В BotFlow текст или голос из Telegram превращается в задачу. В ProductsFlow пользователь отправляет обращение в поддержку, а оператор переводит его по существующим правилам `Ticket`.

| В BotFlow | В ProductsFlow |
| --- | --- |
| FastAPI, SQLAlchemy, Alembic, DI | ASP.NET Core Minimal API, EF Core, Npgsql, миграции, штатный DI. Python и FastAPI используются в изолированном сервисе распознавания |
| Identity и Telegram-коды | RS256/JWKS ProductsFlow, текущая роль через `/api/v1/users/me`, HttpOnly-cookie для веб-панели. Короткий код связывает личный Telegram-чат с уже авторизованным пользователем |
| aiogram и long polling | HTTP Telegram Bot API и отдельный фоновый обработчик .NET |
| RabbitMQ, inbox/outbox | MassTransit consumer inbox и EF bus outbox. Приём, создание карточки и сохранение результата выдерживают повторную доставку |
| Redis Streams и Redis Pub/Sub | Streams ускоряют обработку голоса, PostgreSQL хранит задания и сроки повторов. Pub/Sub передаёт операторской доске сигнал для обновления через WebSocket |
| MinIO, Whisper, ffmpeg | Приватный S3-бакет с удалением аудио по lifecycle. Отдельный контейнер загружает локальную многоязычную модель, ffmpeg приводит аудио к PCM |
| React, TypeScript, Vite, MUI, TanStack Query, React Router, dnd-kit | Русская и армянская веб-панель Support с перемещением карточек, проверкой версии и обновлением через REST |
| Docker Compose, nginx, Node/npm, uv | Локальный стенд с отдельными процессами API, worker и Whisper, единым origin через nginx и lock-файлами |

## Как проходит обращение

1. Веб-панель отправляет текст или аудио с `Idempotency-Key`. Telegram привязывает сообщение к подтверждённому пользователю. Источник и автор образуют уникальный ключ в PostgreSQL.
2. Для текста приём и команда `CreateSupportTicket` сохраняются в одной транзакции. Для голоса оригинал остаётся в закрытом бакете, а PostgreSQL и Redis запускают транскрипцию. Whisper работает вне транзакции, выбирает между русским и армянским и принимает файлы до 8 МБ и двух минут. После сбоя доступны до трёх попыток с сохранённым расписанием.
3. Обработчик RabbitMQ создаёт `Ticket`, сохраняет итог приёма, намерение Telegram-уведомления и сигнал для доски одной транзакцией. Повторы защищены inbox и условным переходом записи приёма.
4. Оператор получает сигнал через WebSocket и перечитывает доску. Периодическое обновление и переподключение компенсируют потерю Pub/Sub-сигнала. Пользователь видит только собственные обращения. Оператор видит все карточки и передаёт `expectedVersion` при изменении статуса.

Телефон, Telegram-имя и токен бота в карточки не попадают. Код Telegram хранится в виде хеша, относится к личному чату и действует 15 минут с выдачи. После истечения нужен новый код. Неподтверждённые чаты не создают обращения. После истечения или смены привязки чат не получает итоговые уведомления по прежнему обращению. Telegram может повторно доставить внешнее уведомление при потере подтверждения.

## Локальный запуск

Из каталога `backend/services/Support` скопируйте `.env.example` в `.env`. Заполните четыре пароля независимыми случайными значениями, например с помощью `openssl rand -hex 24`. Укажите доступный из Compose адрес текущего сервиса Identity. `SUPPORT_PORT` и `SUPPORT_ORIGIN` должны ссылаться на один адрес веб-панели.

```bash
docker compose -p productsflow-support --profile prepare run --rm --build whisper-prepare
docker compose -p productsflow-support up -d --build
```

Откройте `http://localhost:8088`, если оставили порт по умолчанию. Для входа используйте JWT ProductsFlow. `SUPPORT_TELEGRAM_TOKEN` включает long polling и уведомления. Для одного бота запускайте один экземпляр poller. Создание схемы EF Core и настройка приватного бакета выполняются отдельными контейнерами при начале работы стенда. MinIO собирается из закреплённого исходного коммита, использованного в BotFlow.

В Compose API и worker запускаются как самостоятельные .NET-процессы из одного образа. API сохраняет поддержку `Support__Mode=all` для локального запуска одним процессом. Конфигурация обоих процессов приведена в `compose.yml`.

## Структура .NET (3 зоны, 5 хостов Bulkhead)

| Зона | Проекты | Ответственность |
| --- | --- | --- |
| `src/Core/` | `ProductsFlow.Support.Domain`, `ProductsFlow.Support.Application` | Чистый домен `Ticket` (без `UtcNow`, с `TicketId`/`TicketMessageId`/`TicketSubject`/`TicketMessageBody` и ленивым буфером событий) и CQRS-слой на `Scrutor` (`Logging -> Metrics -> Validation -> Handler`) с 11 `Singleton`-валидаторами `FluentValidation` |
| `src/Infrastructure/` | `Persistence.Postgres`, `Storage.Audio`, `Realtime.Redis`, `Telegram`, `IdentityClient`, переходный `Infrastructure` | Пять узких адаптеров для PostgreSQL (`SearchPath = support,public`), MinIO/S3 + Python Whisper, Redis Streams/PubSub, Telegram Bot API (с защитой от path traversal) и Identity JWT/Token Exchange |
| `src/Hosts/` | `Host.Api`, `Host.Migrator`, `Host.TicketWorker`, `Host.VoiceWorker`, `Host.TelegramWorker` | Пять изолированных образов: HTTP/WebSocket API (16 REPR `IEndpoint`, `/health/live`, `/health/ready`), PreSync CLI мигратор (Workstation GC), масштабируемые `TicketWorker` и `VoiceWorker`, а также одноэкземплярный `TelegramWorker` (`replicas: 1`, `Recreate`) |
| `tests/` | `Domain.Tests`, `Application.Tests`, `Infrastructure.Tests` | Unit-тесты домена, CQRS-конвейера, адаптеров, воркеров, архитектурные стражи и проверка Ops-манифестов (`Dockerfile`, `k8s/`, `helm/`, `ci/Jenkinsfile`) |

## История, переписка и приватность

Вкладка «История» показывает курсорные страницы обращений. Диалог переписки открывается из истории или с доски. Пользователь видит свои обращения и редактирует собственные сообщения в незакрытом обращении. Оператор может модерировать сообщения и в закрытых обращениях. Мягкое удаление сохраняет ID, автора, дату и позицию сообщения, заменяя содержимое маркером. Системное сообщение неизменяемо. Прежние HTTP-маршруты `/api/v1/tickets` сохраняют конверт `data/meta`, snake_case, статусы и курсоры времени/UUID.

Worker подписывается на `user.deleted.v1` в обменнике `productsflow.events`. Отдельная запись удаления защищает от повторной доставки и поздней записи от имени удалённого пользователя. Операция обнуляет владельца его обращений и ссылки на автора во всех переписках, закрывает незакрытые обращения с системным сообщением и отзывает Telegram-привязки. Она удаляет записи приёма и уведомления, а исходящее сообщение outbox запускает удаление голосового оригинала из MinIO. История и свободный текст сообщений сохраняются согласно правилам Python Support.

События изменения обращения сохраняются в доменном outbox в той же транзакции. Правка и мягкое удаление публикуются без текста сообщения. Для доставки доменных событий подписчики объявляют свои очереди на `productsflow.events`. При переходе на новый сервис направьте Support Worker и Identity в один RabbitMQ virtual host.

## Перенос базы Python

Миграции добавляют схему для истории и приватности поверх существующих карточек .NET. Для импорта задайте `ConnectionStrings__Support` для назначения и `ConnectionStrings__LegacySupport` для исходной PostgreSQL со схемой Python Support (`public.tickets` и `public.ticket_messages`). Команды выполняются из корня репозитория:

```bash
dotnet run --project backend/services/Support/src/Hosts/ProductsFlow.Support.Host.Migrator -- --migrate
dotnet run --project backend/services/Support/src/Hosts/ProductsFlow.Support.Host.Migrator -- --prepare-audio
dotnet run --project backend/services/Support/src/Hosts/ProductsFlow.Support.Host.Migrator -- --import-python-history
```

Импорт читает согласованный снимок исходной базы в режиме только чтения. Он сохраняет ID, даты, статусы и признаки модерации. Уже перенесённые обращения остаются как есть при повторном запуске, чтобы импорт не затёр новую переписку. При переключении прекратите запись в Python Support перед импортом, чтобы выбрать окончательный снимок. Проверяйте команду на копии данных перед переключением рабочего сервиса.

## Проверки

```bash
dotnet test backend/ProductsFlow.sln -c Release
dotnet test backend/tests/ProductsFlow.Infrastructure.IntegrationTests -c Release
cd backend/services/Support/web
npm ci
npx playwright install chromium
npm test
npm run lint
npm run format:check
npm run test:e2e
npm run build
```

Для Python-адаптера из каталога его проекта:

```bash
uv lock --check
uv run ruff check transcription.py tests
uv run mypy transcription.py tests
uv run pytest
```

Браузерные тесты проверяют операторский переход с версией, локализацию, узкий экран и результат асинхронной отправки. Тестовые сценарии используют отдельные учётные записи.

