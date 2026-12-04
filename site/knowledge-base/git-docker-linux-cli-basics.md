# Git, Docker и базовый Linux для .NET-разработчика

Практический конспект уровня **Junior → Middle** по инструментам ежедневной разработки и доставки сервисов: Git-процессы (`merge` vs `rebase`, `cherry-pick`, `bisect`), сборка безопасных и лёгких Docker-образов для .NET (multi-stage, слои, non-root) и базовые команды Linux, которые спрашивают на собеседованиях.

## 1. Git: рабочие команды и командная гигиена

| Операция | Что делает | Когда применять / чего избегать |
| --- | --- | --- |
| `git fetch` vs `git pull` | `fetch` только скачивает изменения в `origin/*`; `pull` = `fetch` + `merge` (или `rebase`). | Предпочитайте `fetch` + осознанный `rebase`/`merge`, чтобы видеть дивергенцию до слияния. |
| `git merge` | Создаёт merge-коммит с двумя родителями, сохраняя точную топологию ветвления. | Вливание PR в `main` (или Squash Merge для чистой истории фич). |
| `git rebase` | Переносит ваши коммиты поверх нового базового коммита, создавая **новые SHA**. | Обновление *личной* feature-ветки перед PR. **Никогда не делайте `rebase` + `push --force` на общую ветку (`main`, `release`)**; для своей используйте `--force-with-lease`. |
| `git cherry-pick <sha>` | Копирует один конкретный коммит в текущую ветку. | Срочный hotfix из `main` в релизную ветку. |
| `git revert <sha>` | Создаёт *новый* коммит, отменяющий изменения старого (безопасно для общей истории). | Откат сломанного релиза в `main` вместо `git reset --hard`. |
| `git bisect` | Бинарный поиск (`O(log N)`) коммита, который сломал тест или поведение. | Быстрый поиск регрессии среди сотен коммитов. |

- **Разница `git reset`:** `--soft` оставляет изменения в staging (index), `--mixed` (по умолчанию) оставляет в рабочей папке, `--hard` стирает и индекс, и рабочие файлы (потерянные коммиты всё ещё можно спасти через `git reflog`, пока не отработал `git gc`).

## 2. Docker для .NET: слои, Multi-Stage и безопасность

```dockerfile
# Stage 1: сборка (тяжёлый SDK ~800 МБ, НЕ попадёт в прод)
FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src
# Сначала копируем только *.csproj → кэшируем слой dotnet restore!
COPY Directory.Packages.props Directory.Build.props ./
COPY services/Catalog/src/Hosts/Catalog.Api/Catalog.Api.csproj services/Catalog/src/Hosts/Catalog.Api/
RUN dotnet restore services/Catalog/src/Hosts/Catalog.Api/Catalog.Api.csproj

COPY . .
RUN dotnet publish services/Catalog/src/Hosts/Catalog.Api/Catalog.Api.csproj \
    -c Release -o /app/publish --no-restore

# Stage 2: финальный образ (лёгкий aspnet / chiseled ~110–220 МБ)
FROM mcr.microsoft.com/dotnet/aspnet:9.0-noble-chiseled AS runtime
WORKDIR /app
USER $APP_UID
COPY --from=build /app/publish .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Catalog.Api.dll"]
```

- **Кэширование слоёв (Layer Caching):** Docker пересобирает все слои ниже первого изменившегося. Поэтому копирование `.csproj` + `dotnet restore` всегда идёт *до* `COPY . .` — при правке кода пакеты NuGet не качаются заново.
- **`.dockerignore`:** обязательно исключайте `bin/`, `obj/`, `.git/`, `node_modules/`, секреты `.env` — это ускоряет передачу build context в разы и не допускает утечки секретов в образ.
- **Безопасность образа:** запуск от non-root (`USER $APP_UID` в .NET 8/9), использование chiseled/distroless образов без `bash`/`curl`, порт 8080 вместо привилегированного 80, отсутствие секретов в `ENV`/`ARG` Dockerfile.
- **`CMD` vs `ENTRYPOINT` (exec-форма):** всегда используйте JSON-массив `ENTRYPOINT ["dotnet", "App.dll"]`, а не shell-форму `ENTRYPOINT dotnet App.dll`. В shell-форме PID 1 — это `/bin/sh`, который **не пересылает `SIGTERM` (стандартный HTTP-заголовок задержки перед повтором — сообщает клиенту точное окно ожидания при 429 Too Many Requests)** приложению → контейнер при остановке висит 30 секунд и убивается грубым `SIGKILL`!

## 3. Базовый Linux в контейнерах и на сервере

| Задача | Команда | Зачем знать бэкендеру |
| --- | --- | --- |
| Процессы и нагрузка | `ps aux`, `top` / `htop`, `uptime` | Увидеть PID, загрузку CPU, RSS-память и Load Average. |
| Сеть и порты | `ss -tulpn`, `curl -v`, `dig` / `nslookup` | Проверить, кто слушает порт 8080, открыто ли TCP-соединение и как резолвится DNS в K8s. |
| Логи и файлы | `grep -rn`, `tail -f`, `journalctl -u`, `df -h`, `du -sh *` | Быстро найти ошибку в логах или переполненный диск (`No space left on device`). |
| Лимиты и права | `ulimit -n`, `chmod`, `chown`, `id` | `ulimit -n` показывает лимит файловых дескрипторов (сокеты = файлы; при нехватке → `Too many open files`). |
| Сигналы остановки | `SIGTERM (15)` vs `SIGKILL (9)` | `SIGTERM` запускает **Graceful Shutdown** (`IHostApplicationLifetime.ApplicationStopping`): дорабатываем текущие HTTP-запросы, закрываем консьюмеры Kafka/RabbitMQ и только потом выходим. `SIGKILL` обрывает процесс мгновенно без `finally`. |

## 4. Как это выглядит в БД (пример строк)

Таблица `deployment_releases` (PostgreSQL — метаданные сборок и релизов в CI/CD с привязкой к Git SHA и Docker digest):

| release_id | service_name | git_sha | image_digest | environment | status | deployed_at |
| --- | --- | --- | --- | --- | --- | --- |
| `rel-412` | `catalog-api` | `9f3a1c2` | `sha256:4b82…19ef` | `production` | `Active` | `2026-04-02 09:00:12Z` |
| `rel-411` | `catalog-api` | `7e2d8b4` | `sha256:1a90…77cd` | `production` | `Superseded` | `2026-04-01 14:22:05Z` |
| `rel-413` | `order-api` | `c41e0a9` | `sha256:9c31…02ab` | `staging` | `RolledBack` | `2026-04-02 10:05:44Z` |

## 5. Код в проекте ProductsFlow

- [`backend/services/Catalog/Dockerfile`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/Dockerfile) — реальный multi-stage Dockerfile сервиса Catalog с кэшированием слоёв восстановления пакетов и сборкой минимального runtime-образа.
- [`backend/loadtests/k6/catalog.js`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/loadtests/k6/catalog.js) — нагрузочный сценарий k6, который прогоняется против контейнеризованного окружения для проверки регрессий.
- [`backend/tests/ProductsFlow.Infrastructure.IntegrationTests/OutboxEndToEndTests.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/tests/ProductsFlow.Infrastructure.IntegrationTests/OutboxEndToEndTests.cs) — интеграционные тесты на базе Docker и Testcontainers (реальные PostgreSQL и брокеры).
- [`backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Program.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Program.cs) — конфигурация веб-хоста, health-проб и корректной остановки приложения в контейнере.

## 6. Развёрнутый рассказ для интервью (~5 минут)

> **1. Git в командной разработке (~1 мин).**
> «В ежедневной работе с Git для меня важны предсказуемая история и безопасность общих веток. Личную ветку перед ревью я обновляю через `git fetch` и `rebase`, чтобы убрать лишние merge-коммиты, но для общих веток вроде `main` действует железное правило: никакого `rebase` и `force push` — откатываем сломанный релиз только через `git revert`, который сохраняет аудит. Если нужно перенести срочный фикс в релизную ветку, использую `cherry-pick`, а для поиска неочевидной регрессии в сотнях коммитов — `git bisect`, который находит виновный коммит за `O(log N)` шагов».
>
> **2. Multi-stage Docker для .NET (~1.5 мин).**
> «Dockerfile для .NET-сервисов я всегда строю как multi-stage. Первый этап на базе `dotnet/sdk` компилирует проект, причём я сначала копирую `Directory.Packages.props` и `.csproj`-файлы, делаю `dotnet restore`, и только потом копирую исходники — благодаря кэшированию слоёв Docker сборка при правке кода занимает секунды. Во второй этап на базе `aspnet` (или `chiseled`-образа) попадают только скомпилированные артефакты — образ весит ~120–200 МБ вместо гигабайта и не содержит SDK или компилятора. Обязательно прописываем `.dockerignore`, запускаем процесс от non-root пользователя `$APP_UID` на порту 8080 и используем exec-форму `ENTRYPOINT ["dotnet", "App.dll"]`, чтобы процесс стал PID 1».
>
> **3. Сигналы Linux и Graceful Shutdown (~1 мин).**
> «Почему PID 1 критически важен? Когда Kubernetes выводит под из ротации при деплое, он шлёт процессу сигнал `SIGTERM (15)`. Если `ENTRYPOINT` написан в shell-форме, `SIGTERM` проглатывается `/bin/sh`, приложение не начинает плавную остановку, а через `terminationGracePeriodSeconds` kubelet убивает под сигналом `SIGKILL (9)` — обрываются активные HTTP-запросы и транзакции. С exec-формой .NET-хост честно ловит `SIGTERM`, перестаёт принимать новый трафик, дожидается завершения текущих запросов и корректно закрывает консьюмеры Kafka/RabbitMQ».
>
> **4. Диагностика в Linux-среде (~1 мин).**
> «Базовый набор Linux-команд сильно экономит время при разборе проблем на стенде и в CI: `ss -tulpn` проверяет, слушается ли порт и нет ли переполнения сокетов, `ulimit -n` показывает лимит открытых файловых дескрипторов (а каждый TCP-сокет в Linux — это дескриптор), `df -h` и `du -sh` быстро ловят забитый диск, а `curl -v` и `dig` отделяют проблемы DNS и TLS от проблем кода приложения».
>
> **5. Связь с CI/CD и воспроизводимостью (~0.5 мин).**
> «Когда сборка, тесты на Testcontainers (как в `OutboxEndToEndTests.cs`) и финальный контейнер описаны декларативно в репозитории, а в кластер деплоится конкретный неизменяемый `image_digest`, исчезает проблема «у меня на машине работало» и появляется прозрачный откат на предыдущий digest за секунды».

## 7. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `SIGTERM` и K8s | «Как избежать 502-ошибок в момент остановки пода при Rolling Update?» | `preStop` sleep 5–10 с, пока Endpoints/kube-proxy обновят таблицы маршрутизации, + `Readiness` probe + `SIGTERM` Graceful Shutdown. |
| `OOMKill` / контейнеры | «Что означает exit code 137 у контейнера и как .NET узнаёт лимиты RAM/CPU?» | `137 = 128 + 9 (SIGKILL)` от Linux OOM Killer при превышении `memory.max` cgroups v2. .NET читает cgroups автоматически и ограничивает кучу GC (~75% лимита). Подробнее → `profiling-diagnostics-dotnet-linux-k8s.md`. |
| Docker-слои | «Уменьшится ли размер образа, если в следующем `RUN` удалить временный файл из предыдущего `RUN`?» | Нет! Слои неизменяемы (UnionFS / OverlayFS) — файл лишь скроется whiteout-меткой, но останется в нижнем слое. Удалять нужно в той же команде `RUN ... && rm -rf ...`. |
| `git reset` vs `revert` | «Как спасти коммиты после случайного `git reset --hard`?» | Через `git reflog` найти старый SHA `HEAD@{n}` и сделать `git checkout -b rescue <sha>` или `git reset --hard <sha>`. |
| `Chiseled` образы | «Как отладить chiseled-контейнер в K8s, если внутри нет даже `bash` и `sh`?» | Через `kubectl debug -it <pod> --image=... --target=<container>` (ephemeral containers) с общим process namespace. |
