using ProductsFlow.Kernel.Domain.Primitives;

namespace ProductsFlow.Catalog.Domain.Enums;

/// <summary>
/// Типизированное перечисление событий жизненного цикла агрегата <c>Product</c> со стабильными именами контракта.
/// </summary>
public sealed class ProductEventType : Enumeration
{
    /// <summary>
    /// Создание нового активного товара (<c>product.created.v2</c>).
    /// </summary>
    public static readonly ProductEventType Created = new(
        1,
        "product.created.v2",
        isInitial: true,
        isTerminal: false,
        publishesToOutbox: true);

    /// <summary>
    /// Импорт исходного состояния legacy-товара без повторной публикации в outbox (<c>product.imported.v1</c>).
    /// </summary>
    public static readonly ProductEventType Imported = new(
        2,
        "product.imported.v1",
        isInitial: true,
        isTerminal: false,
        publishesToOutbox: false);

    /// <summary>
    /// Изменение карточки товара (<c>product.updated.v2</c>).
    /// </summary>
    public static readonly ProductEventType Updated = new(
        3,
        "product.updated.v2",
        isInitial: false,
        isTerminal: false,
        publishesToOutbox: true);

    /// <summary>
    /// Активация ранее скрытого товара (<c>product.activated.v2</c>).
    /// </summary>
    public static readonly ProductEventType Activated = new(
        4,
        "product.activated.v2",
        isInitial: false,
        isTerminal: false,
        publishesToOutbox: true);

    /// <summary>
    /// Деактивация активного товара (<c>product.deactivated.v2</c>).
    /// </summary>
    public static readonly ProductEventType Deactivated = new(
        5,
        "product.deactivated.v2",
        isInitial: false,
        isTerminal: false,
        publishesToOutbox: true);

    /// <summary>
    /// Терминальное удаление товара в виде tombstone (<c>product.deleted.v2</c>).
    /// </summary>
    public static readonly ProductEventType Deleted = new(
        6,
        "product.deleted.v2",
        isInitial: false,
        isTerminal: true,
        publishesToOutbox: true);

    private ProductEventType(
        int id,
        string name,
        bool isInitial,
        bool isTerminal,
        bool publishesToOutbox) : base(id, name)
    {
        IsInitial = isInitial;
        IsTerminal = isTerminal;
        PublishesToOutbox = publishesToOutbox;
    }

    /// <summary>
    /// Признак события, с которого допустимо начинать поток Event Sourcing.
    /// </summary>
    public bool IsInitial
    {
        get;
    }

    /// <summary>
    /// Признак терминального события, после которого мутации агрегата запрещены.
    /// </summary>
    public bool IsTerminal
    {
        get;
    }

    /// <summary>
    /// Признак необходимости публикации события в outbox для внешних потребителей.
    /// </summary>
    public bool PublishesToOutbox
    {
        get;
    }
}
