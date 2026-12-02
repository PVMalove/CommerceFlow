# Алгоритмы, Big-O и структуры данных для Backend-интервью на C#

Практический конспект уровня **Middle → Senior** по алгоритмам и структурам данных, которые действительно встречаются и на лайвкодинге, и в реальном продакшен-коде на C#: анализ Big-O, `LRU Cache O(1)`, Sliding Window (Rate Limiter), `PriorityQueue` (Top-K / планировщик таймаутов), Merge Intervals, графы (BFS/DFS + Topological Sort) и Keyset Pagination.

## 1. Памятка Big-O по структурам данных в .NET

| Структура в .NET | Доступ / Поиск | Вставка / Удаление | Память | Где применяется в backend |
| --- | --- | --- | --- | --- |
| `T[]` / `List<T>` | `O(1)` по индексу, `O(N)` поиск | `O(1)`* в конец, `O(N)` в середину | Непрерывная (дружелюбна к кэшу CPU!) | Буферы, батчи, отсортированный `BinarySearch` за `O(log N)`. |
| `Dictionary<K, V>` / `HashSet<T>` | `O(1)` среднее, `O(N)` худшее | `O(1)` среднее | `O(N)` | Индексы в памяти, дедупликация, подсчёт частот, кэши. |
| `LinkedList<T>` | `O(N)` поиск | **`O(1)`** при наличии ссылки на `LinkedListNode<T>` | Дорогая (отдельный объект на узел) | Классическая пара с `Dictionary` для `LRU Cache`. |
| `Queue<T>` / `Stack<T>` | `O(1)` голова/вершина | `O(1)`* | Кольцевой буфер `T[]` | BFS, скользящее окно отметок времени, парсинг выражений. |
| `PriorityQueue<T, P>` (.NET 6+) | `O(1)` минимум (`Peek`) | **`O(log N)`** (`Enqueue`/`Dequeue`) | 4-арная куча (массив) | Top-K элементы, планировщик таймеров/ретраев, Дейкстра. |
| `SortedDictionary<K, V>` | `O(log N)` (красно-чёрное дерево) | `O(log N)` | Узлы в куче | Диапазонные запросы, Consistent Hashing Ring. |

## 2. Пять классических паттернов задач на лайвкодинге (с привязкой к проду)

### 2.1. `LRU Cache` за `O(1)` (`Dictionary` + двусвязный список)
- **Идея:** `Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>>` даёт мгновенный поиск узла за `O(1)`, а `LinkedList` — мгновенный перенос узла в голову (`Remove` + `AddFirst`) и вытеснение самого старого с хвоста (`RemoveLast`) за `O(1)`.
- **В продакшене:** локальный L1-кэш прав/профилей с жёсткой границей памяти (плюс учёт потокобезопасности через `Lock` или сегментирование, чтобы не упереться в один глобальный лок).

### 2.2. Sliding Window (скользящее окно) — Rate Limiter & Retry Budget
- **Идея:** два указателя (`left`, `right`) или `Queue<DateTimeOffset>` хранят события только за последние `W` секунд. При новом запросе удаляем с головы всё, что старше `now - W`; если размер очереди `< limit`, пропускаем.
- **Сложность:** каждый элемент заходит и выходит ровно один раз → **амортизированное `O(1)`** на запрос.
- **В продакшене:** локальный и Redis-based Rate Limiter (`ProductsFlowRateLimitPolicies`), скользящий `BffRetryBudget` (доля ретраев ≤ 20% за окно).

### 2.3. Top-K элементов и планировщик через `PriorityQueue<TElement, TPriority>`
- **Идея:** чтобы найти Топ-10 самых медленных эндпоинтов из 10 млн записей без полной сортировки `O(N log N)`, держим **min-heap** размера `K = 10`. Если новый элемент больше минимума в куче (`Peek`), вытесняем минимум (`EnqueueDequeue`).
- **Сложность:** время **`O(N log K)`**, память **`O(K)`**!

### 2.4. Merge Intervals (слияние пересекающихся интервалов)
- **Идея:** сортируем интервалы по `Start` (`O(N log N)`), затем за один линейный проход `O(N)`: если `next.Start <= current.End`, расширяем `current.End = Math.Max(current.End, next.End)`, иначе начинаем новый интервал.
- **В продакшене:** расчёт окон доступности аренды/лизинга техники, агрегация простоев (SLA/SLO uptime), слияние временных слотов бронирования.

### 2.5. Графы: BFS, DFS и Topological Sort (алгоритм Кана)
- **Идея:** зависимости между модулями, DI-сервисами или шагами DAG-пайплайна образуют ориентированный граф. Считаем входящую степень `inDegree[v]`, кладём в `Queue` вершины с `inDegree == 0`, снимаем их и уменьшаем `inDegree` соседей.
- **Сложность:** `O(V + E)`. Если в итоге обработано меньше `V` вершин — в графе есть **цикл** (например, циклическая зависимость в DI или в цепочке миграций!).

```csharp
// Фрагмент: обнаружение цикла и топологическая сортировка (Kahn's Algorithm, O(V + E))
var inDegree = new int[n];
foreach (var (_, to) in edges) inDegree[to]++;
var queue = new Queue<int>(Enumerable.Range(0, n).Where(v => inDegree[v] == 0));
var order = new List<int>(n);
while (queue.TryDequeue(out var u))
{
    order.Add(u);
    foreach (var v in adj[u])
        if (--inDegree[v] == 0) queue.Enqueue(v);
}
bool hasCycle = order.Count != n;
```

## 3. Пагинация как алгоритмическая задача: `OFFSET` vs Keyset (Cursor)

- **`OFFSET 100000 LIMIT 20`:** база вынуждена прочитать и выбросить 100 000 строк — сложность **`O(Offset + Limit)`** (линейно деградирует на глубоких страницах + «прыгают» строки при вставках).
- **Keyset / Cursor Pagination (`WHERE (created_at, id) < (@cursor_ts, @cursor_id) ORDER BY created_at DESC, id DESC LIMIT 20`):** мгновенный спуск по B-Tree индексу — сложность **`O(log N + Limit)`**, стабильная задержка даже на 5000-й странице.

## 4. Как это выглядит в БД (пример строк)

Таблица `catalog_products` (PostgreSQL — составной индекс `(created_at DESC, id DESC)` для `O(log N)` курсорной пагинации вместо `OFFSET`):

| id | sku | title | price_minor | created_at | cursor_token |
| --- | --- | --- | --- | --- | --- |
| `p-903` | `TRK-401` | Тягач КамАЗ-54901 | `945000000` | `2026-04-02 09:50:00Z` | `eyJ0cyI6IjIwMjYtMDQtMDIiLCJpZCI6InAtOTAzIn0` |
| `p-902` | `TRK-398` | Полуприцеп Schmitz | `410000000` | `2026-04-02 09:45:00Z` | `eyJ0cyI6IjIwMjYtMDQtMDIiLCJpZCI6InAtOTAyIn0` |
| `p-901` | `EXV-112` | Экскаватор SANY | `1180000000` | `2026-04-02 09:40:00Z` | `eyJ0cyI6IjIwMjYtMDQtMDIiLCJpZCI6InAtOTAxIn0` |

## 5. Код в проекте ProductsFlow

- [`backend/libs/ProductsFlow.Kernel.Platform/Pagination/Cursor.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Kernel.Platform/Pagination/Cursor.cs) — базовый примитив курсорной (Keyset) пагинации за `O(log N)`.
- [`backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Pagination/CatalogCursorCodec.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Pagination/CatalogCursorCodec.cs) — кодирование и безопасная валидация курсоров каталога.
- [`backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Resilience/BffRetryBudget.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Resilience/BffRetryBudget.cs) — скользящее временное окно (Sliding Window) для контроля доли ретраев.
- [`backend/libs/ProductsFlow.Observability/Hardening/ProductsFlowRateLimitPolicies.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Observability/Hardening/ProductsFlowRateLimitPolicies.cs) — алгоритмы Token Bucket / Sliding Window Rate Limiting в ASP.NET Core.

## 6. Развёрнутый рассказ для интервью (~5 минут)

> **1. Как я подхожу к алгоритмическим задачам (~1 мин).**
> «На лайвкодинге и в продакшене я всегда иду по одной схеме: сначала уточняю ограничения (объём данных `N`, дубликаты, пустой вход, требования по памяти и многопоточности), затем озвучиваю простое решение в лоб и его сложность Big-O, и только потом оптимизирую узкое место нужной структурой данных. Полезно всегда держать в голове не только теоретический Big-O, но и cache locality в .NET: плоский массив или `List<T>` при небольших размерах часто обгоняют `LinkedList<T>` с его разбросанными по куче узлами и давлением на GC».
>
> **2. Хеш-таблицы и `LRU Cache` (~1 мин).**
> «Самый популярный бэкенд-паттерн — комбинирование структур для достижения `O(1)`. Классический пример — `LRU Cache`: `Dictionary<K, LinkedListNode<...>>` даёт мгновенный доступ по ключу, а двусвязный список — перенос использованного элемента в голову и вытеснение самого старого с хвоста за `O(1)`. В реальных сервисах похожая идея лежит в кэшах сессий, прав и справочников, только поверх добавляются TTL, ограничение размера в байтах и аккуратная синхронизация».
>
> **3. Скользящие окна и кучи (`PriorityQueue`) (~1 мин).**
> «Второй столп бэкенда — алгоритмы потоковой обработки. Скользящее окно (Sliding Window) работает за амортизированное `O(1)` на событие и напрямую используется в Rate Limiter (`ProductsFlowRateLimitPolicies.cs`) и в скользящем `BffRetryBudget.cs`, который ограничивает долю ретраев, чтобы не устроить retry storm. А `PriorityQueue` (min/max-heap) решает задачи Top-K за `O(N log K)` по времени и `O(K)` по памяти, а также планирование ближайших таймаутов без сканирования всей таблицы».
>
> **4. Интервалы, графы и обнаружение циклов (~1 мин).**
> «Задачи на слияние интервалов (`O(N log N)` через сортировку по `Start`) регулярно встречаются в доменной логике бронирования и расчёте SLA. А обходы графов (BFS/DFS) и топологическая сортировка Кана за `O(V + E)` — это основа для разрешения зависимостей: от проверки циклических ссылок в DI-контейнере и архитектурных тестах до оркестрации шагов воркфлоу».
>
> **5. Алгоритмика на уровне БД: Keyset Pagination (~1 мин).**
> «Самый наглядный пример, где знание Big-O экономит железо в проде, — пагинация каталога. Наивный `OFFSET 100000` работает за `O(Offset)`, заставляя PostgreSQL вычитывать и выбрасывать сотни тысяч строк. В ProductsFlow мы используем Keyset-пагинацию (`Cursor.cs` и `CatalogCursorCodec.cs`) по составному индексу `(created_at, id)` — это честный спуск по B-Tree за `O(log N + Limit)` с предсказуемой задержкой на любой глубине».

## 7. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `LRU Cache` | «Как сделать `LRU Cache` устойчивым к одноразовому сканированию (Scan Resistance)?» | Перейти на **LRU-K**, **2Q** или **W-TinyLFU** (используется в Caffeine): новый ключ сначала попадает в probation/admission фильтр и не вытесняет горячий кэш после одного чтения. |
| `Dictionary` `O(1)` худшее `O(N)` | «Когда `Dictionary` деградирует до `O(N)` и как .NET от этого защищается?» | При Hash Flooding (массовых коллизиях хешей). В .NET для `string` используется рандомизированный хеш (`Marvin32`) на процесс, и при превышении порога цепочки таблица перехешируется. |
| `Keyset Pagination` | «В чём минус Keyset-пагинации по сравнению с `OFFSET`?» | Нельзя прыгнуть сразу на «страницу 47» — подходит для лент, «Показать ещё» и навигации «Вперёд/Назад», а не для классических номеров страниц. |
| `PriorityQueue` | «Почему в `PriorityQueue` в .NET 4-арная куча, а не классическая бинарная?» | 4-арная куча ниже по высоте (`log_4 N` вместо `log_2 N`) и лучше ложится в 64-байтные кэш-линии CPU, ускоряя операции вставки/удаления на практике. |
| `BFS` vs `DFS` | «Когда выберешь BFS, а когда DFS?» | BFS находит кратчайший путь в невзвешенном графе (по числу рёбер), но тратит больше памяти на широкий фронт; DFS экономичнее по памяти на глубоких ветвях и естественен для поиска циклов и топологической сортировки. |
