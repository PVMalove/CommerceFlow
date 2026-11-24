using ProductsFlow.Catalog.Application.ReadModels;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Kernel.Platform.Pagination;

namespace ProductsFlow.Catalog.Application.Abstractions;

/// <summary>
/// Узкий интерфейс чтения из выделенной CQRS Read-Model БД (PostgreSQL),
/// хранящей денормализованные сборные карточки товаров из 4 микросервисов:
/// <c>Catalog</c> (карточка + фото), <c>Identity</c> (владелец), <c>Inventory</c> (остатки) и <c>Order</c> (продажи).
/// Заменяет межсервисные HTTP-запросы и монолитные SQL-вьюшки одним локальным чтением.
/// </summary>
public interface ICatalogProductCardReader
{
    /// <summary>
    /// Возвращает денормализованную сборную карточку товара по идентификатору за один запрос без HTTP-вызовов в другие сервисы.
    /// </summary>
    /// <param name="productId">Идентификатор товара.</param>
    /// <param name="cancellationToken">Токен отмены чтения.</param>
    /// <returns>Запись сборной карточки либо <c>null</c>, если карточка отсутствует или удалена.</returns>
    Task<CatalogProductCardRecord?> GetByIdAsync(
        ProductId productId,
        CancellationToken cancellationToken = default);

    /// <summary>Читает карточку только в указанном tenant.</summary>
    Task<CatalogProductCardRecord?> GetByIdInTenantAsync(Guid tenantId, ProductId productId,
        CancellationToken cancellationToken) => throw new NotSupportedException();

    /// <summary>
    /// Возвращает страницу сборных карточек витрины с фильтрацией по наличию на складе (<c>Inventory</c>)
    /// и сортировкой, включая популярность по продажам (<c>Order</c>).
    /// </summary>
    /// <param name="criteria">Параметры фильтрации, сортировки и пагинации.</param>
    /// <param name="cancellationToken">Токен отмены чтения.</param>
    /// <returns>Страница денормализованных записей и метаданные курсоров.</returns>
    Task<Page<CatalogProductCardRecord>> ListAsync(
        ProductCardListCriteria criteria,
        CancellationToken cancellationToken = default);
}
