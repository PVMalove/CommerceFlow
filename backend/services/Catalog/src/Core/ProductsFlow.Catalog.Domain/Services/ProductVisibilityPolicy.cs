using ProductsFlow.Catalog.Domain.Aggregates;
using ProductsFlow.Catalog.Domain.Snapshots;
using ProductsFlow.Catalog.Domain.ValueObjects;

namespace ProductsFlow.Catalog.Domain.Services;

/// <summary>
/// Доменная политика видимости карточки товара в каталоге (соответствует ADR 0008 / issue #366).
/// </summary>
public sealed class ProductVisibilityPolicy
{
    /// <summary>
    /// Проверяет базовую видимость товара без учёта статуса владельца:
    /// удалённый товар скрыт от всех; активный товар виден всем; неактивный — только владельцу или администратору.
    /// </summary>
    /// <param name="product">Агрегат товара.</param>
    /// <param name="viewer">Идентификатор и полномочия посетителя.</param>
    /// <returns><c>true</c>, если посетитель имеет право видеть карточку; иначе <c>false</c>.</returns>
    public bool IsVisible(Product product, Viewer viewer)
    {
        ArgumentNullException.ThrowIfNull(product);

        return !product.IsDeleted
               && (viewer.IsAdmin
                   || product.IsActive
                   || (viewer.UserId.HasValue && viewer.UserId.Value == product.OwnerId));
    }

    /// <summary>
    /// Проверяет базовую видимость по неизменяемому снимку товара.
    /// </summary>
    /// <param name="state">Снимок состояния товара.</param>
    /// <param name="viewer">Идентификатор и полномочия посетителя.</param>
    /// <returns><c>true</c>, если посетитель имеет право видеть карточку; иначе <c>false</c>.</returns>
    public bool IsVisible(ProductState state, Viewer viewer)
    {
        ArgumentNullException.ThrowIfNull(state);

        return !state.IsDeleted
               && (viewer.IsAdmin
                   || state.IsActive
                   || (viewer.UserId.HasValue && viewer.UserId.Value == state.OwnerId));
    }

    /// <summary>
    /// Проверяет полную видимость товара на витрине с учётом активности владельца:
    /// владелец и активный администратор видят неудалённый товар независимо от статуса владельца;
    /// публичный посетитель видит товар только если и товар, и его владелец активны.
    /// </summary>
    /// <param name="product">Агрегат товара.</param>
    /// <param name="viewer">Идентификатор и полномочия посетителя.</param>
    /// <param name="ownerIsActive">Признак активности владельца товара в локальной проекции Identity.</param>
    /// <returns><c>true</c>, если карточка доступна посетителю; иначе <c>false</c>.</returns>
    public bool IsVisibleInCatalog(Product product, Viewer viewer, bool ownerIsActive)
    {
        ArgumentNullException.ThrowIfNull(product);

        if (product.IsDeleted)
        {
            return false;
        }

        if (viewer.IsAdmin || (viewer.UserId.HasValue && viewer.UserId.Value == product.OwnerId))
        {
            return true;
        }

        return ownerIsActive && product.IsActive;
    }

    /// <summary>
    /// Проверяет полную видимость снимка товара на витрине с учётом активности владельца.
    /// </summary>
    /// <param name="state">Снимок состояния товара.</param>
    /// <param name="viewer">Идентификатор и полномочия посетителя.</param>
    /// <param name="ownerIsActive">Признак активности владельца товара.</param>
    /// <returns><c>true</c>, если карточка доступна посетителю; иначе <c>false</c>.</returns>
    public bool IsVisibleInCatalog(ProductState state, Viewer viewer, bool ownerIsActive)
    {
        ArgumentNullException.ThrowIfNull(state);

        if (state.IsDeleted)
        {
            return false;
        }

        if (viewer.IsAdmin || (viewer.UserId.HasValue && viewer.UserId.Value == state.OwnerId))
        {
            return true;
        }

        return ownerIsActive && state.IsActive;
    }
}
