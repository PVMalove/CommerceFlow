# Делегаты, `event`, замыкания, `yield return`, NRT и Pattern Matching в C#

Конспект уровня **Junior и Middle** по идиоматическому C#. Внутри разобраны устройство делегатов (`Action`, `Func`, `Predicate`), отличие `event` от публичного поля-делегата, компиляция замыканий и `yield return` в классы и конечные автоматы, работа Nullable Reference Types и современный Pattern Matching в C# 12-14.

## 1. Делегаты (`Action`, `Func`) и `event`

- Делегат хранит типобезопасную ссылку на один или несколько методов. Он наследует `MulticastDelegate` и держит поля `Target` (ссылку на экземпляр объекта) и `MethodPtr` (указатель на метод).
- Стандартные обобщённые делегаты покрывают большинство задач: `Action<T>` возвращает `void`, `Func<T, TResult>` возвращает значение, а `Predicate<T>` работает как частный случай `Func<T, bool>`.
- Модификатор `event` инкапсулирует делегат так же, как свойство инкапсулирует поле. В отличие от открытого поля `public Action OnChanged`, внешний код может только подписаться на `event` (`+=`) и отписаться (`-=`), но не способен затереть список подписчиков через `= null` или вызвать событие напрямую.
- В многопоточном коде событие вызывают через `OnChanged?.Invoke(args)`. Компилятор копирует ссылку на делегат в локальную переменную и защищает вызов от `NullReferenceException`, если последний подписчик отписался в момент проверки.

> **Главная ошибка:** подписывать короткоживущие объекты на `event` долгоживущего синглтона без отписки (`-=`) в `Dispose()`. Издатель удерживает сильную ссылку на каждого подписчика, поэтому GC не сможет собрать его, и объекты будут накапливаться в `Gen2` до исчерпания памяти. Всегда снимайте подписку при освобождении ресурса.

## 2. Замыкания (Closures) и ловушка переменной цикла

```csharp
// Ловушка: все лямбды захватывают ОДНУ И ТУ ЖЕ переменную i в сгенерированном DisplayClass.
// После завершения цикла i равна 3, поэтому все делегаты выведут 3, 3, 3.
var actions = new List<Action>();
for (int i = 0; i < 3; i++)
{
    actions.Add(() => Console.WriteLine(i));
}

// Исправление: локальная копия создаётся заново на каждой итерации,
// поэтому каждая лямбда получает своё поле. Выведет: 0, 1, 2.
// В цикле foreach начиная с C# 5 компилятор делает такую копию сам.
for (int i = 0; i < 3; i++)
{
    int copy = i;
    actions.Add(() => Console.WriteLine(copy));
}

// Модификатор static запрещает любой захват контекста (this и локальных переменных).
// Компилятор кэширует делегат в статическом поле, исключая аллокации в Gen0.
Func<Order, bool> isPositive = static order => order.TotalAmount > 0m;
```

- Когда лямбда обращается к локальной переменной внешнего метода, переменная больше не может жить на стеке, так как делегат способен пережить метод. Компилятор генерирует скрытый класс `<>c__DisplayClass` в куче, переносит захваченные переменные в его поля и привязывает лямбду к экземпляру этого класса.
- Если лямбда на горячем пути не должна ничего захватывать, ставьте перед ней ключевое слово `static`. Компилятор остановит сборку ошибкой при случайном захвате `this` или локальной переменной.

## 3. Итераторы `yield return` и `IAsyncEnumerable<T>`

```csharp
public static async IAsyncEnumerable<OrderRow> StreamOrdersAsync(
    DbConnection conn,
    // Атрибут связывает токен итератора с WithCancellation(...) в await foreach.
    [EnumeratorCancellation] CancellationToken ct = default)
{
    // await using гарантирует закрытие курсора БД даже при отмене или исключении.
    await using var reader = await OpenReaderAsync(conn, ct);

    while (await reader.ReadAsync(ct))
    {
        // Отдаём строки по одной: расход памяти остаётся O(1), без List<T> на всю выборку.
        yield return MapRow(reader);
    }
}

// Правильная валидация аргументов для синхронного итератора:
// проверка выполняется сразу при вызове, а не при первом MoveNext().
public static IEnumerable<OrderRow> FilterActive(IEnumerable<OrderRow> items)
{
    ArgumentNullException.ThrowIfNull(items);
    return Core(items);

    static IEnumerable<OrderRow> Core(IEnumerable<OrderRow> source)
    {
        foreach (var item in source)
        {
            if (item.IsActive)
            {
                yield return item;
            }
        }
    }
}
```

- Компилятор переписывает метод с `yield return` в конечный автомат (State Machine), реализующий `IEnumerable<T>` и `IEnumerator<T>`. При вызове метода его тело не выполняется: создаётся только объект автомата, а реальный код запускается при первом `MoveNext()` в `foreach`.
- Если поместить проверку `if (items is null) throw new ArgumentNullException(...)` прямо внутрь метода с `yield return`, исключение вылетит только в момент итерации, а не в точке вызова. Выносите валидацию аргументов во внешний обычный метод, а сам `yield` прячьте в локальную функцию.
- Связка `IAsyncEnumerable<T>` и `await foreach` подходит для потоковой асинхронной выгрузки больших выборок (экспорта отчётов, чтения курсора из БД или S3). Приложение удерживает постоянный объём памяти `O(1)` вместо загрузки всех 500 000 строк в `List<T>`.

## 4. Nullable Reference Types (NRT) и Pattern Matching

- Режим NRT (`<Nullable>enable</Nullable>`) включает статический анализ времени компиляции, а не создаёт новый тип в CLR. В IL-коде `string?` и `string` остаются одним и тем же `System.String`, в отличие от `int?`, который компилируется в структуру `Nullable<int>`. Оператор `!` (null-forgiving) только глушит предупреждение компилятора без проверки в рантайме, поэтому на публичных границах API сохраняют `ArgumentNullException.ThrowIfNull(...)` и валидацию.
- Современный Pattern Matching объединяет `switch`-выражения, реляционные, списочные и property-паттерны:

```csharp
// switch-выражение проверяет исчерпываемость веток на этапе компиляции
// и не требует операторов break.
decimal CalculateDiscount(Order order) => order switch
{
    // Property-паттерн: отменённый заказ всегда получает нулевую скидку.
    { Status: OrderStatus.Cancelled } => 0m,
    // Комбинация свойства и реляционного паттерна по сумме.
    { CustomerTier: Tier.Vip, TotalAmount: >= 1_000_000m } => 0.10m,
    // Списочный паттерн (ровно один элемент) с дополнительным условием when (guard).
    { Items: [var single] } when single.IsPromo => 0.05m,
    // Срез списка: 2 и более позиций в заказе.
    { Items: [_, _, ..] } => 0.03m,
    // Ветка по умолчанию (discard) закрывает оставшиеся случаи.
    _ => 0m
};
```

- Выражение `switch` проверяет исчерпываемость (exhaustiveness) при компиляции, убирает риск забытого `break` и удобно работает с неизменяемыми `record` и доменными ошибками (`ErrorType`, классификатор типизированной ошибки бизнес-домена, возвращаемой через `Result<T, DomainError>` вместо дорогого `throw Exception`).

## 5. Как это выглядит в БД (пример строк)

Таблица `pricing_rules` в PostgreSQL (доменные правила скидок, которые в коде удобно разбирать через `switch`-выражения и `IAsyncEnumerable` при пакетном пересчёте):

| rule_id | customer_tier | min_amount | currency | discount_rate | is_active | updated_at |
| --- | --- | --- | --- | --- | --- | --- |
| `r-01` | `Vip` | `1000000.00` | `RUB` | `0.1000` | `true` | `2026-04-01 08:00:00Z` |
| `r-02` | `Standard` | `500000.00` | `RUB` | `0.0300` | `true` | `2026-04-01 08:00:00Z` |
| `r-03` | `Promo` | `0.00` | `RUB` | `0.0500` | `false` | `2026-03-15 12:30:00Z` |

## 6. Код в проекте ProductsFlow

- [`backend/libs/ProductsFlow.Kernel.Platform/Validation/FluentValidationResultMapper.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Kernel.Platform/Validation/FluentValidationResultMapper.cs): маппинг ошибок валидации в функциональном стиле с использованием LINQ.
- [`backend/libs/ProductsFlow.Contracts.Grpc/GrpcRichStatus.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Contracts.Grpc/GrpcRichStatus.cs): `switch`-выражения и pattern matching для перевода доменных ошибок в богатые статусы gRPC.
- [`backend/services/Support/src/Core/ProductsFlow.Support.Application/Decorators/SupportCqrsDecorators.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Support/src/Core/ProductsFlow.Support.Application/Decorators/SupportCqrsDecorators.cs): композиция обработчиков и передача контекста выполнения.
- [`backend/services/Identity/src/Infrastructure/ProductsFlow.Identity.Infrastructure/Profile/PostgresIdentityProfileInvalidationListener.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Identity/src/Infrastructure/ProductsFlow.Identity.Infrastructure/Profile/PostgresIdentityProfileInvalidationListener.cs): подписка на события БД (`Notification`) и отписка при остановке сервиса.

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. Делегаты и события в .NET (~1 мин).**
> «Делегат в C# хранит типобезопасную ссылку на метод или цепочку методов (`MulticastDelegate`). В рабочем коде мы почти всегда используем готовые `Action` и `Func`. Модификатор `event` инкапсулирует делегат: внешний код может только подписаться через `+=` или отписаться через `-=`, но не может перетереть список подписчиков или вызвать событие снаружи. При работе с `event` я контролирую две вещи: потокобезопасность и память. Событие всегда вызывается через `?.Invoke(...)`. Если короткоживущий объект подписывается на событие синглтона или драйвера БД (как слушатель `LISTEN/NOTIFY` в `PostgresIdentityProfileInvalidationListener`), он обязан отписаться в `Dispose`, иначе подписчик утечёт в `Gen2`».
>
> **2. Как работают замыкания (~1 мин).**
> «Когда лямбда обращается к локальной переменной внешнего метода, компилятор создаёт скрытый класс `DisplayClass` в куче и переносит переменную туда. Отсюда появляется известная ошибка с циклом `for` и лямбдами: все итерации захватывают одно поле `i`, и после цикла все делегаты читают финальное значение. В цикле `foreach` с C# 5 компилятор пересоздаёт переменную на каждой итерации, а в `for` нужно завести локальную копию. На горячих путях я ставлю `static` перед лямбдой, чтобы компилятор запретил захват контекста и не выделял лишний `DisplayClass` в `Gen0`».
>
> **3. Ленивые итераторы `yield return` и `IAsyncEnumerable` (~1 мин).**
> «Оператор `yield return` переписывает метод в конечный автомат `IEnumerator<T>`, который отдаёт элементы по одному на каждый шаг `foreach`. Такой подход избавляет от сборки крупных промежуточных списков в памяти. Код внутри метода с `yield` стартует только при первом `MoveNext()`, поэтому проверку входных аргументов на `null` нужно выносить во внешнюю обёртку до локальной функции с `yield`. В асинхронном бэкенде мы применяем `IAsyncEnumerable<T>` и `await foreach` для выгрузки отчётов или стриминга записей из БД. Память остаётся константной `O(1)`, а `CancellationToken` (токен отмены: разделение на `Source`, который командует отменой, и `Token`, который только слушает сигнал, защищает вызывающий код) пробрасывается через `[EnumeratorCancellation]`».
>
> **4. NRT и Pattern Matching в современном C# (~1 мин).**
> «Nullable Reference Types я включаю во всех проектах: они переводят целый класс `NullReferenceException` из рантайма в предупреждения компилятора. При этом `string?` остаётся аннотацией компилятора, а не обёрткой вроде `Nullable<int>`, поэтому на внешних границах API мы сохраняем валидаторы и `ThrowIfNull` и избегаем оператора `!`. В паре с NRT хорошо работают `switch`-выражения по свойствам, диапазонам и спискам. В ProductsFlow мы используем их в `GrpcRichStatus` для исчерпывающего маппинга типов доменных ошибок в gRPC-статусы без длинных цепочек `if/else`».
>
> **5. Выбор инструмента и читаемость (~1 мин).**
> «При выборе языковых конструкций я оцениваю выразительность и цену по памяти. `switch`-выражения и NRT делают бизнес-правила проверяемыми компилятором, `yield` и `IAsyncEnumerable` ограничивают расход RAM на потоках данных, а контроль `DisplayClass` и отписок от `event` предотвращает скрытые аллокации и утечки памяти в проде».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `MulticastDelegate` | «Что будет, если у события 3 подписчика и второй бросит исключение?» | Выполнение прервётся, и третий подписчик не запустится. Чтобы изолировать подписчиков, обходят `GetInvocationList()` вручную и оборачивают каждый вызов в `try/catch`. |
| `yield return` State Machine | «Чем State Machine `yield` похожа на State Machine `async/await`?» | Оба механизма строят конечный автомат с полем `<>1__state` и сохраняют локальные переменные в полях. У `async` автомат сделан структурой `struct` ради быстрого синхронного пути, а у `yield` компилятор генерирует класс `IEnumerator<T>`. Подробнее: `async-await-dotnet9.md`. |
| `IAsyncEnumerable<T>` | «Что будет, если клиент оборвал HTTP-запрос во время стриминга?» | Через `[EnumeratorCancellation]` в итератор придёт отмена `HttpContext.RequestAborted`. Блок `finally` внутри итератора закроет `DbDataReader` и вернёт соединение в пул. |
| Nullable Reference Types | «В чём разница между `int?` и `string?` на уровне CLR?» | Тип `int?` компилируется в структуру `System.Nullable<int>` с полями `HasValue` и `Value`. Тип `string?` в рантайме остаётся обычным `System.String` с метаданными-атрибутами для компилятора. |
| Замыкания | «Захватывает ли `static`-лямбда ссылку на `this`?» | Нет. Благодаря этому компилятор кэширует один экземпляр делегата в статическом поле и обходится без аллокаций на каждый вызов. |
