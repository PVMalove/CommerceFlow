# Алгоритмы, Big-O и структуры данных для Backend-интервью на C#

Практический конспект уровня **Middle и Senior** по алгоритмам и структурам данных для лайвкодинга и продакшен-кода на C#. Разбираем оценку Big-O, `LRU Cache O(1)`, Sliding Window для Rate Limiter, `PriorityQueue` для Top-K и планировщика таймаутов, Merge Intervals, графы (BFS, DFS и Topological Sort) и Keyset Pagination.

## 1. Памятка Big-O по структурам данных в .NET

| Структура в .NET | Доступ / Поиск | Вставка / Удаление | Память | Где применяется в backend |
| --- | --- | --- | --- | --- |
| `T[]` / `List<T>` | `O(1)` по индексу, `O(N)` поиск | `O(1)`* в конец, `O(N)` в середину | Непрерывная (дружелюбна к кэшу CPU) | Буферы, батчи, отсортированный `BinarySearch` за `O(log N)`. |
| `Dictionary<K, V>` / `HashSet<T>` | `O(1)` среднее, `O(N)` худшее | `O(1)` среднее | `O(N)` | Индексы в памяти, дедупликация, подсчёт частот, кэши. |
| `LinkedList<T>` | `O(N)` поиск | **`O(1)`** по ссылке на `LinkedListNode<T>` | Дорогая (отдельный объект на узел) | Пара со словарём `Dictionary` для `LRU Cache`. |
| `Queue<T>` / `Stack<T>` | `O(1)` голова/вершина | `O(1)`* | Кольцевой буфер `T[]` | BFS, скользящее окно отметок времени, парсинг выражений. |
| `PriorityQueue<T, P>` (.NET 6+) | `O(1)` минимум (`Peek`) | **`O(log N)`** (`Enqueue` / `Dequeue`) | 4-арная куча (массив) | Top-K элементы, планировщик таймеров и ретраев, Дейкстра. |
| `SortedDictionary<K, V>` | `O(log N)` (красно-чёрное дерево) | `O(log N)` | Узлы в куче | Диапазонные запросы, Consistent Hashing Ring. |

## 2. Пять классических паттернов задач на лайвкодинге

### 2.1. `LRU Cache` за `O(1)` (`Dictionary` и двусвязный список)

Словарь хранит ключ и ссылку на узел двусвязного списка `LinkedListNode`, поэтому сервис находит нужную запись за `O(1)`. Список `LinkedList` за `O(1)` переносит использованный узел в голову через `Remove` и `AddFirst`, а при переполнении вытесняет самый старый элемент с хвоста через `RemoveLast`.

В продакшене этот паттерн лежит в основе локального L1-кэша прав и профилей с жёсткой границей памяти. Чтобы потоки не упёрлись в один глобальный лок, доступ защищают через `System.Threading.Lock` или разбивают кэш на сегменты (striping).

```csharp
public sealed class LruCache<TKey, TValue>(int capacity) where TKey : notnull
{
    // Словарь даёт поиск узла за O(1) по ключу без обхода списка.
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>> _map = new(capacity);

    // Двусвязный список хранит порядок обращений: свежие в голове, самые старые в хвосте.
    private readonly LinkedList<(TKey Key, TValue Value)> _order = new();

    public bool TryGet(TKey key, out TValue value)
    {
        if (!_map.TryGetValue(key, out var node))
        {
            value = default!;
            return false;
        }

        // Переносим найденный узел в голову за O(1), обновляя его «свежесть».
        _order.Remove(node);
        _order.AddFirst(node);
        value = node.Value.Value;
        return true;
    }

    public void Set(TKey key, TValue value)
    {
        if (_map.TryGetValue(key, out var existing))
        {
            // Обновляем значение и поднимаем существующий узел в голову списка.
            existing.Value = (key, value);
            _order.Remove(existing);
            _order.AddFirst(existing);
            return;
        }

        if (_map.Count >= capacity && _order.Last is { } oldest)
        {
            // При переполнении удаляем самый старый элемент с хвоста за O(1).
            _order.RemoveLast();
            _map.Remove(oldest.Value.Key);
        }

        // Вставляем новый узел в голову и регистрируем ссылку на него в словаре.
        var created = _order.AddFirst((key, value));
        _map[key] = created;
    }
}
```

### 2.2. Sliding Window (скользящее окно) для Rate Limiter и Retry Budget

Два указателя (`left` и `right`) или очередь `Queue<DateTimeOffset>` хранят события только за последние `W` секунд. При новом запросе алгоритм удаляет с головы очереди все отметки старше `now - W`. Если после очистки размер очереди меньше `limit`, сервис пропускает запрос.

Каждый элемент попадает в очередь и выходит из неё ровно один раз, поэтому операция работает за **амортизированное `O(1)`**. В продакшене скользящее окно управляет локальным и Redis-based Rate Limiter (`ProductsFlowRateLimitPolicies`), а также `BffRetryBudget`, который удерживает долю ретраев на уровне не выше 20% за окно.

### 2.3. Top-K элементов и планировщик через `PriorityQueue<TElement, TPriority>`

Чтобы найти Топ-10 самых медленных эндпоинтов среди 10 млн записей без полной сортировки за `O(N log N)`, алгоритм держит **min-heap** фиксированного размера `K = 10`. Если новый элемент больше текущего минимума в куче (`Peek`), куча вытесняет минимум методом `EnqueueDequeue`.

Такой проход занимает **`O(N log K)`** по времени и всего **`O(K)`** по памяти. Тот же `PriorityQueue` подходит для планировщика ближайших таймеров и отложенных ретраев.

### 2.4. Merge Intervals (слияние пересекающихся интервалов)

Алгоритм сортирует интервалы по началу `Start` за `O(N log N)`, а затем проходит список за один линейный проход `O(N)`. Если `next.Start <= current.End`, текущий интервал расширяется до `Math.Max(current.End, next.End)`. В противном случае алгоритм закрывает текущий интервал и начинает новый.

В продакшене слияние интервалов решает расчёт окон доступности при аренде и лизинге техники, агрегацию простоев для SLA/SLO uptime и объединение временных слотов бронирования.

### 2.5. Графы: BFS, DFS и Topological Sort (алгоритм Кана)

Зависимости между модулями, DI-сервисами или шагами DAG-пайплайна образуют ориентированный граф. Алгоритм Кана подсчитывает входящую степень каждой вершины `inDegree[v]` и складывает в `Queue` все вершины с `inDegree == 0`. Далее цикл извлекает вершину и уменьшает `inDegree` её соседей, добавляя в очередь тех, у кого счётчик обнулился.

Сложность алгоритма составляет `O(V + E)`. Если обработано меньше `V` вершин, граф содержит **цикл**. Так находят циклические зависимости в DI-контейнере и в цепочках миграций.

```csharp
// Топологическая сортировка и обнаружение циклов (алгоритм Кана, O(V + E))
var inDegree = new int[n];

// Считаем число входящих рёбер для каждой вершины.
foreach (var (_, to) in edges)
{
    inDegree[to]++;
}

// Стартуем с вершин, которые ни от кого не зависят (inDegree == 0).
var queue = new Queue<int>();
for (var v = 0; v < n; v++)
{
    if (inDegree[v] == 0)
    {
        queue.Enqueue(v);
    }
}

// Заранее задаём ёмкость списка, чтобы избежать лишних реаллокаций массива.
var order = new List<int>(n);

while (queue.TryDequeue(out var u))
{
    order.Add(u);

    // Снимаем зависимость с соседей текущей вершины.
    foreach (var v in adj[u])
    {
        // Как только все зависимости соседа обработаны, добавляем его в очередь.
        if (--inDegree[v] == 0)
        {
            queue.Enqueue(v);
        }
    }
}

// Если обработаны не все вершины, в графе осталась циклическая зависимость.
bool hasCycle = order.Count != n;
```

## 3. Пагинация как алгоритмическая задача: `OFFSET` vs Keyset (Cursor)

При запросе `OFFSET 100000 LIMIT 20` PostgreSQL читает и отбрасывает 100 000 строк. Сложность составляет **`O(Offset + Limit)`**, поэтому глубокие страницы линейно замедляются, а при параллельных вставках строки дублируются или пропадают между страницами.

Keyset-пагинация (курсорная пагинация) использует составной B-Tree индекс и сразу спускается к нужной позиции за **`O(log N + Limit)`**. Задержка остаётся стабильной даже на 5000-й странице.

```sql
-- Составной индекс повторяет порядок сортировки запроса, включая уникальный id как tie-breaker.
CREATE INDEX ix_catalog_products_created_id
ON catalog_products (created_at DESC, id DESC);

-- PostgreSQL спускается по B-Tree сразу к границе курсора за O(log N + Limit),
-- не перечитывая и не отбрасывая предыдущие страницы.
SELECT id, sku, title, price_minor, created_at
FROM catalog_products
WHERE (created_at, id) < (@cursor_ts, @cursor_id)
ORDER BY created_at DESC, id DESC
LIMIT 20;
```

> **Главная ошибка:** строить курсорную пагинацию только по `created_at` без уникального поля `id` (tie-breaker) или оставлять `OFFSET` для публичного каталога. При одинаковом `created_at` у нескольких товаров фильтр `created_at < @cursor_ts` тихо пропустит часть записей, а глубокий `OFFSET` перегрузит диски и CPU базы при сканировании ботами.

## 4. Как это выглядит в БД (пример строк)

Таблица `catalog_products` в PostgreSQL с составным индексом `(created_at DESC, id DESC)` для курсорной пагинации за `O(log N)` вместо `OFFSET`:

| id | sku | title | price_minor | created_at | cursor_token |
| --- | --- | --- | --- | --- | --- |
| `p-903` | `TRK-401` | Тягач КамАЗ-54901 | `945000000` | `2026-04-02 09:50:00Z` | `eyJ0cyI6IjIwMjYtMDQtMDIiLCJpZCI6InAtOTAzIn0` |
| `p-902` | `TRK-398` | Полуприцеп Schmitz | `410000000` | `2026-04-02 09:45:00Z` | `eyJ0cyI6IjIwMjYtMDQtMDIiLCJpZCI6InAtOTAyIn0` |
| `p-901` | `EXV-112` | Экскаватор SANY | `1180000000` | `2026-04-02 09:40:00Z` | `eyJ0cyI6IjIwMjYtMDQtMDIiLCJpZCI6InAtOTAxIn0` |

## 5. Код в проекте ProductsFlow

- [`backend/libs/ProductsFlow.Kernel.Platform/Pagination/Cursor.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Kernel.Platform/Pagination/Cursor.cs): базовый примитив курсорной (Keyset) пагинации за `O(log N)`.
- [`backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Pagination/CatalogCursorCodec.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Pagination/CatalogCursorCodec.cs): кодирование и безопасная валидация курсоров каталога.
- [`backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Resilience/BffRetryBudget.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Resilience/BffRetryBudget.cs): скользящее временное окно (Sliding Window) для контроля доли ретраев.
- [`backend/libs/ProductsFlow.Observability/Hardening/ProductsFlowRateLimitPolicies.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Observability/Hardening/ProductsFlowRateLimitPolicies.cs): алгоритмы Token Bucket и Sliding Window Rate Limiting в ASP.NET Core.

## 6. Развёрнутый рассказ для интервью (~5 минут)

> **1. Как я подхожу к алгоритмическим задачам (~1 мин).**
> «На лайвкодинге и в продакшене я иду по одной схеме. Сначала уточняю ограничения: объём данных `N`, дубликаты, пустой вход, лимиты памяти и требования к многопоточности. Затем озвучиваю простое решение в лоб с его сложностью Big-O и только после этого подбираю структуру данных под узкое место. Помимо теории я учитываю cache locality в .NET. На небольших объёмах плоский массив или `List<T>` часто обгоняют `LinkedList<T>`, у которого узлы разбросаны по куче и создают лишнее давление на GC».
>
> **2. Хеш-таблицы и `LRU Cache` (~1 мин).**
> «Частый бэкенд-паттерн комбинирует две структуры ради `O(1)`. В `LRU Cache` словарь хранит ссылки на узлы двусвязного списка и даёт мгновенный поиск по ключу. Сам двусвязный список за `O(1)` поднимает использованный элемент в голову и вытесняет самый старый с хвоста. В реальных кэшах сессий, прав и справочников поверх этой базы добавляют TTL, ограничение размера в байтах и синхронизацию потоков».
>
> **3. Скользящие окна и кучи `PriorityQueue` (~1 мин).**
> «Вторая опора бэкенда включает алгоритмы потоковой обработки. Скользящее окно (Sliding Window) работает за амортизированное `O(1)` на событие. В ProductsFlow оно лежит в основе Rate Limiter (`ProductsFlowRateLimitPolicies.cs`) и скользящего `BffRetryBudget.cs`, который ограничивает долю ретраев и предотвращает retry storm. Куча `PriorityQueue` (min/max-heap) решает задачи Top-K за `O(N log K)` по времени и `O(K)` по памяти, а также планирует ближайшие таймауты без сканирования всей таблицы».
>
> **4. Интервалы, графы и обнаружение циклов (~1 мин).**
> «Слияние интервалов за `O(N log N)` через сортировку по `Start` регулярно встречается в доменной логике бронирования и расчётах SLA. Обходы графов BFS и DFS вместе с топологической сортировкой Кана за `O(V + E)` решают задачи зависимостей: от поиска циклических ссылок в DI-контейнере и архитектурных тестах до оркестрации шагов воркфлоу».
>
> **5. Алгоритмика на уровне БД: Keyset Pagination (~1 мин).**
> «Знание Big-O напрямую экономит ресурсы базы при пагинации каталога. Наивный `OFFSET 100000` работает за `O(Offset)` и заставляет PostgreSQL вычитывать и выбрасывать сотни тысяч строк. В ProductsFlow мы применяем Keyset-пагинацию (`Cursor.cs` и `CatalogCursorCodec.cs`) по составному индексу `(created_at, id)`. База спускается по B-Tree за `O(log N + Limit)` и держит предсказуемую задержку на любой глубине».

## 7. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `LRU Cache` | «Как сделать `LRU Cache` устойчивым к одноразовому сканированию (Scan Resistance)?» | Перейти на **LRU-K**, **2Q** или **W-TinyLFU** (как в Caffeine). Новый ключ сначала попадает в probation или admission фильтр и не вытесняет горячий кэш после единственного чтения. |
| `Dictionary` `O(1)` худшее `O(N)` | «Когда `Dictionary` деградирует до `O(N)` и как .NET от этого защищается?» | При Hash Flooding (массовых коллизиях хешей). Для `string` рантайм .NET использует рандомизированный хеш `Marvin32` на процесс и перехеширует таблицу при превышении порога цепочки. |
| `Keyset Pagination` | «В чём минус Keyset-пагинации по сравнению с `OFFSET`?» | Клиент не может прыгнуть сразу на «страницу 47». Подход предназначен для лент, кнопки «Показать ещё» и навигации «Вперёд/Назад», но плохо подходит для классической нумерации страниц. |
| `PriorityQueue` | «Почему в `PriorityQueue` в .NET 4-арная куча, а не классическая бинарная?» | 4-арная куча ниже по высоте (`log_4 N` вместо `log_2 N`) и лучше ложится в 64-байтные кэш-линии CPU. На практике это ускоряет вставку и удаление элементов. |
| `BFS` vs `DFS` | «Когда выберешь BFS, а когда DFS?» | BFS находит кратчайший путь в невзвешенном графе по числу рёбер, но тратит больше памяти на широкий фронт. DFS экономит память на глубоких ветвях и лучше подходит для поиска циклов и топологической сортировки. |
