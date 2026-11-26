using CSharpFunctionalExtensions;
using ProductsFlow.Inventory.Domain.DomainEvents;
using ProductsFlow.Inventory.Domain.Snapshots;
using ProductsFlow.Inventory.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Inventory.Domain.Aggregates;

/// <summary>
/// Агрегат складского остатка товара на базе <see cref="Entity{TId}"/> с инвариантом <c>0 &lt;= Reserved &lt;= Quantity</c>.
/// Ленивый буфер событий обеспечивает 0 аллокаций списка при восстановлении (<see cref="Reconstitute"/>).
/// </summary>
public sealed class Inventory : Entity<ProductId>
{
    private List<InventoryAdjusted>? eventsBuffer;

    /// <summary>
    /// Идентификатор товара (совместимый <see cref="Guid"/>-аксессор к <see cref="Entity{TId}.Id"/>).
    /// </summary>
    public Guid ProductId => Id.Value;

    /// <summary>
    /// Общий остаток в единицах товара; не меньше зарезервированного количества.
    /// </summary>
    public int Quantity { get; private set; }

    /// <summary>
    /// Количество единиц, недоступных для нового резервирования.
    /// </summary>
    public int Reserved { get; private set; }

    /// <summary>
    /// Свободный остаток: общее количество минус резерв.
    /// </summary>
    public int Available => Quantity - Reserved;

    /// <summary>
    /// Накопленные доменные события; чтение не очищает буфер и не аллоцирует список при отсутствии событий.
    /// </summary>
    public IReadOnlyList<InventoryAdjusted> Events =>
        eventsBuffer is null ? Array.Empty<InventoryAdjusted>() : eventsBuffer.AsReadOnly();

    /// <summary>
    /// Возвращает накопленные события и очищает их внутренний буфер.
    /// </summary>
    /// <returns>Снимок накопленных событий; пустая коллекция при отсутствии событий.</returns>
    public IReadOnlyList<InventoryAdjusted> PullEvents()
    {
        if (eventsBuffer is null || eventsBuffer.Count == 0)
        {
            return Array.Empty<InventoryAdjusted>();
        }

        var snapshot = eventsBuffer.ToArray();
        eventsBuffer.Clear();
        return snapshot;
    }

    private Inventory(ProductId productId, int quantity, int reserved)
        : base(productId)
    {
        if (quantity < 0 || reserved < 0 || reserved > quantity)
        {
            throw new ArgumentException("Inventory state must satisfy 0 <= reserved <= quantity.");
        }

        Quantity = quantity;
        Reserved = reserved;
    }

    /// <summary>
    /// Создаёт остаток товара с нулевым общим и зарезервированным количеством по типизированному <see cref="ValueObjects.ProductId"/>.
    /// </summary>
    /// <param name="productId">Типизированный идентификатор товара.</param>
    /// <returns>Остаток с нулевым общим и зарезервированным количеством.</returns>
    /// <exception cref="ArgumentException"><paramref name="productId"/> не инициализирован.</exception>
    public static Inventory CreateZero(ProductId productId) => CreateZero(productId.Value);

    /// <summary>
    /// Создаёт остаток товара с нулевым общим и зарезервированным количеством.
    /// </summary>
    /// <param name="productId">Непустой идентификатор товара.</param>
    /// <returns>Остаток с нулевым общим и зарезервированным количеством.</returns>
    /// <exception cref="ArgumentException"><paramref name="productId"/> равен <see cref="Guid.Empty"/>.</exception>
    public static Inventory CreateZero(Guid productId)
    {
        var idResult = ValueObjects.ProductId.Create(productId);
        if (idResult.IsFailure)
        {
            throw new ArgumentException(idResult.Error.Description, nameof(productId));
        }

        return new Inventory(idResult.Value, 0, 0);
    }

    /// <summary>
    /// Восстанавливает агрегат из доверенного снимка без повторного создания событий и без аллокации буфера событий.
    /// </summary>
    /// <param name="state">Доверенный снимок сохранённого состояния агрегата.</param>
    /// <returns>Восстановленный агрегат.</returns>
    /// <exception cref="ArgumentException">Снимок содержит пустой <c>ProductId</c> либо нарушает <c>0 &lt;= Reserved &lt;= Quantity</c>.</exception>
    public static Inventory Reconstitute(InventoryState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var idResult = ValueObjects.ProductId.Create(state.ProductId);
        if (idResult.IsFailure)
        {
            throw new ArgumentException(idResult.Error.Description, nameof(state));
        }

        return new Inventory(idResult.Value, state.Quantity, state.Reserved);
    }

    /// <summary>
    /// Возвращает снимок состояния, необходимый для восстановления агрегата.
    /// </summary>
    /// <returns>Снимок текущих полей; его создание не очищает события.</returns>
    public InventoryState Snapshot() => new(ProductId, Quantity, Reserved);

    /// <summary>
    /// Изменяет общий остаток и создаёт событие с явным временем <paramref name="occurredAtUtc"/>.
    /// Результат не может быть меньше зарезервированного количества и защищён от переполнения <see cref="int"/>.
    /// </summary>
    /// <param name="delta">Изменение количества единиц; отрицательное значение уменьшает остаток.</param>
    /// <param name="occurredAtUtc">Явная метка времени операции в UTC.</param>
    /// <returns>Успех либо доменная ошибка; при отказе состояние агрегата не изменяется.</returns>
    public UnitResult<DomainError> Adjust(int delta, DateTimeOffset occurredAtUtc)
    {
        long nextLong = (long)Quantity + delta;
        if (nextLong > int.MaxValue)
        {
            return UnitResult.Failure(InventoryErrors.QuantityOverflow());
        }

        if (nextLong < Reserved)
        {
            return UnitResult.Failure(InventoryErrors.NegativeStockAdjustment());
        }

        var quantity = (int)nextLong;
        Quantity = quantity;
        eventsBuffer ??= [];
        eventsBuffer.Add(new InventoryAdjusted(ProductId, delta, quantity, Reserved, occurredAtUtc));
        return UnitResult.Success<DomainError>();
    }

    /// <summary>
    /// Увеличивает резерв на валидированное <see cref="PositiveQuantity"/>, не превышающее доступный остаток.
    /// </summary>
    /// <param name="quantity">Положительное количество единиц товара.</param>
    /// <returns>Успех либо доменная ошибка.</returns>
    public UnitResult<DomainError> Reserve(PositiveQuantity quantity) => Reserve(quantity.Value);

    /// <summary>
    /// Увеличивает резерв только при положительном количестве, не превышающем доступный остаток.
    /// </summary>
    /// <param name="quantity">Количество единиц товара.</param>
    /// <returns>Успех либо доменная ошибка; при отказе состояние агрегата не изменяется.</returns>
    public UnitResult<DomainError> Reserve(int quantity)
    {
        var validated = PositiveQuantity.Create(quantity);
        if (validated.IsFailure)
        {
            return UnitResult.Failure(validated.Error);
        }

        if (quantity > Available)
        {
            return UnitResult.Failure(InventoryErrors.InsufficientAvailableStock());
        }

        Reserved = checked(Reserved + quantity);
        return UnitResult.Success<DomainError>();
    }

    /// <summary>
    /// Уменьшает резерв на валидированное <see cref="PositiveQuantity"/>, не превышающее зарезервированное.
    /// </summary>
    /// <param name="quantity">Положительное количество единиц товара.</param>
    /// <returns>Успех либо доменная ошибка.</returns>
    public UnitResult<DomainError> Release(PositiveQuantity quantity) => Release(quantity.Value);

    /// <summary>
    /// Уменьшает резерв на положительное количество, не превышающее уже зарезервированное.
    /// </summary>
    /// <param name="quantity">Количество единиц товара.</param>
    /// <returns>Успех либо доменная ошибка; при отказе состояние агрегата не изменяется.</returns>
    public UnitResult<DomainError> Release(int quantity)
    {
        var validated = PositiveQuantity.Create(quantity);
        if (validated.IsFailure)
        {
            return UnitResult.Failure(validated.Error);
        }

        if (quantity > Reserved)
        {
            return UnitResult.Failure(InventoryErrors.InsufficientAvailableStock());
        }

        Reserved -= quantity;
        return UnitResult.Success<DomainError>();
    }
}
