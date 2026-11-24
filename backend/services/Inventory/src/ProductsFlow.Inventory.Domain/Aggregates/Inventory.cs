using CSharpFunctionalExtensions;
using ProductsFlow.Inventory.Domain.DomainEvents;
using ProductsFlow.Inventory.Domain.Snapshots;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Inventory.Domain.Aggregates;

// Concurrency control and atomic persistence of state and events are the repository's responsibility.
/// <summary>
/// Остаток товара с инвариантом <c>0 &lt;= Reserved &lt;= Quantity</c>.
/// </summary>
public sealed class Inventory
{
    private readonly List<InventoryAdjusted> events = [];

    /// <summary>
    /// Идентификатор товара.
    /// </summary>
    public Guid ProductId
    {
        get;
    }

    /// <summary>
    /// Общий остаток в единицах товара; не меньше зарезервированного количества.
    /// </summary>
    public int Quantity
    {
        get;
        private set;
    }

    /// <summary>
    /// Количество единиц, недоступных для нового резервирования.
    /// </summary>
    public int Reserved
    {
        get;
        private set;
    }

    /// <summary>
    /// Свободный остаток: общее количество минус резерв.
    /// </summary>
    public int Available => Quantity - Reserved;

    /// <summary>
    /// Накопленные доменные события; чтение не очищает буфер.
    /// </summary>
    public IReadOnlyList<InventoryAdjusted> Events => this.events.AsReadOnly();

    /// <summary>
    /// Возвращает накопленные события и очищает их внутренний буфер.
    /// </summary>
    /// <returns>Снимок накопленных событий; пустая коллекция при отсутствии событий. Буфер агрегата очищается.</returns>
    public IReadOnlyList<InventoryAdjusted> PullEvents()
    {
        var events = this.events.ToArray();
        this.events.Clear();
        return events;
    }

    private Inventory(Guid productId, int quantity, int reserved)
    {
        if (quantity < 0 || reserved < 0 || reserved > quantity)
        {
            throw new ArgumentException("Inventory state must satisfy 0 <= reserved <= quantity.");
        }

        ProductId = productId;
        Quantity = quantity;
        Reserved = reserved;
    }

    /// <summary>
    /// Создаёт остаток товара с нулевым общим и зарезервированным количеством.
    /// </summary>
    /// <param name="productId">Идентификатор товара.</param>
    /// <returns>Остаток с нулевым общим и зарезервированным количеством.</returns>
    public static Inventory CreateZero(Guid productId) => new(productId, 0, 0);

    /// <summary>
    /// Восстанавливает агрегат из доверенного снимка без повторного создания событий.
    /// </summary>
    /// <param name="state">Доверенный снимок сохранённого состояния агрегата.</param>
    /// <returns>Восстановленный агрегат без накопленных событий прежних операций.</returns>
    /// <exception cref="ArgumentException">Снимок нарушает ограничение <c>0 &lt;= Reserved &lt;= Quantity</c>.</exception>
    public static Inventory Reconstitute(InventoryState state) => new(state.ProductId, state.Quantity, state.Reserved);

    /// <summary>
    /// Возвращает снимок состояния, необходимый для восстановления агрегата.
    /// </summary>
    /// <returns>Снимок текущих полей; его создание не очищает события.</returns>
    public InventoryState Snapshot() => new(ProductId, Quantity, Reserved);

    /// <summary>
    /// Изменяет общий остаток и создаёт событие; результат не может быть меньше зарезервированного количества.
    /// </summary>
    /// <param name="delta">Изменение количества единиц; отрицательное значение уменьшает остаток.</param>
    /// <returns>Успех либо доменная ошибка; при отказе состояние агрегата не изменяется.</returns>
    /// <exception cref="OverflowException">Сумма остатка и корректировки не помещается в <see cref="int"/>.</exception>
    public UnitResult<DomainError> Adjust(int delta)
    {
        var quantity = checked(Quantity + delta);
        if (quantity < Reserved)
        {
            return UnitResult.Failure(InventoryErrors.NegativeStockAdjustment());
        }

        Quantity = quantity;
        this.events.Add(new InventoryAdjusted(ProductId, delta, quantity));
        return UnitResult.Success<DomainError>();
    }

    /// <summary>
    /// Увеличивает резерв только при положительном количестве, не превышающем доступный остаток.
    /// </summary>
    /// <param name="quantity">Количество единиц товара; положительное значение проверяется доменной операцией.</param>
    /// <returns>Успех либо доменная ошибка; при отказе состояние агрегата не изменяется.</returns>
    public UnitResult<DomainError> Reserve(int quantity)
    {
        if (quantity <= 0)
        {
            return UnitResult.Failure(InventoryErrors.InvalidQuantity());
        }

        if (quantity > Available)
        {
            return UnitResult.Failure(InventoryErrors.InsufficientAvailableStock());
        }

        Reserved = checked(Reserved + quantity);
        return UnitResult.Success<DomainError>();
    }

    /// <summary>
    /// Уменьшает резерв на положительное количество, не превышающее уже зарезервированное.
    /// </summary>
    /// <param name="quantity">Количество единиц товара; положительное значение проверяется доменной операцией.</param>
    /// <returns>Успех либо доменная ошибка; при отказе состояние агрегата не изменяется.</returns>
    public UnitResult<DomainError> Release(int quantity)
    {
        if (quantity <= 0)
        {
            return UnitResult.Failure(InventoryErrors.InvalidQuantity());
        }

        if (quantity > Reserved)
        {
            return UnitResult.Failure(InventoryErrors.InsufficientAvailableStock());
        }

        Reserved -= quantity;
        return UnitResult.Success<DomainError>();
    }
}
