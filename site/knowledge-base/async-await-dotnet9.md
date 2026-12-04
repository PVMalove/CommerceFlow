# Как работает `async`/`await` в .NET 9

Шпаргалка для собеседования Senior .NET. Основной сценарий — C# в Release, стандартный `AsyncTaskMethodBuilder` и обычные `await` над `Task` или `ValueTask` (задача-структура — приставка Value предупреждает, что это struct (нельзя await'ить дважды!), экономящий аллокацию при быстром синхронном пути). Имена внутренних полей и оптимизации относятся к реализации рантайма.

## 1. Стек, куча и машина состояний

**Суть.** При незавершённом `await` методу нужно сохранить место продолжения, awaiter и значения, которые понадобятся после возобновления. Фрейм первого вызова `MoveNext()` к этому моменту уже может исчезнуть.

**Механика.** В Release компилятор обычно генерирует `struct`, реализующую `IAsyncStateMachine`. Метод-обёртка создаёт её как локальную переменную, инициализирует билдер и вызывает `Start(ref stateMachine)`. Первый `MoveNext()` выполняется синхронно в вызывающем потоке. Полями машины становятся параметры, используемые её кодом, и локальные значения, которые должны пережить приостановку. Локальные, которым переживать её не нужно, могут остаться локальными в `MoveNext()`.

**Компромиссы.** `struct` описывает семантику значения. JIT может разместить локальное значение на стеке или оптимизировать его размещение, а поле структуры может лежать внутри объекта в куче. При выходе из метода освобождается его фрейм логически, без обязательного обнуления памяти. В Debug компилятор может сгенерировать машину состояний как класс.

```mermaid
flowchart TD
    start["Обёртка вызывает Start"] --> move["Первый MoveNext выполняется синхронно"]
    move --> check{"awaiter.IsCompleted?"}
    check -->|Да| result["GetResult сразу"]
    check -->|Нет| save["Сохранить state и awaiter"]
    save --> register["Получить box и зарегистрировать продолжение"]
    register --> ret["Выход из MoveNext"]
    ret -.-> resume["Продолжение вызывает новый MoveNext"]
    resume --> result
```

## 2. Что происходит внутри `MoveNext()`

```csharp
public async Task ProcessOrderAsync(Guid orderId)
{
    var order = await _repo.GetAsync(orderId);
    await _paymentClient.PayAsync(order);
}
```

`orderId` нужен машине для вызова `_repo.GetAsync`. Переменная `order` появляется после первого `await` и используется до приостановки на втором `await`. В этом примере сохранять `order` между вызовами `MoveNext()` не требуется. Если добавить использование `order` после оплаты, компилятору понадобится сохранить его.

| Момент | Что выполняет машина состояний |
| --- | --- |
| Первый вход, `state = -1` | Вызывает `GetAsync(orderId)`, получает awaiter и проверяет `IsCompleted`. |
| `IsCompleted == true` | Вызывает `GetResult()` сразу. Операция уже может быть успешной, отменённой или завершившейся с ошибкой. |
| Первый `await` приостанавливает метод | Сохраняет awaiter и `state = 0`, вызывает `AwaitUnsafeOnCompleted(ref awaiter, ref this)` и выходит из `MoveNext()`. Обёртка возвращает вызывающему свой `Task`. |
| Возобновление с `state = 0` | Восстанавливает сохранённый awaiter, очищает его поле, возвращает `state` в `-1` и вызывает `GetResult()`. Только после этого получает `order` и вызывает `PayAsync(order)`. |
| Второй `await` приостанавливает метод | Сохраняет awaiter оплаты и `state = 1`. Продолжение позднее вызывает `MoveNext()` того же box. |
| Успех, `state = -2` | `builder.SetResult()` завершает `Task` метода. Уже зарегистрированные продолжения вызывающего кода становятся готовы к выполнению. |
| Необработанное исключение, `state = -2` | Сгенерированный `catch` передаёт исключение в `builder.SetException(ex)`. Для `OperationCanceledException` стандартный билдер завершает задачу как `Canceled`, для остальных исключений — как `Faulted`. |

Значения `0` и `1` соответствуют точкам возобновления в этом примере. Возобновление использует сохранённый awaiter и пропускает повторный вызов уже запущенной операции. Исключение ожидаемой задачи наблюдается при `GetResult()`, а успешный `GetResult()` на первом шаге выдаёт `order`.

### 2.1. Как `IsCompleted` выбирает путь

Компилятор заранее генерирует обе ветки. Какая из них сработает, определяет **значение `awaiter.IsCompleted` в момент проверки**. Один и тот же `await` в разных вызовах метода может пройти по разным веткам. Например, операция могла начаться раньше и завершиться как раз к моменту проверки.

```csharp
// Псевдокод первого входа для стандартного TaskAwaiter<T>.
var awaiter = operation.GetAwaiter();

if (awaiter.IsCompleted)
{
    result = awaiter.GetResult(); // Продолжаем в текущем MoveNext.
}
else
{
    _state = 0;
    _savedAwaiter = awaiter;
    _builder.AwaitUnsafeOnCompleted(ref awaiter, ref this);
    return; // Выходим из MoveNext. GetResult вызовется при возобновлении.
}
```

- **Fast-Path (`true`).** `GetResult()` вызывается сразу в текущем потоке. Для `Task` свойство истинно в любом конечном состоянии: `RanToCompletion`, `Faulted` или `Canceled`. Успех возвращает результат, ошибка и отмена поднимают исключение. Эта ветка не создаёт box. Если метод уже приостанавливался раньше, текущий `MoveNext()` может выполняться внутри существующего box.
- **Slow-Path (`false`).** Машина сохраняет точку возобновления и awaiter, регистрирует продолжение и возвращает управление вызывающему коду. Стандартный билдер создаёт box при первой приостановке и использует его повторно при следующих. Операция может завершиться между проверкой и регистрацией. Стандартный awaiter учитывает эту гонку.

[Разбор сгенерированного кода в .NET Blog](https://devblogs.microsoft.com/dotnet/how-async-await-really-works/) · [Контракт `TaskAwaiter.IsCompleted`](https://learn.microsoft.com/en-us/dotnet/api/system.runtime.compilerservices.taskawaiter.iscompleted?view=net-9.0)

### 2.2. Что влияет на путь в реальном коде

| Сценарий | Когда возможен Fast-Path | Когда возможен Slow-Path |
| --- | --- | --- |
| Кэш или готовая задача | `ValueTask.FromResult(value)`, `Task.FromResult(value)` или `Task.CompletedTask` уже завершены. | После промаха код дошёл до операции, чей awaiter ещё не завершён. |
| Сеть, БД, HTTP, gRPC или брокер | Библиотека может вернуть результат из собственного буфера или завершить операцию до проверки. Для `PipeReader.ReadAsync()` данные могут быть уже опубликованы в пайпе. | Библиотека ждёт сетевые данные, доступное соединение или завершение чтения и разбора ответа. Наличие байтов в буфере ОС само по себе не определяет готовность операции `ReadAsync()`. |
| Таймер | `Task.Delay(0)` даёт готовую задачу, если токен не отменён. Ранее начатая задержка тоже может уже истечь. | В момент проверки задержка ещё выполняется. |
| `SemaphoreSlim.WaitAsync()` | Слот доступен и получен сразу. | Все слоты заняты и ожидание ещё активно. |
| `ChannelReader<T>.ReadAsync()` | Элемент уже доступен или канал завершился и чтение сразу сообщает об этом. | Канал открыт, а чтение ещё ждёт элемент. |
| Guard clause до первого `await` | Ранний `return` завершает метод синхронно. В этой ветке проверка `IsCompleted` вообще не выполняется. | Если валидация прошла, путь определит тот `await`, до которого дойдёт метод. |

### 2.3. Пример: репозиторий с кэшированием

```csharp
public async ValueTask<User> GetUserAsync(int id)
{
    if (_cache.TryGetValue<User>(id, out var cached) && cached is not null)
    {
        return cached;
    }

    User user = await _db.QueryUserAsync(id);
    _cache.Set(id, user);
    return user;
}
```

```mermaid
flowchart TD
    lookup{"Пользователь есть в кэше?"}
    lookup -->|Да| hit["Вернуть User внутри ValueTask"]
    lookup -->|Нет| query["Вызвать QueryUserAsync"]
    query --> ready{"awaiter.IsCompleted?"}
    ready -->|Да| result["Вызвать GetResult"]
    ready -->|Нет| suspend["Сохранить состояние и зарегистрировать продолжение"]
    suspend -->|Возобновление| result
    result -->|Успех| save["Записать в кэш и вернуть User"]
```

| Исход вызова | `async Task<User>` | `async ValueTask<User>` со стандартным билдером |
| --- | --- | --- |
| Попадание в кэш, возвращается ненулевой `User` | Для обычного ссылочного типа `User` билдер создаёт завершённый `Task<User>`. | `User` хранится прямо в возвращаемом `ValueTask<User>`. Для представления результата объект задачи не нужен. |
| Промах, запрос уже успешно завершён при проверке | Метод заканчивается синхронно и возвращает завершённый `Task<User>`. | Метод заканчивается синхронно и возвращает результат внутри `ValueTask<User>`. |
| Промах, запрос ещё выполняется | Первая приостановка создаёт box, который служит возвращаемым `Task<User>`. | Стандартный билдер создаёт box, и возвращаемый `ValueTask<User>` оборачивает этот `Task<User>`. |

При условных 98% попаданий `ValueTask<User>` экономит объект задачи как минимум на успешных попаданиях. На долю реальных приостановок влияет готовность запроса в оставшихся 2% случаев. Общие аллокации зависят ещё и от кэша, драйвера и самих операций. [Поведение стандартного билдера `ValueTask<T>`](https://devblogs.microsoft.com/dotnet/async-valuetask-pooling-in-net-5/)

## 3. Почему на нескольких `await` используется один box

**Суть.** Для одного вызова `async Task` первый незавершённый `await` обычно создаёт один `AsyncStateMachineBox<TStateMachine>`. Этот объект одновременно является возвращаемым `Task` и хранит машину состояний в типизированном поле `StateMachine`. В современной реализации это копирование структуры в поле объекта. Классический CLR boxing возникает, например, при преобразовании значения структуры в переменную типа `IAsyncStateMachine`.

**Механика.** В билдере ссылка хранится в `m_task`. Критичен порядок записи на первой приостановке:

1. Билдер выделяет `AsyncStateMachineBox<TStateMachine>`.
2. Записывает ссылку на него в `m_task` билдера **исходной** структуры.
3. Копирует структуру целиком в `box.StateMachine`. Поле билдера копируется вместе со ссылкой на box.
4. На следующем незавершённом `await` билдер внутри `box.StateMachine` находит тот же box через `m_task`. `MoveNext()` обновляет состояние и awaiter прямо внутри `box.StateMachine`.

```mermaid
flowchart LR
    local["Исходная структура"] -->|"1. Запись builder.m_task"| box["Box, он же Task"]
    local -->|"2. Копирование структуры"| stored["Поле box.StateMachine"]
    box -->|"Содержит"| stored
    stored -->|"3. Скопированный builder.m_task"| box
```

Для стандартного `TaskAwaiter` рантайм может зарегистрировать сам box как продолжение. При общем пути для пользовательского awaiter билдер может передать делегат `MoveNextAction`, который кэшируется в box. В обоих случаях последующее ожидание возобновляет ту же машину. Отдельный вызов `ProcessOrderAsync` имеет собственный жизненный цикл. Вызванные из него асинхронные методы тоже могут создавать собственные box.

**Компромиссы.** Считать нужно конкретный объект. Если все `await` прошли синхронно, box не нужен. При синхронном успехе `async Task` обычно возвращает готовый кэшированный `Task`, а `async Task<T>` может потребовать объект задачи для результата, которого нет в кэше. Ошибки, вложенные операции и отдельные способы регистрации продолжений тоже могут выделять память. Десять приостановок в одном вызове обычно дают **один box этой машины**, а общий расход памяти зависит от всего пути выполнения.

В .NET Framework структура могла упаковываться через `IAsyncStateMachine`, а `Task`, делегат и объект для вызова `MoveNext` могли выделяться отдельно. Переработка в .NET Core 2.1 объединила задачу с хранилищем состояния. Последующие оптимизации позволили известным awaiter использовать сам box как продолжение. [История реализации в .NET Blog](https://devblogs.microsoft.com/dotnet/performance-improvements-in-net-core-3-0/)

## 4. Почему `AwaitUnsafeOnCompleted` называется именно так

| Понятие | Роль |
| --- | --- |
| `INotifyCompletion.OnCompleted` | Обычный путь регистрации продолжения. Например, стандартный `TaskAwaiter.OnCompleted` запрашивает перенос `ExecutionContext` на уровне awaiter. |
| `ICriticalNotifyCompletion.UnsafeOnCompleted` | Путь регистрации без автоматического переноса `ExecutionContext` на уровне стандартного awaiter. Компилятор выбирает `builder.AwaitUnsafeOnCompleted`, когда тип awaiter реализует `ICriticalNotifyCompletion`. Для `INotifyCompletion` используется `builder.AwaitOnCompleted`. |
| `ExecutionContext` | Логический контекст выполнения, например значения `AsyncLocal<T>` и текущая культура. Стандартный билдер захватывает его при приостановке и использует при возобновлении `MoveNext()`. |
| `SynchronizationContext` / `TaskScheduler` | Механизмы выбора места выполнения продолжения. Например, UI-контекст может направить продолжение на UI-поток. |
| `ConfigureAwait(false)` | У стандартных `Task` и `ValueTask` отключает попытку продолжить на захваченном контексте планирования. `AsyncLocal<T>` при обычном течении `ExecutionContext` сохраняется. Если операция уже завершена, `GetResult()` обычно выполняется сразу. |

Название `Unsafe` относится к контракту переноса контекста при регистрации. Для `await` стандартный билдер берёт этот перенос на себя. Он обновляет сохранённый контекст при следующих приостановках, поэтому изменения `AsyncLocal<T>` внутри метода могут учитываться в последующих продолжениях. [Разбор `ExecutionContext` и `ConfigureAwait` в .NET Blog](https://devblogs.microsoft.com/dotnet/how-async-await-really-works/)

## 5. Что происходит при выходе и возврате

Различай три события: **выход из `MoveNext()` при приостановке**, **возврат `Task` из обёртки** и **завершение этого `Task` после всей бизнес-операции**.

```mermaid
sequenceDiagram
    participant C as Вызывающий код
    participant M as Машина состояний
    participant R as Задача репозитория
    participant P as Задача оплаты
    C->>M: Start и первый MoveNext
    M->>R: Запуск операции и регистрация box
    M-->>C: Обёртка возвращает Task метода
    R->>M: Продолжение вызывает MoveNext, state 0
    M->>P: GetResult репозитория, запуск оплаты и регистрация того же box
    P->>M: Продолжение вызывает MoveNext, state 1
    M-->>C: SetResult завершает Task метода
```

На схеме оба вызова приостанавливают метод, а первая операция завершается уже после возврата `Task` вызывающему. Возможна гонка, когда задача завершается между проверкой `IsCompleted` и регистрацией. Стандартный awaiter обрабатывает такую ситуацию, поэтому сигнал о завершении не теряется.

Поток после первого `MoveNext()` возвращается в вызывающий код. Если вся цепочка вызовов тоже дошла до ожидания и размоталась, поток пула может взять другую работу. У `await` нет требования к типу исходного потока. При возобновлении продолжение может выполниться прямо на потоке завершения либо быть поставлено в очередь, в зависимости от awaiter, планировщика и настроек задачи, например `RunContinuationsAsynchronously`. В UI продолжение может вернуться в UI-поток. IOCP относится к Windows, а механизм готовности сокета на Linux устроен иначе. Кроме того, готовность сокета — лишь один из шагов: драйвер может ещё дочитывать и разбирать ответ, прежде чем завершить свою задачу.

## 6. `ValueTask<T>` и `IValueTaskSource<T>`

**Суть.** `ValueTask<T>` может вернуть готовый результат без отдельного объекта задачи. Для ожидающей операции он может ссылаться на `Task<T>` или на `IValueTaskSource<T>`. Последний вариант позволяет переиспользовать объект, который хранит состояние операции.

| Что несёт `ValueTask<T>` | Типичный сценарий | Цена |
| --- | --- | --- |
| Готовый `T` | Буфер уже содержит данные | Для представления результата отдельный `Task` не нужен. |
| `Task<T>` | Обёртка над существующей задачей или приостановившийся `async ValueTask<T>` со стандартным билдером | Обёртка сама по себе не создаёт второй объект задачи. Существующий `Task<T>` мог потребовать аллокацию. |
| `IValueTaskSource<T>` и `short token` | Ожидание сокета, канала или другой операции с переиспользуемым источником | При наличии свободного источника можно обойтись без нового объекта завершения на вызов. |

### Контракт источника

| Метод | Что делает |
| --- | --- |
| `GetStatus(token)` | Возвращает `Pending`, `Succeeded`, `Faulted` или `Canceled`. Awaiter проверяет статус через `IsCompleted`. |
| `OnCompleted(continuation, state, token, flags)` | Регистрирует продолжение и обрабатывает возможную гонку с завершением. Флаги передают запрос на учёт контекста планирования (`UseSchedulingContext`) и перенос `ExecutionContext` (`FlowExecutionContext`). |
| `GetResult(token)` | Возвращает итоговый результат, пробрасывает ошибку или отмену. Источник может использовать этот вызов для возврата объекта в пул. |

Библиотечный `ManualResetValueTaskSourceCore<T>` помогает реализовать хранение результата, регистрацию продолжения, гонку завершения и проверку версии. Владелец источника отвечает за выдачу объекта, момент сброса и возврат в пул. [Исходник `ManualResetValueTaskSourceCore<T>`](https://source.dot.net/System.Private.CoreLib/System/Threading/Tasks/Sources/ManualResetValueTaskSourceCore.cs.html)

### Жизненный цикл объекта из пула

```mermaid
stateDiagram-v2
    [*] --> Available
    state "Источник свободен" as Available
    state "Операция активна, выдан source + token" as Pending
    state "Результат, ошибка или отмена опубликованы" as Completed
    state "GetResult потребляет результат" as Consumed
    Available --> Pending: аренда
    Pending --> Completed: завершение операции
    Completed --> Consumed: чтение результата
    Consumed --> Available: сброс и возврат
```

В одном из типичных вариантов сокет отдаёт `ValueTask<int>` с кэшируемым `AwaitableSocketAsyncEventArgs` и текущей версией. Когда чтение завершилось, потребитель вызывает `GetResult()` через awaiter. Источник сохраняет данные, нужные для возврата результата или ошибки, сбрасывает состояние и освобождает свой экземпляр для следующей операции. При повторной выдаче старый и новый `ValueTask<int>` могут ссылаться на один объект, но несут разные версии. Если свободного экземпляра нет, реализация может выделить новый. Один источник обслуживает одну активную операцию за раз. [Исходник `Socket.Tasks.cs`](https://source.dot.net/System.Net.Sockets/System/Net/Sockets/Socket.Tasks.cs.html)

### Что гарантирует `token`

- `short token` — версия операции внутри источника. `ManualResetValueTaskSourceCore<T>.Reset()` меняет версию, а обращение со старым токеном обычно заканчивается `InvalidOperationException`. Точный текст исключения зависит от реализации.
- Версия проверяет соответствие операции. Это конечный счётчик с переполнением. Однократность потребления обеспечивается контрактом API и протоколом владения источником.
- Публичный контракт `ValueTask<T>` предполагает одно потребление. Используй один `await` или один вызов `AsTask()`. Если результат нужен нескольким потребителям, сохрани возвращённый `Task` и ожидай уже его. `AsTask()` может выделить память. Повторное ожидание иногда работает для экземпляров с готовым результатом или внутри которых уже есть `Task`, но общий вызывающий код на это не рассчитывает. [Контракт `ValueTask<TResult>`](https://learn.microsoft.com/en-us/dotnet/api/system.threading.tasks.valuetask-1?view=net-9.0)

```csharp
int bytesRead = await socket.ReceiveAsync(buffer.AsMemory(), SocketFlags.None, cancellationToken);

// Другой вызов, результат которого нужно разделить между потребителями.
Task<int> sharedRead = socket.ReceiveAsync(buffer.AsMemory(), SocketFlags.None, cancellationToken).AsTask();
int first = await sharedRead;
int second = await sharedRead;
```

### Где видна экономия

| Пример | Что переиспользуется и где остаётся стоимость |
| --- | --- |
| `Socket.ReceiveAsync(Memory<byte>, ...)` | Сокет может переиспользовать объект ожидания чтения. Параллельные операции и пустой кэш могут потребовать новые объекты. |
| `ChannelReader<T>.ReadAsync()` и `WaitToReadAsync()` | В реализациях каналов есть быстрые пути для уже доступных данных и переиспользуемые объекты ожидания для некоторых сценариев. Отмена и занятый объект могут привести к аллокации. |
| Kestrel и `System.IO.Pipelines` | Используют `ValueTask` на пути работы с буферами и асинхронным чтением. Профиль памяти всего HTTP-запроса включает обработку протокола и прикладной код. |
| Npgsql | `NpgsqlReadBuffer` использует `ValueTask` для операций с буфером. Анализ аллокаций конкретного запроса зависит от версии драйвера, сетевых чтений и материализации результатов. |

[Реализация ограниченного канала](https://source.dot.net/System.Threading.Channels/System/Threading/Channels/BoundedChannel.cs.html) · [Контракт `PipeReader.ReadAsync`](https://learn.microsoft.com/en-us/dotnet/api/system.io.pipelines.pipereader.readasync?view=net-9.0) · [Исходник `NpgsqlReadBuffer`](https://github.com/npgsql/npgsql/blob/main/src/Npgsql/Internal/NpgsqlReadBuffer.cs)

**Компромиссы.** Пул может устранить аллокацию *объекта завершения нижележащей операции* в установившемся режиме. У вызывающего `async Task` по-прежнему может появиться свой box на первом реальном `await`. Для переиспользования именно машины состояний `async ValueTask` существует отдельный механизм, `PoolingAsyncValueTaskMethodBuilder` и его вариант для `T`. Он подключается явно. При промахе по кэшу создаётся новый объект. `ValueTask<T>` также крупнее ссылки на `Task<T>`, поэтому его выгода зависит от доли синхронных завершений и температуры пути. [Разбор пулинга `ValueTask`](https://devblogs.microsoft.com/dotnet/async-valuetask-pooling-in-net-5/)

## 7. Как ответить на собеседовании

**Когда один и тот же `await` проходит без приостановки?** Когда в момент проверки его `awaiter.IsCompleted` возвращает `true`. `GetResult()` вызывается сразу, включая случаи ошибки и отмены. При `false` метод сохраняет состояние и регистрирует продолжение. Промах кэша сам по себе ничего не говорит о результате этой проверки.

**Почему машина состояний может пережить выход из стека?** На первом незавершённом `await` стандартный билдер сохраняет машину состояний в типизированном поле объекта `AsyncStateMachineBox`. Этот же объект возвращается как `Task` метода. Продолжение возобновляет `MoveNext()` по сохранённому состоянию.

**Почему десять приостановок обычно дают один box?** Ссылка на box записывается в `m_task` до копирования структуры. Поэтому билдер внутри скопированной машины уже содержит ссылку на её box. Каждая следующая приостановка меняет состояние, сохраняет свой awaiter и регистрирует продолжение для того же объекта. Отдельно учитываются аллокации ожидаемых операций и окружающего кода.

**Теряется ли `AsyncLocal<T>` из-за `UnsafeOnCompleted` или `ConfigureAwait(false)`?** При стандартном `await` билдер переносит `ExecutionContext` (контекст выполнения — «рюкзак» логического потока, который CLR переносит через await (Activity/TraceId, Culture, Principal)), в котором течёт `AsyncLocal<T>`. Суффикс `Unsafe` касается регистрации на уровне awaiter, а `ConfigureAwait(false)` касается выбора контекста планирования.

**Как получить асинхронный `ValueTask<T>` без нового `Task`?** Вернуть `ValueTask<T>` с переиспользуемым `IValueTaskSource<T>` и версией операции. Это экономит объект задачи при наличии свободного источника. Результат нужно потребить один раз, после чего реализация может вернуть источник в пул.

## Источники по реализации

- Stephen Toub. [How Async/Await Really Works in C#](https://devblogs.microsoft.com/dotnet/how-async-await-really-works/)
- .NET Runtime. [`AsyncTaskMethodBuilder<TResult>`](https://source.dot.net/System.Private.CoreLib/System/Runtime/CompilerServices/AsyncTaskMethodBuilderT.cs.html)
- Microsoft Learn. [`IValueTaskSource<TResult>`](https://learn.microsoft.com/en-us/dotnet/api/system.threading.tasks.sources.ivaluetasksource-1?view=net-9.0)
- Microsoft Learn. [`ValueTask<TResult>`](https://learn.microsoft.com/en-us/dotnet/api/system.threading.tasks.valuetask-1?view=net-9.0)


## 8. Как это выглядит в БД (пример строк)

Таблица `users` (PostgreSQL — источник для примера `GetUserAsync(int id)` с кэшированием и `ValueTask<User>` из раздела 2.3):

| id | email | full_name | role | branch_code | updated_at |
| --- | --- | --- | --- | --- | --- |
| `1042` | a.ivanov@lease.ru | Иванов Алексей | `DealManager` | MSK-01 | `2026-12-01 09:15Z` |
| `1087` | e.petrova@lease.ru | Петрова Елена | `RiskOfficer` | SPB-02 | `2026-12-02 07:40Z` |

Таблица `orders` (к примеру `ProcessOrderAsync(Guid orderId)` с двумя `await` из раздела 2):

| id | order_no | customer_name | amount | payment_status | updated_at |
| --- | --- | --- | --- | --- | --- |
| `5f8c…11` | ORD-2026-8841 | ООО «ТрансЛогистик» | 125 000 ₽ | `Paid` | `2026-12-02 11:02Z` |
| `5f8c…12` | ORD-2026-8842 | ООО «Вектор» | 84 500 ₽ | `PendingPayment` | `2026-12-02 11:04Z` |

## 9. Код в проекте ProductsFlow

- [`backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Search/SearchSingleFlightCoordinator.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Search/SearchSingleFlightCoordinator.cs) — асинхронная координация общих задач Single-Flight без блокировки потоков ThreadPool.
- [`backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/RedisBffPublicCache.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/RedisBffPublicCache.cs) — горячий кэш-путь, где понимание fast-path (`IsCompleted == true`) и минимизации аллокаций критично под высоким RPS.
- [`backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Http/BffConcurrencyLimiter.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Http/BffConcurrencyLimiter.cs) — асинхронное ограничение параллелизма на базе `ValueTask` / `ConcurrencyLimiter`.
- [`backend/libs/ProductsFlow.Observability/Middleware/RequestContextMiddleware.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Observability/Middleware/RequestContextMiddleware.cs) — перенос корреляционного контекста через `ExecutionContext` / `AsyncLocal` сквозь все `await`-точки запроса.

## 10. Развёрнутый рассказ для интервью (~5 минут)

> **1. Во что компилируется `async`-метод (~1 мин).**
> «В Release-сборке компилятор C# превращает `async`-метод в структуру (`struct`), реализующую `IAsyncStateMachine`. Метод-обёртка инициализирует эту структуру на стеке вместе с `AsyncTaskMethodBuilder` и синхронно вызывает `Start(ref stateMachine)`, который сразу запускает первый `MoveNext()` в текущем потоке. Все локальные переменные, которым нужно пережить `await`, становятся полями этой структуры; остальные остаются обычными локальными переменными внутри `MoveNext()`».
>
> **2. Fast-Path vs Slow-Path по `awaiter.IsCompleted` (~1 мин).**
> «На каждом `await` сгенерированный код получает awaiter и проверяет `IsCompleted`. Если результат уже готов (например, кэш-хит в памяти или данные уже в буфере сокета), выполняется **Fast-Path**: сразу вызывается `GetResult()` и метод идёт дальше синхронно без единого переключения потока и без упаковки автомата в кучу. Если `IsCompleted == false` — запускается **Slow-Path**: метод сохраняет номер состояния `<>1__state` и awaiter, регистрирует продолжение и возвращает вызывающему коду незавершённый `Task`, освобождая поток пула для других HTTP-запросов».
>
> **3. Почему 10 `await` дают только один box (~1 мин).**
> «В современном .NET (начиная с .NET Core и в .NET 9) стандартный билдер при первой реальной приостановке выделяет один типизированный объект `AsyncStateMachineBox<TResult, TStateMachine>`, который *одновременно* является и возвращаемым `Task<T>`, и контейнером для структуры автомата. Хитрость в том, что ссылку на этот box билдер записывает в своё поле `m_task` **до** копирования структуры в поле `box.StateMachine`. Поэтому на 2-м, 3-м и 10-м `await` внутри того же вызова билдер видит, что `m_task` уже указывает на box, просто обновляет поля прямо в куче и переиспользует этот же объект — нового боксинга не происходит».
>
> **4. `AwaitUnsafeOnCompleted`, `ExecutionContext` и `ConfigureAwait(false)` (~1 мин).**
> «Частый подвох на интервью — путать `ExecutionContext` и `SynchronizationContext`. Суффикс `Unsafe` в `AwaitUnsafeOnCompleted` означает лишь то, что awaiter не должен сам дублировать захват `ExecutionContext` — этим эффективно управляет сам билдер внутри `AsyncStateMachineBox`. Поэтому `AsyncLocal<T>` (на котором держится `Activity.Current` OpenTelemetry и наш `RequestContextMiddleware.cs`) **не теряется** ни при `UnsafeOnCompleted`, ни при `ConfigureAwait(false)`. А `ConfigureAwait(false)` касается только планировщика (`SynchronizationContext` / `TaskScheduler`), которого в ASP.NET Core и так нет, но его полезно указывать в общих библиотеках».
>
> **5. `ValueTask<T>` и переиспользуемый `IValueTaskSource<T>` (~1 мин).**
> «Когда на горячих путях (Kestrel, `System.IO.Pipelines`, `Socket.ReceiveAsync`, `Channels`, `Npgsql` или кэширующие репозитории) критична даже одна аллокация `Task` на вызов, используют `ValueTask<T>`. Он умеет нести либо готовое значение `T` без кучи, либо ссылку на переиспользуемый `IValueTaskSource<T>` (поверх `ManualResetValueTaskSourceCore<T>`) вместе с версией `short token`. После однократного `await` источник сбрасывается и возвращается в пул. Главное правило контракта: `ValueTask` можно потребить строго **один раз** — если результат нужен нескольким потребителям или для `Task.WhenAll`, сначала конвертируем через `.AsTask()`».

## 11. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `ValueTask<T>` | «Что конкретно сломается, если сделать `await` по одному и тому же `ValueTask` дважды?» | Если внутри пулируемый `IValueTaskSource`, после первого `GetResult()` источник уже сброшен и выдан другому запросу → `InvalidOperationException` по `token` или тихое чтение чужих данных. |
| `SynchronizationContext` | «Почему в ASP.NET Core нет `SynchronizationContext`, а в WPF/WinForms есть, и откуда там deadlock при `.Result`?» | UI-поток один и обязан обновлять контролы; синхронное `.Result` блокирует UI-поток, а продолжение `await` ждёт освобождения того же UI-потока → взаимная блокировка. Подробнее → `dotnet-concurrency-starvation-lock-valuetask.md`. |
| `async void` | «Почему `async void` опасен в бэкенде?» | У него нет `Task`, вызывающий код не может дождаться завершения, а необработанное исключение вылетает напрямую в `ThreadPool` / `SynchronizationContext` и роняет весь процесс. Допустим только для UI event handlers. |
| `AsyncLocal<T>` | «Если изменить `AsyncLocal<T>` внутри дочернего `async`-метода, увидит ли родитель новое значение?» | Нет! `ExecutionContext` использует модель copy-on-write: изменения текут вниз по дереву вызовов, но не возвращаются вверх к родителю (если не мутировать общий ссылочный контейнер внутри). |
| `PoolingAsyncValueTaskMethodBuilder` | «Можно ли избавиться даже от аллокации самого `AsyncStateMachineBox` при асинхронном ожидании?» | Да, через атрибут `[AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]`, но это имеет смысл только после замеров в `BenchmarkDotNet` на сверхгорячих путях. |
