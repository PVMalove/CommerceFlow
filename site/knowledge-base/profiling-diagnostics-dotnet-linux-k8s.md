# Профилирование и диагностика .NET в Linux и Kubernetes: от CPU Flamegraph до OOMKill 137

Конспект уровня **Senior** по расследованию инцидентов производительности в .NET: диагностика CPU, утечек памяти и ThreadPool Starvation через `dotnet-counters`, `dotnet-trace`, `dotnet-gcdump` и `dotnet-dump`, микробенчмарки `BenchmarkDotNet`, механика Linux cgroups v2 (CFS CPU Throttling и OOMKill 137) и отладка в Kubernetes.

## 1. Триаж проблемы: карта инструментов диагностики .NET

| Симптом в проде | Первый инструмент | Что именно смотрим |
| --- | --- | --- |
| Растёт p99, CPU низкий | `dotnet-counters` (`System.Runtime`) | `ThreadPool Queue Length`, `Lock Contention Count`, `Exception Count` (признаки **ThreadPool Starvation** или блокировок). |
| CPU 100%, медленный ответ | `dotnet-trace` (`cpu-sampling`, Speedscope / Flamegraph) | Самые широкие плато на Flamegraph: сериализация, Regex, LINQ, криптография, GC. |
| Медленно растёт RAM и происходит OOMKill 137 | `dotnet-gcdump` (2 снимка с интервалом 10 мин) | Diff по типам объектов и **Retention Path** к `GC Root` (кто держит ссылку: `static`, `event`, кэш, `Timer`). |
| Под «завис», запросы не отвечают | `dotnet-dump collect` и `dotnet-dump analyze` | `clrthreads`, `parallelstacks`, `syncblk` (поиск Deadlock и `sync-over-async` с `.Result` / `.Wait()`). |
| Споры о скорости кода до релиза | `BenchmarkDotNet` (`[MemoryDiagnoser]`) | Среднее, p95, `Allocated` байт и сборки `Gen0/Gen1/Gen2` на операцию. |

```bash
# 1. Живые метрики рантайма и Kestrel: сразу видно Starvation, % Time in GC и рост исключений.
dotnet-counters monitor -p <PID> --counters System.Runtime,Microsoft.AspNetCore.Hosting

# 2. Сэмплирование CPU за 30 секунд в формате Speedscope для анализа Flamegraph.
dotnet-trace collect -p <PID> --duration 00:00:30 --format Speedscope

# 3. Лёгкий снимок графа объектов (без секретов и строк): снимаем дважды с паузой 10-15 мин для diff.
dotnet-gcdump collect -p <PID> -o leak-t1.gcdump

# 4. Полный дамп процесса при зависании: разбираем потоки и стеки через dotnet-dump analyze.
dotnet-dump collect -p <PID> -o hang.dmp
```

## 2. Linux cgroups v2 в Kubernetes: OOMKill (137) и CPU Throttling

**OOMKill (Exit Code 137 = 128 + 9 `SIGKILL`)** происходит, когда ядро Linux видит, что сумма **RSS и Page Cache / Anon memory** контейнера превысила `limits.memory` (`memory.max` в cgroups v2).

Под часто падает даже тогда, когда `GC Heap Size` заметно меньше лимита контейнера. Итоговая память контейнера складывается из управляемой кучи GC и **Unmanaged/Native памяти**: JIT-кода, стеков потоков, нативных буферов OpenSSL, Npgsql и Kafka (`librdkafka`), вызовов `Marshal.AllocHGlobal` и фрагментации LOH. Рантайм .NET 8 и .NET 9 автоматически читает лимиты cgroups, задаёт `GCHeapHardLimit` примерно в 75% от лимита контейнера, а **DATAS** динамически сжимает кучу при спаде трафика.

**CPU Throttling (CFS Quota)** проявляется иначе. Если в Kubernetes стоит `limits.cpu: 1000m`, планировщик Linux выдаёт квоту `100ms` на каждый 100-миллисекундный период. Когда Server GC или 8 рабочих потоков разом сжигают `100ms` за первые `15ms` реального времени, ядро **замораживает процесс на оставшиеся `85ms`**. Из-за этого возникают необъяснимые всплески p99 (tail latency) при средней загрузке CPU всего 40%.

Чтобы диагностировать троттлинг, отслеживайте метрику `container_cpu_cfs_throttled_periods_total`. Подбирайте реалистичные `requests.cpu` и по политике кластера либо поднимайте `limits.cpu`, либо убирайте жёсткий CPU limit для latency-critical сервисов, оставляя честные `requests`.

> **Главная ошибка:** выставлять тесный `limits.cpu` (например `500m` или `1000m`) на многопоточный .NET-под с Server GC и смотреть только на среднюю загрузку CPU. При средней загрузке 40% планировщик CFS замораживает под на десятки миллисекунд каждый период, и p99 вырастает в 10 раз даже без единого бага в коде приложения.

## 3. Типовые сценарии расследования

1. **Утечка управляемой памяти.** Снимаем два `dotnet-gcdump` с разницей 15 минут и сравниваем diff. Если растут `Task`, `CancellationTokenSource` (токен отмены: разделение на `Source`, который командует отменой, и `Token`, который только слушает сигнал, защищает вызывающий код) или `byte[]`, смотрим `Retention Path`. Обычно ссылку держит забытая подписка на `event` синглтона или `MemoryCache` без `SizeLimit`.
2. **Утечка неуправляемой памяти.** Снимок `dotnet-gcdump` держится на 150 МБ, а RSS процесса в `top` или `cat /proc/<pid>/status` вырос до 1.8 ГБ. В этом случае течёт нативный драйвер (`librdkafka`, SkiaSharp, незакрытые `SafeHandle` или `Regex` без кэша). Проверяем `/proc/<pid>/smaps` и команды `eeheap` и `dumpheap` внутри `dotnet-dump`.
3. **ThreadPool Starvation.** Метрика `ThreadPool Queue Length` поднимается выше 50, `Thread Count` ползёт вверх примерно на 1 поток в секунду по Hill-Climbing, а CPU остаётся низким. Снимаем `dotnet-dump` и выполняем `parallelstacks`: команда сразу показывает десятки потоков (например 60), застрявших на `Task.Wait()` или `Monitor.Enter`.
4. **Отладка chiseled и distroless контейнера без shell.** В продакшен-образ не нужно устанавливать утилиты диагностики. Подключаем эфемерный контейнер с общим пространством процессов:

```bash
# Подключаем SDK-контейнер к пространству процессов рабочего пода (--share-processes),
# чтобы dotnet-counters/trace/gcdump увидели сокет /tmp/dotnet-diagnostic-<pid>-*-socket.
kubectl debug -it <pod> \
  --image=mcr.microsoft.com/dotnet/sdk:9.0 \
  --target=<app-container> \
  --share-processes
```

## 4. Как это выглядит в БД (пример строк)

Таблица `perf_incident_diagnostics` в PostgreSQL хранит реестр инцидентов производительности и снятых артефактов для Postmortem:

| incident_id | service_name | symptom | root_cause | metric_before_p99_ms | metric_after_p99_ms | artifact_ref |
| --- | --- | --- | --- | --- | --- | --- |
| `inc-204` | `catalog-api` | `CFS Throttling 42%` | `limits.cpu=500m + Server GC` | `480` | `28` | `s3://diag/inc-204.speedscope` |
| `inc-209` | `storefront-bff` | `OOMKill 137` | `LOH byte[] без ArrayPool` | `310` | `19` | `s3://diag/inc-209.gcdump` |
| `inc-215` | `order-api` | `ThreadPool Starvation` | `sync-over-async .Result` | `2400` | `35` | `s3://diag/inc-215.dmp` |

## 5. Код в проекте ProductsFlow

- [`backend/observability/grafana/productsflow-highload-slo-dashboard.json`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/observability/grafana/productsflow-highload-slo-dashboard.json): дашборд Grafana со SLO, перцентилями p95 и p99, метриками GC, ThreadPool и деградациями.
- [`backend/loadtests/k6/catalog.js`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/loadtests/k6/catalog.js): воспроизводимый нагрузочный скрипт k6 для снятия профилей и проверки исправлений до релиза.
- [`backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Decorators/MetricsCommandHandlerDecorator.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Decorators/MetricsCommandHandlerDecorator.cs): сбор гистограмм длительности выполнения команд для раннего обнаружения деградаций.
- [`backend/libs/ProductsFlow.Messaging.Kafka/Diagnostics/KafkaDiagnostics.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Messaging.Kafka/Diagnostics/KafkaDiagnostics.cs): диагностические счётчики и трассировка взаимодействия с Kafka (`librdkafka`).

## 6. Развёрнутый рассказ для интервью (~5 минут)

> **1. Принцип «сначала измерь, потом оптимизируй» (~1 мин).**
> «Когда в продакшене растёт p99 или падает под, я начинаю с метрик на дашборде (вроде нашего `productsflow-highload-slo-dashboard.json`), а не с догадок по исходному коду. Сначала я отношу сбой к одной из четырёх веток: CPU, память, ожидания (ThreadPool и блокировки) или внешние I/O-зависимости. Для .NET в Linux доступен полный родной стек диагностики (`dotnet-counters`, `dotnet-trace`, `dotnet-gcdump` и `dotnet-dump`), причём в chiseled-контейнере мы подключаем его через `kubectl debug` с общим process namespace, не добавляя лишних утилит в прод-образ».
>
> **2. Поиск узких мест по CPU и аллокациям (~1 мин).**
> «Если CPU упирается в потолок или растёт время в GC, я снимаю 30-секундный `dotnet-trace` в формате Speedscope и открываю Flamegraph. Самые широкие плато сразу показывают источник нагрузки: лишнюю сериализацию, компиляцию Regex, тяжёлый LINQ или частый Gen2 GC. Найденную гипотезу я проверяю локально в `BenchmarkDotNet` с `[MemoryDiagnoser]`, а затем гоняю под нагрузкой k6-сценарием вроде `loadtests/k6/catalog.js`, чтобы увидеть реальный эффект по p99 и Allocation Rate».
>
> **3. Расследование утечек памяти и OOMKill 137 (~1 мин).**
> «Exit code 137 в Kubernetes означает, что ядро Linux убило контейнер через OOMKiller (`128 + SIGKILL`). Здесь нужно разделить управляемую и нативную память. Если растёт управляемая куча, мы снимаем два `dotnet-gcdump` с интервалом 10-15 минут и смотрим diff по типам и Retention Path к GC Root. Чаще всего утечку держит забытая отписка от `event`, безлимитный кэш или недиспознутые `CancellationTokenSource`. Если `gcdump` маленький, а RSS контейнера упёрся в лимит, течёт native-память (например буферы `librdkafka` или незакрытые нативные ресурсы), и мы разбираем `/proc/<pid>/smaps` и полный `dotnet-dump`».
>
> **4. ThreadPool Starvation и зависания (~1 мин).**
> «Типичный коварный кейс в ASP.NET Core выглядит так: CPU держится на 15%, а p99 улетает за 2 секунды. Открываем `dotnet-counters` и видим растущий `ThreadPool Queue Length` и медленно ползущее число потоков. Это ThreadPool Starvation. Снимаем `dotnet-dump` и запускаем `parallelstacks`: через 10 секунд видны десятки потоков, застрявших на `sync-over-async` `.Result`, `.Wait()` или длинном `lock`».
>
> **5. Коварство Kubernetes CFS CPU Throttling (~1 мин).**
> «Частая инфраструктурная ловушка Senior-уровня связана с CFS CPU Throttling в cgroups v2. При жёстком `limits.cpu` многопоточный .NET с Server GC выжигает всю 100-миллисекундную квоту за 15 мс, после чего ядро замораживает под на оставшиеся 85 мс. Из-за этого p99 подскакивает на ровном месте. Поэтому на дашбордах мы держим рядом метрику `container_cpu_cfs_throttled_periods_total`, включаем DATAS в .NET 8 и .NET 9 и избегаем тесных CPU-лимитов на latency-критичных сервисах».

## 7. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `dotnet-gcdump` vs `dotnet-dump` | «Чем `gcdump` безопаснее полного `dump` в продакшене?» | `gcdump` снимает только граф типов и ссылок (десятки мегабайт, без содержимого строк и паролей, с короткой паузой). Полный `dump` копирует всю память процесса (гигабайты, содержит секреты и PII, дольше замораживает под). |
| `BenchmarkDotNet` | «Зачем нужен `BenchmarkDotNet`, если можно просто замерить через `Stopwatch`?» | `Stopwatch` искажает замеры из-за JIT warmup (Tiered Compilation), переключений контекста, фонового GC и удаления мёртвого кода (DCE). `BenchmarkDotNet` делает прогрев, изоляцию процессов, статистику и точный подсчёт аллокаций. |
| `Server GC` vs `Workstation GC` | «Когда в контейнере стоит выключить Server GC?» | На очень маленьких подах (до 1-2 vCPU и до 512 МБ RAM), где несколько куч Server GC создают лишний расход памяти, хотя в .NET 8 и .NET 9 DATAS во многом решил эту задачу. Подробнее в `dotnet-gc-datas-loh-poh-span.md`. |
| `OOMKill 137` | «Почему память в `top` не сразу падает после того, как GC освободил объекты?» | GC возвращает свободные страницы ОС лениво, кэшируя сегменты под будущие аллокации, а аллокатор `glibc` (`malloc`) удерживает освобождённые арены. В .NET 8+ DATAS отдаёт память агрессивнее. |
| `dotnet-monitor` | «Как автоматически снять дамп ровно в момент всплеска p99 ночью?» | Запустить sidecar **`dotnet-monitor`** с egress-правилами: триггер по `CPU > 85%` или `GC Heap > 70%` автоматически выгрузит trace или gcdump в S3 / MinIO. |
