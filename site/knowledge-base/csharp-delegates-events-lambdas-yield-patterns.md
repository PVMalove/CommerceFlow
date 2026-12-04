# Делегаты, `event`, замыкания, `yield return`, NRT и Pattern Matching в C#

Конспект уровня **Junior → Middle** по идиоматическому C#: как под капотом устроены делегаты (`Action`/`Func`/`Predicate`), чем `event` отличается от публичного поля-делегата, как компилятор превращает замыкания и `yield return` в классы и конечные автоматы, зачем нужны Nullable Reference Types и как работает современный Pattern Matching в C# 12–14.

## 1. Делегаты (`Action`, `Func`) и `event`

- **Делегат** — это типобезопасный объект-ссылка на один или несколько методов (наследник `MulticastDelegate`, хранит `Target` — экземпляр объекта, и `MethodPtr` — указатель на метод).
- **`Action<T>`** — возвращает `void`; **`Func<T, TResult>`** — возвращает значение; **`Predicate<T>`** — частный случай `Func<T, bool>`.
- **Чем `event` отличается от поля `public Action OnChanged`?**
  - `event` — это инкапсуляция (как свойство для поля): снаружи класса можно только подписаться (`+=`) и отписаться (`-=`), но **нельзя** затереть всех подписчиков через `= null` и **нельзя** вызвать событие снаружи напрямую.
  - Вызов события в многопоточном коде всегда делайте через `OnChanged?.Invoke(args)` (компилятор копирует ссылку на делегат в локальную переменную, защищая от `NullReferenceException`, если последний подписчик отписался в момент проверки).
  - **Главная ловушка `event`:** издатель держит сильную ссылку на каждого подписчика. Если долгоживущий Singleton хранит `event`, а короткоживущий объект подписался и не сделал `-=` в `Dispose()` — подписчик **никогда не соберётся GC** (классическая утечка памяти).

## 2. Замыкания (Closures) и ловушка переменной цикла

```csharp
// Ловушка: все лямбды захватывают ОДНУ И ТУ ЖЕ переменную i в сгенерированном DisplayClass!
var actions = new List<Action>();
for (int i = 0; i < 3; i++)
{
    actions.Add(() => Console.WriteLine(i)); // Выведет: 3, 3, 3!
}

// Исправление: локальная копия внутри итерации (в foreach начиная с C# 5 компилятор делает это сам)
for (int i = 0; i < 3; i++)
{
    int copy = i;
    actions.Add(() => Console.WriteLine(copy)); // Выведет: 0, 1, 2
}
```

- **Что происходит под капотом:** когда лямбда обращается к локальной переменной внешнего метода, эта переменная больше не может жить на стеке (ведь делегат может пережить метод). Компилятор генерирует скрытый класс `<>c__DisplayClass` в куче, переносит захваченные переменные в его поля и привязывает лямбду к экземпляру этого класса.
- **Как контролировать аллокации:** если лямбда не должна ничего захватывать, помечайте её ключевым словом `static` (`static x => x.Amount > 0`) — компилятор выдаст ошибку, если кто-то случайно захватит `this` или локальную переменную.

## 3. Итераторы `yield return` и `IAsyncEnumerable<T>`

```csharp
public static async IAsyncEnumerable<OrderRow> StreamOrdersAsync(
    DbConnection conn,
    [EnumeratorCancellation] CancellationToken ct = default)
{
    await using var reader = await OpenReaderAsync(conn, ct);
    while (await reader.ReadAsync(ct))
    {
        yield return MapRow(reader); // Отдаём по одной строке без List<T> в памяти!
    }
}
```

- **Как работает `yield return`:** компилятор переписывает метод в **конечный автомат (State Machine)**, реализующий `IEnumerable<T>` и `IEnumerator<T>`. При вызове метода его тело вообще **не выполняется** — просто создаётся объект автомата. Реальный код начинает крутиться только при первом `MoveNext()` в `foreach`.
- **Ловушка валидации аргументов:** если написать `if (items is null) throw new ArgumentNullException(...)` внутри метода с `yield return`, исключение бросится не при вызове метода, а гораздо позже — при начале итерации. Правильный паттерн: валидировать аргументы в обычном внешнем методе, а сам `yield` вынести в локальную функцию.
- **`IAsyncEnumerable<T>` + `await foreach`:** потоковая асинхронная выгрузка больших выборок (экспорт отчётов, чтение курсора из БД/S3) с постоянным потреблением памяти `O(1)` вместо загрузки всех 500 000 строк в `List<T>`.

## 4. Nullable Reference Types (NRT) и Pattern Matching

- **NRT (`<Nullable>enable</Nullable>`):** это **статический анализ времени компиляции**, а не новый тип в CLR (`string?` и `string` в IL-коде — один и тот же `System.String`, в отличие от `int?`, который является структурой `Nullable<int>`). Оператор `!` (null-forgiving) просто затыкает предупреждение компилятора и не добавляет проверку в рантайме — на публичных границах API всё равно нужны `ArgumentNullException.ThrowIfNull(...)` и валидация.
- **Современный Pattern Matching (`switch`-выражения, реляционные, списочные и property-паттерны):**

```csharp
decimal CalculateDiscount(Order order) => order switch
{
    { Status: OrderStatus.Cancelled } => 0m,
    { CustomerTier: Tier.Vip, TotalAmount: >= 1_000_000m } => 0.10m,
    { Items: [var single] } when single.IsPromo => 0.05m, // List pattern + guard
    { Items: [_, _, ..] } => 0.03m,                      // 2 и более позиций
    _ => 0m
};
```

- `switch`-выражение проверяет **исчерпываемость (exhaustiveness)** на этапе компиляции, избавляет от забытых `break;` и отлично сочетается с неизменяемыми `record` и доменными ошибками (`ErrorType` (типизированная ошибка бизнес-домена — возвращается через Result<T, DomainError> вместо дорогого throw Exception)).

## 5. Как это выглядит в БД (пример строк)

Таблица `pricing_rules` (PostgreSQL — доменные правила скидок, которые в коде удобно разбирать через `switch`-выражения и `IAsyncEnumerable` при пакетном пересчёте):

| rule_id | customer_tier | min_amount | currency | discount_rate | is_active | updated_at |
| --- | --- | --- | --- | --- | --- | --- |
| `r-01` | `Vip` | `1000000.00` | `RUB` | `0.1000` | `true` | `2026-04-01 08:00:00Z` |
| `r-02` | `Standard` | `500000.00` | `RUB` | `0.0300` | `true` | `2026-04-01 08:00:00Z` |
| `r-03` | `Promo` | `0.00` | `RUB` | `0.0500` | `false` | `2026-03-15 12:30:00Z` |

## 6. Код в проекте ProductsFlow

- [`backend/libs/ProductsFlow.Kernel.Platform/Validation/FluentValidationResultMapper.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Kernel.Platform/Validation/FluentValidationResultMapper.cs) — лаконичный маппинг ошибок валидации с использованием функционального стиля и LINQ.
- [`backend/libs/ProductsFlow.Contracts.Grpc/GrpcRichStatus.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Contracts.Grpc/GrpcRichStatus.cs) — `switch`-выражения и pattern matching для перевода доменных ошибок в богатые статусы gRPC.
- [`backend/services/Support/src/Core/ProductsFlow.Support.Application/Decorators/SupportCqrsDecorators.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Support/src/Core/ProductsFlow.Support.Application/Decorators/SupportCqrsDecorators.cs) — композиция обработчиков и передача контекста выполнения.
- [`backend/services/Identity/src/Infrastructure/ProductsFlow.Identity.Infrastructure/Profile/PostgresIdentityProfileInvalidationListener.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Identity/src/Infrastructure/ProductsFlow.Identity.Infrastructure/Profile/PostgresIdentityProfileInvalidationListener.cs) — работа с подпиской на события БД (`Notification`) и корректная отписка при остановке сервиса.

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. Делегаты и события в .NET (~1 мин).**
> «Делегат в C# — это типобезопасный объект-ссылка на метод или цепочку методов (`MulticastDelegate`), в повседневном коде мы почти всегда используем готовые `Action` и `Func`. Ключевое отличие `event` от обычного поля с типом делегата — инкапсуляция: внешний код может только подписаться через `+=` или отписаться через `-=`, но не может перетереть список подписчиков или принудительно дернуть событие. Главная инженерная осторожность с `event` — память и многопоточность: вызывать событие нужно через `?.Invoke(...)`, а если короткоживущий объект подписывается на событие долгоживущего синглтона или драйвера БД (как слушатель `LISTEN/NOTIFY` в `PostgresIdentityProfileInvalidationListener`), обязательна отписка в `Dispose`, иначе подписчик утечёт в Gen2».
>
> **2. Как работают замыкания (~1 мин).**
> «Когда лямбда использует локальную переменную из внешнего метода, компилятор создаёт скрытый класс `DisplayClass` в куче и переносит переменную туда. Именно отсюда берётся классическая задача про цикл `for` с лямбдами: все итерации захватывают одно и то же поле `i`, и после цикла все лямбды видят финальное значение. В `foreach` начиная с C# 5 компилятор создаёт переменную заново на каждой итерации, а в `for` нужно делать локальную копию. На горячих путях, чтобы случайно не выделить лишний `DisplayClass` в Gen0, я использую `static`-лямбды, которые запрещают захват контекста на этапе компиляции».
>
> **3. Ленивые итераторы `yield return` и `IAsyncEnumerable` (~1 мин).**
> «`yield return` превращает метод в конечный автомат `IEnumerator<T>`, который вычисляет элементы лениво — ровно по одному на каждый шаг `foreach`. Это позволяет не собирать огромные промежуточные списки в памяти. Важный нюанс: код внутри метода с `yield` не стартует до первого `MoveNext()`, поэтому проверку входных аргументов на `null` нужно выносить в обёртку до локальной функции с `yield`. В асинхронном бэкенде мы всё чаще используем `IAsyncEnumerable<T>` и `await foreach` — например, при потоковой выгрузке больших отчётов или стриминге записей из БД, держа память константной `O(1)` и пробрасывая `CancellationToken` (токен отмены — разделение на Source (кто командует отменой) и Token (кто только слушает сигнал) защищает вызывающий код) через `[EnumeratorCancellation]`».
>
> **4. NRT и Pattern Matching в современном C# (~1 мин).**
> «Включать Nullable Reference Types я считаю обязательным стандартом: они переводят целый класс `NullReferenceException` из рантайма в предупреждения компилятора. При этом важно помнить, что `string?` — это только аннотация для компилятора, а не обёртка вроде `Nullable<int>`, поэтому на внешних границах API мы всё равно проверяем вход через валидаторы и `ThrowIfNull` и не злоупотребляем оператором `!`. Вместе с NRT отлично работает современный Pattern Matching: `switch`-выражения по свойствам, диапазонам и спискам. В ProductsFlow мы используем их, например, в `GrpcRichStatus` для исчерпывающего маппинга типов доменных ошибок в gRPC-статусы без громоздких цепочек `if/else`».
>
> **5. Итог и читаемость (~1 мин).**
> «Главный критерий для всех этих фич языка — баланс между выразительностью и предсказуемостью по памяти. `switch`-выражения и NRT делают бизнес-правила прозрачными и проверяемыми компилятором, `yield` и `IAsyncEnumerable` экономят RAM на потоках данных, а понимание `DisplayClass` и подписок на `event` спасает от скрытых аллокаций и утечек в проде».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `MulticastDelegate` | «Что будет, если у события 3 подписчика и второй бросит исключение?» | Выполнение прервётся, третий подписчик не вызовется. Если нужна изоляция, обходим `GetInvocationList()` вручную с `try/catch` на каждого. |
| `yield return` State Machine | «Чем State Machine `yield` похожа на State Machine `async/await`?» | Оба строят конечный автомат с полем `<>1__state` и сохраняют локальные переменные в полях автомата; но у `async` автомат `struct` (для быстрого синхронного пути), а у `yield` — класс `IEnumerator<T>`. Подробнее → `async-await-dotnet9.md`. |
| `IAsyncEnumerable<T>` | «Что будет, если клиент оборвал HTTP-запрос во время стриминга?» | Через `[EnumeratorCancellation]` в итератор прилетит отмена `HttpContext.RequestAborted`, `finally` внутри итератора закроет `DbDataReader` и освободит соединение пула. |
| Nullable Reference Types | «В чём разница между `int?` и `string?` на уровне CLR?» | `int?` — это реальная структура `System.Nullable<int>` (`HasValue` + `Value`), а `string?` в рантайме остаётся обычным `System.String` с метаданными-атрибутами для компилятора. |
| Замыкания | «Захватывает ли `static` лямбда ссылку на `this`?» | Нет, и именно поэтому компилятор кэширует один-единственный экземпляр делегата в статическом поле — 0 аллокаций на каждый вызов. |
