# Как работает `async`/`await` в .NET 9

Шпаргалка для собеседования Senior .NET. Основной сценарий включает C# в конфигурации Release, стандартный `AsyncTaskMethodBuilder` и обычные `await` над `Task` или `ValueTask` (задача-структура: приставка Value предупреждает, что это struct, который нельзя ожидать дважды, и он экономит аллокацию на быстром синхронном пути). Имена внутренних полей и оптимизации относятся к текущей реализации рантайма .NET 9.

## 1. Стек, куча и машина состояний

При незавершённом `await` метод обязан сохранить точку продолжения, awaiter и значения, которые понадобятся после возобновления. К моменту возврата управления стековый фрейм первого вызова `MoveNext()` уже исчезает.

В конфигурации Release компилятор C# обычно генерирует `struct`, реализующую `IAsyncStateMachine`. Метод-обёртка создаёт эту структуру как локальную переменную, инициализирует билдер и вызывает `Start(ref stateMachine)`. Первый `MoveNext()` запускается синхронно в вызывающем потоке. Компилятор переносит в поля структуры только те параметры и локальные переменные, которые переживают приостановку. Остальные переменные остаются локальными внутри `MoveNext()`.

Ключевое слово `struct` задаёт семантику значения. JIT-компилятор может разместить локальную структуру на стеке, держать её поля в регистрах или перенести их в кучу внутри родительского объекта. При выходе из метода рантайм освобождает фрейм логически, без обязательного обнуления памяти. В конфигурации Debug компилятор обычно генерирует машину состояний как класс (`class`), чтобы упростить отладку.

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
    // orderId попадёт в поле машины состояний, так как нужен на первом входе в MoveNext().
    var order = await _repo.GetAsync(orderId);

    // order появляется после первого await и сразу передаётся во второй await.
    // Компилятор не хранит order в поле структуры, пока переменная не нужна после оплаты.
    await _paymentClient.PayAsync(order);
}
```

Машина состояний сохраняет `orderId` в поле, чтобы вызвать `_repo.GetAsync`. Переменная `order` появляется после первого `await` и сразу передаётся в `_paymentClient.PayAsync` до второй приостановки. В этом примере компилятор не сохраняет `order` между вызовами `MoveNext()`. Если использовать `order` после оплаты, компилятор поднимет переменную в поле структуры.

| Момент | Что выполняет машина состояний |
| --- | --- |
| Первый вход, `state = -1` | Вызывает `GetAsync(orderId)`, получает awaiter и проверяет `IsCompleted`. |
| `IsCompleted == true` | Вызывает `GetResult()` сразу. Операция к этому моменту может быть успешной, отменённой или завершённой с ошибкой. |
| Первый `await` приостанавливает метод | Сохраняет awaiter и `state = 0`, вызывает `AwaitUnsafeOnCompleted(ref awaiter, ref this)` и выходит из `MoveNext()`. Метод-обёртка возвращает вызывающему свой `Task`. |
| Возобновление с `state = 0` | Восстанавливает сохранённый awaiter, очищает его поле, сбрасывает `state` в `-1` и вызывает `GetResult()`. После этого метод получает `order` и запускает `PayAsync(order)`. |
| Второй `await` приостанавливает метод | Сохраняет awaiter оплаты и `state = 1`. Позднее продолжение вызывает `MoveNext()` того же box. |
| Успех, `state = -2` | Билдер вызывает `builder.SetResult()` и завершает `Task` метода. Зарегистрированные продолжения вызывающего кода становятся готовы к запуску. |
| Необработанное исключение, `state = -2` | Сгенерированный блок `catch` передаёт исключение в `builder.SetException(ex)`. Для `OperationCanceledException` стандартный билдер переводит задачу в `Canceled`, а для остальных исключений в `Faulted`. |

Значения `0` и `1` соответствуют точкам возобновления в этом примере. При возобновлении машина использует сохранённый awaiter и пропускает повторный вызов уже запущенной операции. Исключение ожидаемой задачи вылетает именно внутри `GetResult()`, а успешный `GetResult()` на первом шаге возвращает `order`.

### 2.1. Как `IsCompleted` выбирает путь

Компилятор заранее генерирует обе ветки в `MoveNext()`. Выбор конкретной ветки зависит от **значения `awaiter.IsCompleted` в момент проверки**. Один и тот же `await` в разных вызовах метода способен пойти по разным путям. Например, асинхронная операция могла начаться раньше и завершиться точно к моменту проверки.

```csharp
// Псевдокод первого входа в MoveNext() для стандартного TaskAwaiter<T>.
var awaiter = operation.GetAwaiter();

if (awaiter.IsCompleted)
{
    // Fast-Path: операция уже завершилась (успехом, ошибкой или отменой).
    // Выполняем GetResult() синхронно без выделения box и переключения потока.
    result = awaiter.GetResult();
}
else
{
    // Slow-Path: запоминаем индекс точки возобновления и сам awaiter.
    _state = 0;
    _savedAwaiter = awaiter;

    // Билдер при первой приостановке выделяет AsyncStateMachineBox,
    // копирует туда структуру и подписывает box на завершение операции.
    _builder.AwaitUnsafeOnCompleted(ref awaiter, ref this);

    // Возвращаем управление в метод-обёртку; GetResult() вызовется после возобновления.
    return;
}
```

- Fast-Path (`true`). Машина вызывает `GetResult()` сразу в текущем потоке. У `Task` это свойство истинно в любом конечном состоянии: `RanToCompletion`, `Faulted` или `Canceled`. Успешная задача отдаёт результат, а ошибка или отмена выбрасывают исключение. Эта ветка не выделяет box. Если метод уже приостанавливался раньше, текущий `MoveNext()` выполняется внутри уже созданного box.
- Slow-Path (`false`). Машина сохраняет точку возобновления и awaiter, регистрирует продолжение и возвращает управление вызывающему коду. Стандартный билдер выделяет box при первой приостановке и переиспользует его на всех следующих. Если операция завершается между проверкой `IsCompleted` и регистрацией продолжения, стандартный awaiter корректно обрабатывает эту гонку.

[Разбор сгенерированного кода в .NET Blog](https://devblogs.microsoft.com/dotnet/how-async-await-really-works/) · [Контракт `TaskAwaiter.IsCompleted`](https://learn.microsoft.com/en-us/dotnet/api/system.runtime.compilerservices.taskawaiter.iscompleted?view=net-9.0)

### 2.2. Что влияет на путь в реальном коде

| Сценарий | Когда возможен Fast-Path | Когда возможен Slow-Path |
| --- | --- | --- |
| Кэш или готовая задача | `ValueTask.FromResult(value)`, `Task.FromResult(value)` или `Task.CompletedTask` уже завершены. | После промаха кэша код дошёл до операции, чей awaiter ещё не завершён. |
| Сеть, БД, HTTP, gRPC или брокер | Библиотека отдаёт результат из внутреннего буфера или завершает операцию до проверки. Для `PipeReader.ReadAsync()` данные могут уже лежать в пайпе. | Библиотека ждёт сетевые пакеты, свободное соединение из пула или завершение разбора ответа. Наличие байтов в буфере ОС само по себе не делает `ReadAsync()` готовым. |
| Таймер | `Task.Delay(0)` возвращает готовую задачу при неотменённом токене. Ранее запущенная задержка тоже может уже истечь. | В момент проверки таймер ещё тикает. |
| `SemaphoreSlim.WaitAsync()` | Свободный слот доступен и захватывается сразу. | Все слоты заняты, и задача встала в очередь ожидания. |
| `ChannelReader<T>.ReadAsync()` | Элемент уже лежит в канале или канал закрыт и сразу сообщает об этом. | Канал открыт, а читатель ждёт новый элемент. |
| Guard clause до первого `await` | Ранний `return` завершает метод синхронно. Проверка `IsCompleted` в этой ветке вообще не выполняется. | Валидация прошла, и путь определит первый `await`, до которого дойдёт выполнение. |

### 2.3. Пример: репозиторий с кэшированием

```csharp
public async ValueTask<User> GetUserAsync(int id)
{
    // Быстрый синхронный путь: при попадании в кэш ValueTask<User> вернёт ссылку User напрямую,
    // не выделяя в куче объект Task<User> и не создавая AsyncStateMachineBox.
    if (_cache.TryGetValue<User>(id, out var cached) && cached is not null)
    {
        return cached;
    }

    // При промахе кэша идём в БД. Если awaiter не завершён, стандартный билдер
    // создаст box (Task<User>) и обернёт его в возвращаемый ValueTask<User>.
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
| Попадание в кэш, возвращается ненулевой `User` | Для обычного ссылочного типа `User` билдер выделяет завершённый `Task<User>`. | `User` хранится прямо внутри структуры `ValueTask<User>`. Отдельный объект задачи не выделяется. |
| Промах, запрос уже успешно завершён при проверке | Метод завершается синхронно и выделяет завершённый `Task<User>`. | Метод завершается синхронно и возвращает результат прямо внутри `ValueTask<User>`. |
| Промах, запрос ещё выполняется | Первая приостановка выделяет box, который служит возвращаемым `Task<User>`. | Стандартный билдер выделяет box, а `ValueTask<User>` оборачивает этот `Task<User>`. |

При 98% попаданий в кэш `ValueTask<User>` убирает аллокацию объекта задачи минимум на всех успешных попаданиях. В оставшихся 2% случаев доля реальных приостановок зависит от готовности запроса к моменту проверки. Общие аллокации метода зависят также от самого кэша, драйвера БД и внутренних операций. [Поведение стандартного билдера `ValueTask<T>`](https://devblogs.microsoft.com/dotnet/async-valuetask-pooling-in-net-5/)

## 3. Почему на нескольких `await` используется один box

Для одного вызова `async Task` первый незавершённый `await` обычно выделяет ровно один `AsyncStateMachineBox<TStateMachine>`. Этот объект одновременно служит возвращаемым `Task` и хранит структуру машины состояний в типизированном поле `StateMachine`. Современный рантайм копирует структуру в поле объекта, минуя классический CLR boxing (который возникает, например, при приведении структуры к интерфейсу `IAsyncStateMachine`).

Билдер хранит ссылку на этот объект в поле `m_task`. На первой приостановке порядок операций решает всё:

1. Билдер выделяет `AsyncStateMachineBox<TStateMachine>` в куче.
2. Записывает ссылку на box в поле `m_task` внутри **исходной** локальной структуры.
3. Копирует структуру целиком в `box.StateMachine`. Вместе со структурой копируется и поле билдера со ссылкой на box.
4. На следующем незавершённом `await` билдер внутри `box.StateMachine` находит тот же box через `m_task`. Метод `MoveNext()` обновляет состояние и awaiter прямо внутри `box.StateMachine`.

```mermaid
flowchart LR
    local["Исходная структура"] -->|"1. Запись builder.m_task"| box["Box, он же Task"]
    local -->|"2. Копирование структуры"| stored["Поле box.StateMachine"]
    box -->|"Содержит"| stored
    stored -->|"3. Скопированный builder.m_task"| box
```

Для стандартного `TaskAwaiter` рантайм регистрирует сам box как продолжение. Для пользовательского awaiter билдер передаёт делегат `MoveNextAction`, который кэшируется внутри box. В обоих вариантах последующее завершение операции возобновляет ту же машину состояний. При этом каждый отдельный вызов `ProcessOrderAsync` живёт своим циклом, а вложенные `async`-методы при приостановке создают собственные box.

Учитывайте конкретный источник аллокаций. Если все `await` прошли синхронно, box вообще не создаётся. При синхронном успехе `async Task` возвращает готовый кэшированный `Task`, а `async Task<T>` может выделить объект задачи, если результата нет в кэше примитивов рантайма. Исключения, вложенные операции и кастомная регистрация продолжений тоже выделяют память. Десять приостановок в одном вызове обычно дают **один box этой машины**, а итоговый расход памяти зависит от всего графа вызовов.

В старом .NET Framework рантайм мог упаковывать структуру через `IAsyncStateMachine`, выделяя `Task`, делегат и обёртку `MoveNext` отдельными объектами. Переработка в .NET Core 2.1 объединила `Task` и хранилище состояния в одном классе. Более поздние оптимизации позволили стандартным awaiter принимать сам box как продолжение без делегата. [История реализации в .NET Blog](https://devblogs.microsoft.com/dotnet/performance-improvements-in-net-core-3-0/)

## 4. Почему `AwaitUnsafeOnCompleted` называется именно так

| Понятие | Роль |
| --- | --- |
| `INotifyCompletion.OnCompleted` | Стандартный контракт регистрации продолжения. Например, `TaskAwaiter.OnCompleted` самостоятельно запрашивает перенос `ExecutionContext`. |
| `ICriticalNotifyCompletion.UnsafeOnCompleted` | Контракт регистрации без автоматического переноса `ExecutionContext` со стороны awaiter. Компилятор выбирает `builder.AwaitUnsafeOnCompleted`, когда awaiter реализует `ICriticalNotifyCompletion`, и `builder.AwaitOnCompleted`, когда реализован только `INotifyCompletion`. |
| `ExecutionContext` | Логический контекст выполнения, содержащий значения `AsyncLocal<T>` и текущую культуру. Стандартный билдер сам захватывает его при приостановке и восстанавливает перед следующим `MoveNext()`. |
| `SynchronizationContext` / `TaskScheduler` | Механизмы выбора потока или планировщика для продолжения. Например, UI-контекст возвращает продолжение на UI-поток. |
| `ConfigureAwait(false)` | Для стандартных `Task` и `ValueTask` отключает возврат на захваченный контекст планирования. Значения `AsyncLocal<T>` при обычном течении `ExecutionContext` сохраняются. Если операция уже завершена, `GetResult()` выполняется сразу. |

Слово `Unsafe` относится только к контракту переноса `ExecutionContext` на стороне awaiter. При обычном `await` стандартный билдер сам отвечает за перенос контекста, чтобы избежать двойного захвата. На следующих приостановках билдер обновляет сохранённый контекст, поэтому изменения `AsyncLocal<T>` внутри метода видны во всех последующих продолжениях. [Разбор `ExecutionContext` и `ConfigureAwait` в .NET Blog](https://devblogs.microsoft.com/dotnet/how-async-await-really-works/)

## 5. Что происходит при выходе и возврате

Различайте три разных события: **выход из `MoveNext()` при приостановке**, **возврат `Task` из метода-обёртки** и **завершение этого `Task` после всей бизнес-операции**.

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

На схеме оба вызова приостанавливают метод, а первая операция завершается уже после того, как обёртка вернула `Task` вызывающему коду. Между проверкой `IsCompleted` и регистрацией продолжения возможна гонка, но стандартный awaiter отслеживает её и не теряет сигнал о завершении.

После первого `MoveNext()` поток возвращается в вызывающий код. Когда вся цепочка вызовов доходит до ожидания и разматывает стек, поток ThreadPool освобождается и берёт другую задачу. Сам оператор `await` не требует конкретного типа исходного потока. При возобновлении продолжение запускается либо синхронно на потоке завершения, либо ставится в очередь планировщика. Выбор зависит от реализации awaiter, текущего планировщика и флагов задачи вроде `RunContinuationsAsynchronously`. В UI-приложениях продолжение может вернуться на UI-поток. Механизм IOCP относится к Windows, тогда как в Linux рантайм опирается на `epoll` и отдельный транспорт сокетов. Кроме того, готовность сокета означает лишь первый этап: сетевой драйвер может ещё дочитывать и разбирать ответ до завершения своей задачи.

## 6. `ValueTask<T>` и `IValueTaskSource<T>`

Структура `ValueTask<T>` позволяет вернуть готовый результат без выделения объекта задачи в куче. Для незавершённой операции она хранит ссылку либо на `Task<T>`, либо на `IValueTaskSource<T>`. Второй вариант позволяет переиспользовать один и тот же объект состояния между разными вызовами.

| Что несёт `ValueTask<T>` | Типичный сценарий | Цена |
| --- | --- | --- |
| Готовый `T` | Буфер уже содержит данные | Отдельный объект `Task` для результата не выделяется. |
| `Task<T>` | Обёртка над готовой задачей или приостановившийся `async ValueTask<T>` со стандартным билдером | Сама обёртка не создаёт второй объект задачи, но внутренний `Task<T>` мог потребовать аллокацию. |
| `IValueTaskSource<T>` и `short token` | Ожидание сокета, канала или другой операции с пулируемым источником | При наличии свободного источника рантайм обходится без новой аллокации на вызов. |

### Контракт источника

| Метод | Что делает |
| --- | --- |
| `GetStatus(token)` | Возвращает `Pending`, `Succeeded`, `Faulted` или `Canceled`. Awaiter опрашивает статус через `IsCompleted`. |
| `OnCompleted(continuation, state, token, flags)` | Регистрирует продолжение и обрабатывает гонку с завершением. Флаги передают запрос на учёт планировщика (`UseSchedulingContext`) и перенос `ExecutionContext` (`FlowExecutionContext`). |
| `GetResult(token)` | Отдаёт итоговый результат или выбрасывает исключение ошибки и отмены. Реализация может вернуть источник в пул прямо внутри этого вызова. |

Стандартная структура `ManualResetValueTaskSourceCore<T>` берёт на себя хранение результата, регистрацию продолжения, обработку гонки завершения и проверку версии токена. Владелец источника управляет его выдачей, моментом сброса и возвратом в пул. [Исходник `ManualResetValueTaskSourceCore<T>`](https://source.dot.net/System.Private.CoreLib/System/Threading/Tasks/Sources/ManualResetValueTaskSourceCore.cs.html)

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

В типичном сценарии сокет возвращает `ValueTask<int>`, ссылаясь на кэшируемый `AwaitableSocketAsyncEventArgs` и текущую версию токена. После завершения чтения потребитель вызывает `GetResult()` через awaiter. Источник извлекает результат или ошибку, сбрасывает внутреннее состояние и освобождает объект для следующего вызова. При повторной выдаче старый и новый `ValueTask<int>` указывают на один экземпляр объекта, но различаются версией токена. Если свободного источника нет, реализация выделяет новый экземпляр. Один источник обслуживает строго одну активную операцию за раз. [Исходник `Socket.Tasks.cs`](https://source.dot.net/System.Net.Sockets/System/Net/Sockets/Socket.Tasks.cs.html)

### Что гарантирует `token`

- Поле `short token` хранит версию операции внутри источника. Вызов `ManualResetValueTaskSourceCore<T>.Reset()` увеличивает эту версию, поэтому обращение со старым токеном обычно выбрасывает `InvalidOperationException` (текст зависит от реализации).
- Версия проверяет соответствие операции и представляет собой конечный счётчик с переполнением. Однократность потребления гарантируется соблюдением контракта API и протоколом владения источником.
- Публичный контракт `ValueTask<T>` разрешает потребить экземпляр только один раз. Выполняйте ровно один `await` или один вызов `AsTask()`. Если результат нужен нескольким потребителям, сохраните возвращённый `Task` и ожидайте уже его (при этом `AsTask()` может выделить объект в куче). Повторное ожидание иногда срабатывает для экземпляров с готовым значением или внутренним `Task`, но корректный вызывающий код на это не полагается. [Контракт `ValueTask<TResult>`](https://learn.microsoft.com/en-us/dotnet/api/system.threading.tasks.valuetask-1?view=net-9.0)

> **Главная ошибка:** вызывать `await` по одному и тому же `ValueTask<T>` дважды, передавать его в `Task.WhenAll` напрямую или обращаться к `.Result` до завершения операции. Если внутри лежит пулируемый `IValueTaskSource<T>`, после первого `GetResult()` рантайм уже сбросил объект и выдал его другому запросу. В результате код получит `InvalidOperationException` по несовпадению `token` либо молча прочитает чужие данные. Правило простое: потребляйте `ValueTask` один раз, а для повторного чтения или параллельного ожидания один раз переведите его в `Task` через `.AsTask()`.

```csharp
// Корректное однократное потребление ValueTask<int> с переиспользуемым IValueTaskSource.
int bytesRead = await socket.ReceiveAsync(buffer.AsMemory(), SocketFlags.None, cancellationToken);

// Если результат нужен нескольким потребителям, один раз конвертируем ValueTask в Task.
// После вызова AsTask() исходный ValueTask больше не используем.
Task<int> sharedRead = socket.ReceiveAsync(buffer.AsMemory(), SocketFlags.None, cancellationToken).AsTask();
int first = await sharedRead;
int second = await sharedRead;
```

### Где видна экономия

| Пример | Что переиспользуется и где остаётся стоимость |
| --- | --- |
| `Socket.ReceiveAsync(Memory<byte>, ...)` | Сокет переиспользует объект ожидания чтения. Параллельные чтения и пустой кэш требуют выделения новых объектов. |
| `ChannelReader<T>.ReadAsync()` и `WaitToReadAsync()` | Каналы используют быстрый путь для готовых данных и пулируемые объекты ожидания в типовых сценариях. Отмена или занятый объект способны вызвать аллокацию. |
| Kestrel и `System.IO.Pipelines` | Фреймворк применяет `ValueTask` при чтении из буферов и пайпов. Общий профиль памяти HTTP-запроса дополнительно включает разбор протокола и прикладную логику. |
| Npgsql | Внутренний `NpgsqlReadBuffer` использует `ValueTask` для буферных операций. Итоговые аллокации запроса зависят от версии драйвера, сетевых чтений и материализации строк. |

[Реализация ограниченного канала](https://source.dot.net/System.Threading.Channels/System/Threading/Channels/BoundedChannel.cs.html) · [Контракт `PipeReader.ReadAsync`](https://learn.microsoft.com/en-us/dotnet/api/system.io.pipelines.pipereader.readasync?view=net-9.0) · [Исходник `NpgsqlReadBuffer`](https://github.com/npgsql/npgsql/blob/main/src/Npgsql/Internal/NpgsqlReadBuffer.cs)

Пул источников убирает аллокацию *объекта завершения нижележащей операции* в установившемся режиме. Вызывающий метод `async Task` при этом всё равно создаст собственный box на первом реальном `await`. Чтобы переиспользовать и саму машину состояний `async ValueTask`, подключайте явный билдер `PoolingAsyncValueTaskMethodBuilder` (и его обобщённую версию для `T`). При промахе по кэшу пул всё равно создаёт новый объект. Кроме того, структура `ValueTask<T>` крупнее одной ссылки на `Task<T>`, поэтому выигрыш зависит от доли синхронных завершений и частоты вызовов пути. [Разбор пулинга `ValueTask`](https://devblogs.microsoft.com/dotnet/async-valuetask-pooling-in-net-5/)

## 7. Как ответить на собеседовании

**Когда один и тот же `await` проходит без приостановки?** Когда в момент проверки свойство `awaiter.IsCompleted` возвращает `true`. Машина вызывает `GetResult()` сразу, включая случаи ошибки и отмены. При значении `false` метод сохраняет состояние и регистрирует продолжение. Сам промах кэша ещё не предрешает исход этой проверки.

**Почему машина состояний может пережить выход из стека?** На первом незавершённом `await` стандартный билдер копирует структуру машины состояний в типизированное поле объекта `AsyncStateMachineBox`. Этот же объект возвращается вызывающему как `Task` метода. Позднее продолжение возобновляет `MoveNext()` по сохранённому состоянию.

**Почему десять приостановок обычно дают один box?** Билдер записывает ссылку на box в своё поле `m_task` до копирования структуры в кучу. Поэтому копия билдера внутри `box.StateMachine` уже ссылается на тот же box. Каждая следующая приостановка обновляет поля состояния и awaiter внутри этого объекта и регистрирует продолжение заново. Аллокации ожидаемых операций и прикладного кода считаются отдельно.

**Теряется ли `AsyncLocal<T>` из-за `UnsafeOnCompleted` или `ConfigureAwait(false)`?** Нет. При стандартном `await` билдер сам переносит `ExecutionContext` (контекст выполнения: «рюкзак» логического потока, который CLR переносит через await, включая Activity/TraceId, Culture и Principal), а значения `AsyncLocal<T>` текут именно в нём. Суффикс `Unsafe` касается только регистрации на уровне awaiter, а `ConfigureAwait(false)` влияет лишь на выбор контекста планирования.

**Как получить асинхронный `ValueTask<T>` без нового `Task`?** Вернуть `ValueTask<T>`, собранный поверх переиспользуемого `IValueTaskSource<T>` и версии операции `short token`. При наличии свободного источника рантайм обходится без аллокации объекта задачи. Потребитель считывает результат ровно один раз, после чего владелец сбрасывает и возвращает источник в пул.

## Источники по реализации

- Stephen Toub. [How Async/Await Really Works in C#](https://devblogs.microsoft.com/dotnet/how-async-await-really-works/)
- .NET Runtime. [`AsyncTaskMethodBuilder<TResult>`](https://source.dot.net/System.Private.CoreLib/System/Runtime/CompilerServices/AsyncTaskMethodBuilderT.cs.html)
- Microsoft Learn. [`IValueTaskSource<TResult>`](https://learn.microsoft.com/en-us/dotnet/api/system.threading.tasks.sources.ivaluetasksource-1?view=net-9.0)
- Microsoft Learn. [`ValueTask<TResult>`](https://learn.microsoft.com/en-us/dotnet/api/system.threading.tasks.valuetask-1?view=net-9.0)

## 8. Как это выглядит в БД (пример строк)

Таблица `users` (PostgreSQL: источник для примера `GetUserAsync(int id)` с кэшированием и `ValueTask<User>` из раздела 2.3):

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

- [`backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Search/SearchSingleFlightCoordinator.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Search/SearchSingleFlightCoordinator.cs): асинхронная координация общих задач Single-Flight без блокировки потоков ThreadPool.
- [`backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/RedisBffPublicCache.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/RedisBffPublicCache.cs): горячий кэш-путь, где понимание fast-path (`IsCompleted == true`) и минимизация аллокаций критичны под высоким RPS.
- [`backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Http/BffConcurrencyLimiter.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Http/BffConcurrencyLimiter.cs): асинхронное ограничение параллелизма на базе `ValueTask` и `ConcurrencyLimiter`.
- [`backend/libs/ProductsFlow.Observability/Middleware/RequestContextMiddleware.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Observability/Middleware/RequestContextMiddleware.cs): перенос корреляционного контекста через `ExecutionContext` и `AsyncLocal` сквозь все `await`-точки запроса.

## 10. Развёрнутый рассказ для интервью (~5 минут)

> **1. Во что компилируется `async`-метод (~1 мин).**
> «В Release-сборке компилятор C# превращает `async`-метод в структуру (`struct`), реализующую `IAsyncStateMachine`. Метод-обёртка инициализирует эту структуру на стеке вместе с `AsyncTaskMethodBuilder` и синхронно вызывает `Start(ref stateMachine)`, который сразу запускает первый `MoveNext()` в текущем потоке. Все локальные переменные, которым нужно пережить `await`, становятся полями этой структуры. Остальные остаются обычными локальными переменными внутри `MoveNext()`».
>
> **2. Fast-Path vs Slow-Path по `awaiter.IsCompleted` (~1 мин).**
> «На каждом `await` сгенерированный код получает awaiter и проверяет `IsCompleted`. Если результат уже готов (например, кэш-хит в памяти или данные уже в буфере сокета), выполняется **Fast-Path**: машина сразу вызывает `GetResult()`, и метод идёт дальше синхронно без переключения потока и без упаковки автомата в кучу. Если `IsCompleted == false`, запускается **Slow-Path**: метод сохраняет номер состояния `<>1__state` и awaiter, регистрирует продолжение и возвращает вызывающему коду незавершённый `Task`, освобождая поток пула для других HTTP-запросов».
>
> **3. Почему 10 `await` дают только один box (~1 мин).**
> «В современном .NET (начиная с .NET Core и в .NET 9) стандартный билдер при первой реальной приостановке выделяет один типизированный объект `AsyncStateMachineBox<TResult, TStateMachine>`, который *одновременно* служит возвращаемым `Task<T>` и контейнером для структуры автомата. Билдер записывает ссылку на этот box в своё поле `m_task` **до** копирования структуры в `box.StateMachine`. Поэтому на 2-м, 3-м и 10-м `await` внутри того же вызова билдер видит, что `m_task` уже указывает на box, обновляет поля прямо в куче и переиспользует этот же объект без нового боксинга».
>
> **4. `AwaitUnsafeOnCompleted`, `ExecutionContext` и `ConfigureAwait(false)` (~1 мин).**
> «На интервью часто путают `ExecutionContext` и `SynchronizationContext`. Суффикс `Unsafe` в `AwaitUnsafeOnCompleted` означает лишь то, что awaiter не дублирует захват `ExecutionContext`, потому что этим управляет сам билдер внутри `AsyncStateMachineBox`. Поэтому `AsyncLocal<T>` (на котором держится `Activity.Current` OpenTelemetry и наш `RequestContextMiddleware.cs`) **не теряется** ни при `UnsafeOnCompleted`, ни при `ConfigureAwait(false)`. А `ConfigureAwait(false)` касается только планировщика (`SynchronizationContext` или `TaskScheduler`), которого в ASP.NET Core нет, но его полезно указывать в общих библиотеках».
>
> **5. `ValueTask<T>` и переиспользуемый `IValueTaskSource<T>` (~1 мин).**
> «Когда на горячих путях (Kestrel, `System.IO.Pipelines`, `Socket.ReceiveAsync`, `Channels`, `Npgsql` или кэширующие репозитории) критична даже одна аллокация `Task` на вызов, применяют `ValueTask<T>`. Он несёт либо готовое значение `T` без кучи, либо ссылку на переиспользуемый `IValueTaskSource<T>` (поверх `ManualResetValueTaskSourceCore<T>`) вместе с версией `short token`. После однократного `await` источник сбрасывается и возвращается в пул. Главное правило контракта: `ValueTask` можно потребить строго **один раз**. Если результат нужен нескольким потребителям или для `Task.WhenAll`, сначала конвертируем его через `.AsTask()`».

## 11. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `ValueTask<T>` | «Что конкретно сломается, если сделать `await` по одному и тому же `ValueTask` дважды?» | Если внутри пулируемый `IValueTaskSource`, после первого `GetResult()` рантайм уже сбросил источник и выдал его другому запросу. Повторный `await` выбросит `InvalidOperationException` по несовпадению `token` или молча прочитает чужие данные. |
| `SynchronizationContext` | «Почему в ASP.NET Core нет `SynchronizationContext`, а в WPF/WinForms есть, и откуда там deadlock при `.Result`?» | В UI-приложениях один UI-поток обязан обновлять контролы. Синхронный `.Result` блокирует этот поток, а продолжение `await` ждёт его освобождения, что приводит к взаимной блокировке. Подробнее в `dotnet-concurrency-starvation-lock-valuetask.md`. |
| `async void` | «Почему `async void` опасен в бэкенде?» | У такого метода нет `Task`, вызывающий код не может дождаться завершения, а необработанное исключение вылетает напрямую в `ThreadPool` или `SynchronizationContext` и роняет весь процесс. Допустим только для обработчиков UI-событий. |
| `AsyncLocal<T>` | «Если изменить `AsyncLocal<T>` внутри дочернего `async`-метода, увидит ли родитель новое значение?» | Нет. `ExecutionContext` работает по модели copy-on-write: изменения текут вниз по дереву вызовов, но не возвращаются вверх к родителю (если не мутировать общий ссылочный контейнер внутри). |
| `PoolingAsyncValueTaskMethodBuilder` | «Можно ли избавиться даже от аллокации самого `AsyncStateMachineBox` при асинхронном ожидании?» | Да, через атрибут `[AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]`, но это оправдано только после замеров в `BenchmarkDotNet` на сверхгорячих путях. |
