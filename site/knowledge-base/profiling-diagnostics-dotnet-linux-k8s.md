# Профилирование и диагностика .NET в Linux и Kubernetes: от CPU Flamegraph до OOMKill 137

Конспект уровня **Senior** по поиску реальных проблем в продакшене .NET: диагностика CPU, утечек памяти и ThreadPool Starvation с помощью `dotnet-counters`, `dotnet-trace`, `dotnet-gcdump`, `dotnet-dump`, микробенчмарки `BenchmarkDotNet`, механика Linux cgroups v2 (CFS CPU Throttling vs OOMKill 137) и расследование инцидентов в Kubernetes.

## 1. Триаж проблемы: карта инструментов диагностики .NET

| Симптом в проде | Первый инструмент | Что именно смотрим |
| --- | --- | --- |
| Растёт p99, CPU низкий | `dotnet-counters` (`System.Runtime`) | `ThreadPool Queue Length`, `Lock Contention Count`, `Exception Count` (признаки **ThreadPool Starvation** или блокировок). |
| CPU 100%, медленный ответ | `dotnet-trace` (`cpu-sampling` → Speedscope / Flamegraph) | Самые широкие плато на Flamegraph: сериализация, Regex, LINQ, криптография, GC. |
| Медленно растёт RAM → OOMKill 137 | `dotnet-gcdump` (2 снимка с интервалом 10 мин) | Diff по типам объектов + **Retention Path** к `GC Root` (кто держит ссылку: `static`, `event`, кэш, `Timer`). |
| Под «завис», запросы не отвечают | `dotnet-dump collect` → `dotnet-dump analyze` | `clrthreads`, `parallelstacks`, `syncblk` (поиск Deadlock, `sync-over-async` `.Result`/`.Wait()`). |
| Споры о скорости кода до релиза | `BenchmarkDotNet` (`[MemoryDiagnoser]`) | Среднее, p95, `Allocated` байт и сборки `Gen0/Gen1/Gen2` на операцию. |

```bash
# Быстрый чеклист команд диагностики внутри контейнера или через kubectl debug
dotnet-counters monitor -p <PID> --counters System.Runtime,Microsoft.AspNetCore.Hosting
dotnet-trace collect -p <PID> --duration 00:00:30 --format Speedscope
dotnet-gcdump collect -p <PID> -o leak-t1.gcdump
dotnet-dump collect -p <PID> -o hang.dmp
```

## 2. Linux cgroups v2 в Kubernetes: OOMKill (137) и CPU Throttling

- **OOMKill (Exit Code 137 = 128 + 9 `SIGKILL`):** ядро Linux убивает процесс, когда его **RSS + Page Cache / Anon memory** превышает `limits.memory` (`memory.max` в cgroups v2).
  - **Почему падает, хотя `GC Heap Size` меньше лимита?** Память контейнера = Управляемая куча GC + **Unmanaged/Native память** (JIT-код, потоки, буферы OpenSSL/Npgsql/Kafka `librdkafka`, `Marshal.AllocHGlobal`, LOH фрагментация).
  - .NET 8/9 читает cgroups автоматически и ограничивает `GCHeapHardLimit` примерно ~75% от лимита контейнера, а **DATAS** динамически сжимает кучу при спаде нагрузки.
- **CPU Throttling (CFS Quota):** если в Kubernetes задан `limits.cpu: 1000m`, планировщик Linux выдаёт квоту `100ms` на каждые `100ms` периода. Если Server GC или 8 потоков приложения разом съели `100ms` за первые `15ms` реального времени — ядро **замораживает процесс на оставшиеся `85ms`**! Это создаёт необъяснимые всплески p99 (tail latency) при средней загрузке CPU всего 40%.
  - **Инженерный фикс:** смотреть метрику `container_cpu_cfs_throttled_periods_total`, аккуратно подбирать `requests.cpu` (и по политике кластера либо поднимать `limits.cpu`, либо убирать жёсткий CPU limit для latency-critical сервисов, оставляя честные `requests`).

## 3. Типовые сценарии расследования

1. **Утечка управляемой памяти:** два `dotnet-gcdump` с разницей 15 минут → видим рост `Task` / `CancellationTokenSource` (токен отмены — разделение на Source (кто командует отменой) и Token (кто только слушает сигнал) защищает вызывающий код) / `byte[]` → `Retention Path` показывает подписку на `event` синглтона или `MemoryCache` без `SizeLimit`.
2. **Утечка неуправляемой памяти:** `dotnet-gcdump` стабилен (150 МБ), а RSS процесса в `top`/`cat /proc/<pid>/status` вырос до 1.8 ГБ → виноват нативный драйвер (`librdkafka`, SkiaSharp, незакрытые `SafeHandle`, `Regex` без кэша) → смотрим `/proc/<pid>/smaps` и `dotnet-dump` (`eeheap`, `dumpheap`).
3. **ThreadPool Starvation:** `ThreadPool Queue Length > 50`, `Thread Count` медленно ползёт вверх (+1 поток в секунду по Hill-Climbing), CPU низкий → снимаем `dotnet-dump`, команда `parallelstacks` мгновенно показывает 60 потоков, застрявших на `Task.Wait()` или `Monitor.Enter`.
4. **Отладка chiseled/distroless контейнера без shell:** используем `kubectl debug -it <pod> --image=mcr.microsoft.com/dotnet/sdk:9.0 --target=<app-container> --share-processes` — диагностические утилиты подключаются к сокету `/tmp/dotnet-diagnostic-<pid>-*-socket` без установки мусора в прод-образ!

## 4. Как это выглядит в БД (пример строк)

Таблица `perf_incident_diagnostics` (PostgreSQL — реестр инцидентов производительности и снятых артефактов для Postmortem):

| incident_id | service_name | symptom | root_cause | metric_before_p99_ms | metric_after_p99_ms | artifact_ref |
| --- | --- | --- | --- | --- | --- | --- |
| `inc-204` | `catalog-api` | `CFS Throttling 42%` | `limits.cpu=500m + Server GC` | `480` | `28` | `s3://diag/inc-204.speedscope` |
| `inc-209` | `storefront-bff` | `OOMKill 137` | `LOH byte[] без ArrayPool` | `310` | `19` | `s3://diag/inc-209.gcdump` |
| `inc-215` | `order-api` | `ThreadPool Starvation` | `sync-over-async .Result` | `2400` | `35` | `s3://diag/inc-215.dmp` |

## 5. Код в проекте ProductsFlow

- [`backend/observability/grafana/productsflow-highload-slo-dashboard.json`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/observability/grafana/productsflow-highload-slo-dashboard.json) — дашборд Grafana со SLO, перцентилями p95/p99, метриками GC, ThreadPool и деградациями.
- [`backend/loadtests/k6/catalog.js`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/loadtests/k6/catalog.js) — воспроизводимый нагрузочный скрипт k6 для снятия профилей и проверки фиксов до выката.
- [`backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Decorators/MetricsCommandHandlerDecorator.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Decorators/MetricsCommandHandlerDecorator.cs) — сбор гистограмм длительности выполнения команд для раннего обнаружения деградаций.
- [`backend/libs/ProductsFlow.Messaging.Kafka/Diagnostics/KafkaDiagnostics.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Messaging.Kafka/Diagnostics/KafkaDiagnostics.cs) — диагностические счётчики и трассировка взаимодействия с Kafka (`librdkafka`).

## 6. Развёрнутый рассказ для интервью (~5 минут)

> **1. Принцип «сначала измерь, потом оптимизируй» (~1 мин).**
> «Когда в продакшене деградирует p99 или падает под, я никогда не гадаю по исходникам — сначала смотрю метрики на дашборде (как наш `productsflow-highload-slo-dashboard.json`) и разделяю класс проблемы на четыре ветки: CPU, память, ожидания (ThreadPool/блокировки) или внешние I/O-зависимости. Для .NET в Linux у нас есть полный родной стек диагностики — `dotnet-counters`, `dotnet-trace`, `dotnet-gcdump` и `dotnet-dump` — и его даже не нужно зашивать в прод-образ: в chiseled-контейнере мы подключаемся через `kubectl debug` с общим process namespace».
>
> **2. Поиск CPU и аллокационных узких мест (~1 мин).**
> «Если CPU упирается в потолок или растёт время в GC, я снимаю 30-секундный `dotnet-trace` в формате Speedscope и открываю Flamegraph. На нём сразу видны самые широкие плато — лишняя сериализация, компиляция Regex, тяжёлый LINQ или частый Gen2 GC. Когда нахожу кандидата на оптимизацию, подтверждаю гипотезу локально в `BenchmarkDotNet` с `[MemoryDiagnoser]` и проверяю под нагрузкой через k6-сценарий вроде `loadtests/k6/catalog.js`, чтобы видеть реальный эффект по p99 и Allocation Rate».
>
> **3. Расследование утечек памяти и OOMKill 137 (~1 мин).**
> «Exit code 137 в Kubernetes означает, что ядро Linux убило контейнер по OOMKiller (`128 + SIGKILL`). Здесь важно разделять управляемую и нативную память. Если растёт управляемая куча — снимаем два `dotnet-gcdump` с интервалом 10–15 минут, смотрим diff по типам и Retention Path к GC Root (чаще всего это забытая отписка от `event`, безлимитный кэш или утекающие `CancellationTokenSource`). Если `gcdump` маленький, а RSS контейнера упёрся в потолок — значит течёт native-память (например, буферы `librdkafka` или незакрытые нативные ресурсы), и мы идём в `/proc/<pid>/smaps` и полный `dotnet-dump`».
>
> **4. ThreadPool Starvation и зависания (~1 мин).**
> «Классический коварный кейс в ASP.NET Core: CPU на уровне 15%, а p99 улетел за 2 секунды. Открываем `dotnet-counters` и видим растущий `ThreadPool Queue Length` и ползущее число потоков — это ThreadPool Starvation. Снимаем `dotnet-dump` и запускаем `parallelstacks`: через 10 секунд видим десятки потоков, застрявших на одном `sync-over-async` `.Result`/`.Wait()` или длинном `lock`».
>
> **5. Коварство Kubernetes CFS CPU Throttling (~1 мин).**
> «Ещё одна чисто инфраструктурная ловушка Senior-уровня — CFS CPU Throttling в cgroups v2. Если задать жёсткий `limits.cpu`, многопоточный .NET с Server GC успевает выжечь всю 100-миллисекундную квоту за 15 мс, после чего ядро замораживает под на 85 мс — p99 прыгает на ровном месте. Поэтому на дашбордах всегда держим рядом метрику `container_cpu_cfs_throttled_periods_total`, настраиваем DATAS в .NET 8/9 и не ставим неадекватно тесные CPU-лимиты на latency-критичные сервисы».

## 7. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `dotnet-gcdump` vs `dotnet-dump` | «Чем `gcdump` безопаснее полного `dump` в продакшене?» | `gcdump` снимает только граф типов и ссылок (десятки мегабайт, без содержимого строк/паролей и с короткой паузой); полный `dump` копирует всю память (гигабайты, содержит секреты/PII и дольше замораживает процесс). |
| `BenchmarkDotNet` | «Зачем нужен `BenchmarkDotNet`, если можно просто замерить через `Stopwatch`?» | `Stopwatch` врёт из-за JIT warmup (Tiered Compilation), переключений контекста, фонового GC и оптимизаций мёртвого кода (DCE); `BenchmarkDotNet` делает прогрев, изоляцию процессов, статистику и замер аллокаций. |
| `Server GC` vs `Workstation GC` | «Когда в контейнере стоит выключить Server GC?» | На очень маленьких подах (≤ 1–2 vCPU и ≤ 512 МБ RAM), где несколько куч Server GC дают лишний оверхед памяти, хотя в .NET 8/9 DATAS уже во многом решил эту проблему. Подробнее → `dotnet-gc-datas-loh-poh-span.md`. |
| `OOMKill 137` | «Почему память в `top` не сразу падает после того, как GC освободил объекты?» | GC возвращает свободные страницы ОС лениво (кэширует сегменты для будущих аллокаций), а аллокатор `glibc` (`malloc`) держит освобождённые арены; в .NET 8+ DATAS помогает отдавать память агрессивнее. |
| `dotnet-monitor` | «Как автоматически снять дамп ровно в момент всплеска p99 ночью?» | Настроить sidecar **`dotnet-monitor`** с egress-правилами (триггер по `CPU > 85%` или `GC Heap > 70%` → автоматическая выгрузка trace/gcdump в S3/MinIO). |
