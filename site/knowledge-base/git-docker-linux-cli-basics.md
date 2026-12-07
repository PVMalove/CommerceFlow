# Git, Docker и базовый Linux для .NET-разработчика

Практический конспект уровня **Junior и Middle** по инструментам разработки и доставки сервисов. Внутри разобраны рабочие процессы Git (`merge` против `rebase`, `cherry-pick`, `bisect`), сборка безопасных и лёгких Docker-образов для .NET (multi-stage, слои, non-root) и базовые команды Linux, которые проверяют на собеседованиях.

## 1. Git: рабочие команды и командная гигиена

| Операция | Что делает | Когда применять и чего избегать |
| --- | --- | --- |
| `git fetch` vs `git pull` | `fetch` скачивает изменения в `origin/*`. `pull` объединяет `fetch` с `merge` (или `rebase`). | Предпочитайте `fetch` и осознанный `rebase` или `merge`, чтобы видеть расхождение веток до слияния. |
| `git merge` | Создаёт merge-коммит с двумя родителями и сохраняет точную топологию ветвления. | Вливание PR в `main` (или Squash Merge ради линейной истории фич). |
| `git rebase` | Переносит коммиты поверх новой базы, создавая **новые SHA**. | Обновление личной feature-ветки перед PR. Нельзя делать `rebase` и `push --force` в общие ветки (`main`, `release`). Для личной ветки используйте `--force-with-lease`. |
| `git cherry-pick <sha>` | Копирует один выбранный коммит в текущую ветку. | Срочный hotfix из `main` в релизную ветку. |
| `git revert <sha>` | Создаёт новый коммит, отменяющий изменения старого без переписывания общей истории. | Откат сломанного релиза в `main` вместо `git reset --hard`. |
| `git bisect` | Бинарный поиск (`O(log N)`) коммита, который сломал тест или поведение. | Быстрый поиск регрессии среди сотен коммитов. |

Режимы `git reset` различаются глубиной сброса: `--soft` оставляет изменения в staging (index), `--mixed` (по умолчанию) переносит их в рабочую папку, а `--hard` очищает и индекс, и рабочие файлы. Потерянные коммиты всё равно можно спасти через `git reflog`, пока не запустился `git gc`.

## 2. Docker для .NET: слои, Multi-Stage и безопасность

```dockerfile
# Stage 1: сборка (тяжёлый образ SDK ~800 МБ не попадёт в финальный контейнер).
FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src

# Сначала копируем только файлы описаний и проектов, чтобы кэшировать слой dotnet restore.
# При правке .cs-файлов Docker возьмёт пакеты NuGet из кэша.
COPY Directory.Packages.props Directory.Build.props ./
COPY services/Catalog/src/Hosts/Catalog.Api/Catalog.Api.csproj services/Catalog/src/Hosts/Catalog.Api/
RUN dotnet restore services/Catalog/src/Hosts/Catalog.Api/Catalog.Api.csproj

# Теперь копируем исходный код и публикуем Release-сборку без повторного restore.
COPY . .
RUN dotnet publish services/Catalog/src/Hosts/Catalog.Api/Catalog.Api.csproj \
    -c Release -o /app/publish --no-restore

# Stage 2: финальный runtime-образ (лёгкий aspnet / chiseled ~110-220 МБ без bash и SDK).
FROM mcr.microsoft.com/dotnet/aspnet:9.0-noble-chiseled AS runtime
WORKDIR /app

# Переключаемся на встроенного non-root пользователя ($APP_UID в .NET 8/9).
USER $APP_UID

# Забираем из этапа сборки только готовые артефакты публикации.
COPY --from=build /app/publish .

# Слушаем непривилегированный порт 8080 вместо 80.
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080

# Exec-форма (JSON-массив) запускает dotnet как PID 1, чтобы процесс напрямую получал SIGTERM.
ENTRYPOINT ["dotnet", "Catalog.Api.dll"]
```

> **Главная ошибка:** писать `ENTRYPOINT` в shell-форме (`ENTRYPOINT dotnet App.dll`) вместо exec-формы (`ENTRYPOINT ["dotnet", "App.dll"]`). В shell-форме PID 1 занимает `/bin/sh`, который не пересылает `SIGTERM` (сигнал плавной остановки процесса в Linux с кодом 15) приложению .NET. При остановке контейнера под висит 30 секунд до таймаута и погибает от жёсткого `SIGKILL`, обрывая активные HTTP-запросы и транзакции.

- **Кэширование слоёв (Layer Caching):** Docker пересобирает все слои ниже первого изменённого. Копирование `.csproj` и `dotnet restore` всегда ставят до `COPY . .`, чтобы правки кода не скачивали пакеты NuGet заново.
- **Файл `.dockerignore`:** исключайте `bin/`, `obj/`, `.git/`, `node_modules/` и локальные секреты `.env`. Это ускоряет отправку build context и защищает образ от утечки секретов.
- **Безопасность образа:** запускайте процесс от non-root (`USER $APP_UID` в .NET 8 и 9), выбирайте chiseled или distroless-образы без `bash` и `curl`, слушайте порт 8080 вместо привилегированного 80 и не передавайте секреты через `ENV` или `ARG` в Dockerfile.
- **`CMD` vs `ENTRYPOINT` (exec-форма):** всегда используйте JSON-массив `ENTRYPOINT ["dotnet", "App.dll"]`, чтобы процесс .NET работал как PID 1 и корректно обрабатывал `SIGTERM` (сигнал плавной остановки процесса в Linux с кодом 15).

## 3. Базовый Linux в контейнерах и на сервере

| Задача | Команда | Зачем знать бэкендеру |
| --- | --- | --- |
| Процессы и нагрузка | `ps aux`, `top` / `htop`, `uptime` | Увидеть PID, загрузку CPU, RSS-память и Load Average. |
| Сеть и порты | `ss -tulpn`, `curl -v`, `dig` / `nslookup` | Проверить, кто слушает порт 8080, открыто ли TCP-соединение и как резолвится DNS в Kubernetes. |
| Логи и файлы | `grep -rn`, `tail -f`, `journalctl -u`, `df -h`, `du -sh *` | Найти ошибку в логах или переполненный диск (`No space left on device`). |
| Лимиты и права | `ulimit -n`, `chmod`, `chown`, `id` | `ulimit -n` показывает лимит файловых дескрипторов. Каждый сокет считается файлом, поэтому нехватка даёт ошибку `Too many open files`. |
| Сигналы остановки | `SIGTERM (15)` vs `SIGKILL (9)` | `SIGTERM` запускает **Graceful Shutdown** (`IHostApplicationLifetime.ApplicationStopping`): сервис дорабатывает текущие HTTP-запросы, закрывает консьюмеры Kafka и RabbitMQ и завершается. `SIGKILL` обрывает процесс сразу без `finally`. |

## 4. Как это выглядит в БД (пример строк)

Таблица `deployment_releases` в PostgreSQL (метаданные сборок и релизов в CI/CD с привязкой к Git SHA и Docker digest):

| release_id | service_name | git_sha | image_digest | environment | status | deployed_at |
| --- | --- | --- | --- | --- | --- | --- |
| `rel-412` | `catalog-api` | `9f3a1c2` | `sha256:4b82…19ef` | `production` | `Active` | `2026-04-02 09:00:12Z` |
| `rel-411` | `catalog-api` | `7e2d8b4` | `sha256:1a90…77cd` | `production` | `Superseded` | `2026-04-01 14:22:05Z` |
| `rel-413` | `order-api` | `c41e0a9` | `sha256:9c31…02ab` | `staging` | `RolledBack` | `2026-04-02 10:05:44Z` |

## 5. Код в проекте ProductsFlow

- [`backend/services/Catalog/Dockerfile`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/Dockerfile): multi-stage Dockerfile сервиса Catalog с кэшированием слоёв восстановления пакетов и сборкой минимального runtime-образа.
- [`backend/loadtests/k6/catalog.js`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/loadtests/k6/catalog.js): нагрузочный сценарий k6, запускаемый против контейнеризованного окружения для проверки регрессий.
- [`backend/tests/ProductsFlow.Infrastructure.IntegrationTests/OutboxEndToEndTests.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/tests/ProductsFlow.Infrastructure.IntegrationTests/OutboxEndToEndTests.cs): интеграционные тесты на базе Docker и Testcontainers с реальными PostgreSQL и брокерами.
- [`backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Program.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Program.cs): конфигурация веб-хоста, health-проб и плавной остановки приложения в контейнере.

## 6. Развёрнутый рассказ для интервью (~5 минут)

> **1. Git в командной разработке (~1 мин).**
> «В работе с Git для меня важны чистая история и защита общих веток. Личную ветку перед ревью я обновляю через `git fetch` и `rebase`, убирая лишние merge-коммиты. Для общих веток вроде `main` действует строгое ограничение: никакого `rebase` и `force push`, а откат сломанного релиза делаем только через `git revert`, сохраняя историю аудита. Срочный фикс в релизную ветку переносим через `cherry-pick`, а регрессию среди сотен коммитов ищем через `git bisect` за `O(log N)` шагов».
>
> **2. Multi-stage Docker для .NET (~1.5 мин).**
> «Dockerfile для .NET-сервисов я собираю по схеме multi-stage. Первый этап на базе `dotnet/sdk` компилирует проект. Сначала я копирую `Directory.Packages.props` и `.csproj`-файлы, выполняю `dotnet restore` и только потом копирую исходники, поэтому кэш слоёв Docker сокращает пересборку при правке кода до секунд. Во второй этап на базе `aspnet` или `chiseled`-образа попадают только артефакты публикации. Итоговый образ весит 120-200 МБ вместо гигабайта и не содержит SDK или компилятора. Мы также ведём `.dockerignore`, запускаем сервис от non-root пользователя `$APP_UID` на порту 8080 и пишем exec-форму `ENTRYPOINT ["dotnet", "App.dll"]`, чтобы процесс стал PID 1».
>
> **3. Сигналы Linux и Graceful Shutdown (~1 мин).**
> «PID 1 напрямую влияет на деплой без ошибок. Когда Kubernetes выводит под из ротации, kubelet отправляет процессу сигнал `SIGTERM (15)`. Если `ENTRYPOINT` написан в shell-форме, `/bin/sh` перехватывает сигнал и не передаёт его в .NET. Приложение не начинает плавную остановку, а через `terminationGracePeriodSeconds` kubelet убивает под сигналом `SIGKILL (9)`, обрывая активные HTTP-запросы и транзакции. С exec-формой .NET-хост принимает `SIGTERM`, закрывает приём нового трафика, дожидается текущих запросов и корректно останавливает консьюмеры Kafka и RabbitMQ».
>
> **4. Диагностика в Linux-среде (~1 мин).**
> «Базовые утилиты Linux ускоряют разбор инцидентов на стенде и в CI. Команда `ss -tulpn` проверяет прослушиваемые порты и сокеты, `ulimit -n` показывает лимит открытых файловых дескрипторов (каждый TCP-сокет в Linux занимает дескриптор), `df -h` и `du -sh` выявляют переполненный диск, а `curl -v` и `dig` отделяют проблемы DNS и TLS от ошибок кода приложения».
>
> **5. Связь с CI/CD и воспроизводимостью (~0.5 мин).**
> «Когда сборка, тесты на Testcontainers (как в `OutboxEndToEndTests.cs`) и финальный образ описаны в репозитории, а в кластер деплоится конкретный неизменяемый `image_digest`, исчезают расхождения между окружениями и появляется быстрый откат на предыдущий digest».

## 7. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `SIGTERM` и K8s | «Как избежать 502-ошибок в момент остановки пода при Rolling Update?» | Настроить `preStop` с паузой 5-10 секунд, пока Endpoints и kube-proxy обновят маршрутизацию, в сочетании с `Readiness` probe и `SIGTERM` Graceful Shutdown. |
| `OOMKill` / контейнеры | «Что означает exit code 137 у контейнера и как .NET узнаёт лимиты RAM и CPU?» | Код `137 = 128 + 9 (SIGKILL)` выставляет Linux OOM Killer при превышении `memory.max` в cgroups v2. Рантайм .NET автоматически читает cgroups и ограничивает кучу GC примерно до 75% лимита. Подробнее: `profiling-diagnostics-dotnet-linux-k8s.md`. |
| Docker-слои | «Уменьшится ли размер образа, если в следующем `RUN` удалить временный файл из предыдущего `RUN`?» | Нет. Слои неизменяемы (UnionFS и OverlayFS): файл скроется whiteout-меткой, но останется в нижнем слое. Удалять временные файлы нужно в той же команде `RUN ... && rm -rf ...`. |
| `git reset` vs `revert` | «Как спасти коммиты после случайного `git reset --hard`?» | Найти старый SHA `HEAD@{n}` через `git reflog` и восстановить ветку командой `git checkout -b rescue <sha>` или `git reset --hard <sha>`. |
| `Chiseled` образы | «Как отладить chiseled-контейнер в K8s, если внутри нет даже `bash` и `sh`?» | Подключить эфемерный контейнер командой `kubectl debug -it <pod> --image=... --target=<container>` с общим process namespace. |
