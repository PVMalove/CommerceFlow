using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Domain.Aggregates;
using ProductsFlow.Catalog.Domain.Entities;
using ProductsFlow.Catalog.Domain.Specifications;
using ProductsFlow.Catalog.Domain.Snapshots;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Catalog.Domain.Repositories;

/// <summary>
/// Чистый Event-Sourcing репозиторий товаров и метаданных изображений.
/// Наследует узкий <see cref="IProductImageReader"/> для чтения метаданных картинок;
/// все доменные операции выполняются на агрегате <see cref="Product"/> в Application-слое.
/// </summary>
public interface IProductRepository : IProductImageReader
{
    /// <summary>
    /// Восстанавливает агрегат товара из потока событий по идентификатору.
    /// </summary>
    /// <param name="productId">Строго типизированный идентификатор товара.</param>
    /// <param name="forUpdate">Признак пессимистичной блокировки строки витрины и головы потока в текущей транзакции.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Восстановленный активный/неактивный агрегат либо <c>null</c>, если товар отсутствует или удалён.</returns>
    Task<Product?> GetByIdAsync(
        ProductId productId,
        bool forUpdate = false,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Читает текущий снимок товара для запросов без блокировки и повторного применения событий.
    /// </summary>
    /// <param name="productId">Идентификатор товара.</param>
    /// <param name="cancellationToken">Токен отмены запроса.</param>
    /// <returns>Текущий снимок либо <c>null</c> для отсутствующего товара.</returns>
    async Task<ProductState?> GetSnapshotAsync(ProductId productId, CancellationToken cancellationToken = default) =>
        (await GetByIdAsync(productId, cancellationToken: cancellationToken))?.Snapshot();

    /// <summary>
    /// Пакетно читает текущие снимки товаров по списку идентификаторов одним запросом (<c>WHERE id IN (...)</c>)
    /// без N+1 обращений к БД и повторного применения событий.
    /// </summary>
    /// <param name="productIds">Коллекция идентификаторов товаров.</param>
    /// <param name="cancellationToken">Токен отмены запроса.</param>
    /// <returns>Словарь найденных снимков по идентификатору товара.</returns>
    async Task<IReadOnlyDictionary<Guid, ProductState>> GetSnapshotsBatchAsync(
        IReadOnlyCollection<ProductId> productIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        var result = new Dictionary<Guid, ProductState>(productIds.Count);
        foreach (var productId in productIds)
        {
            if (productId.IsEmpty || result.ContainsKey(productId.Value))
            {
                continue;
            }

            var snapshot = await GetSnapshotAsync(productId, cancellationToken);
            if (snapshot is not null)
            {
                result[productId.Value] = snapshot;
            }
        }

        return result;
    }

    /// <summary>
    /// Сохраняет вновь созданный агрегат товара: записывает начальное событие в event store, строку витрины, аудит и outbox.
    /// </summary>
    /// <param name="product">Новый агрегат с <see cref="ProductsFlow.Kernel.Domain.Abstractions.EventSourcedAggregate{TId, TEvent}.ExpectedVersion"/> равным <c>0</c>.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Успех либо ошибка конфликта версий хранилища.</returns>
    Task<UnitResult<DomainError>> AddAsync(Product product, CancellationToken cancellationToken = default);

    /// <summary>
    /// Сохраняет накопленные <c>Changes</c> существующего агрегата: обновляет event store с проверкой <c>ExpectedVersion</c>,
    /// синхронную проекцию витрины, журнал аудита и outbox.
    /// </summary>
    /// <param name="product">Агрегат с несохранёнными доменными событиями.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Успех либо ошибка конфликта конкурентного обновления / отсутствия записи.</returns>
    Task<UnitResult<DomainError>> SaveAsync(Product product, CancellationToken cancellationToken = default);

    /// <summary>
    /// Создаёт или заменяет метаданные изображения товара и фиксирует запись аудита от имени инициатора.
    /// </summary>
    /// <param name="image">Проверенная доменная сущность метаданных изображения.</param>
    /// <param name="actorUserId">Идентификатор пользователя, выполняющего операцию.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Сохранённые метаданные изображения.</returns>
    Task<ProductImage> UpsertProductImageAsync(
        ProductImage image,
        OwnerId actorUserId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет метаданные изображения товара и фиксирует запись аудита от имени инициатора.
    /// </summary>
    /// <param name="productId">Идентификатор товара.</param>
    /// <param name="actorUserId">Идентификатор пользователя, выполняющего операцию.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача, завершающаяся после удаления метаданных.</returns>
    Task DeleteProductImageAsync(
        ProductId productId,
        OwnerId actorUserId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Возвращает страницу неизменяемых снимков публичной витрины с фильтрами и курсорной навигацией.
    /// </summary>
    /// <param name="limit">Максимальное количество элементов страницы.</param>
    /// <param name="after">Курсор следующей страницы либо <c>null</c>.</param>
    /// <param name="before">Курсор предыдущей страницы либо <c>null</c>.</param>
    /// <param name="category">Фильтр по категории либо <c>null</c>.</param>
    /// <param name="minPrice">Нижняя граница цены в рублях либо <c>null</c>.</param>
    /// <param name="maxPrice">Верхняя граница цены в рублях либо <c>null</c>.</param>
    /// <param name="sort">Порядок сортировки витрины.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Страница с курсорами навигации.</returns>
    Task<ProductPage> ListAsync(
        int limit,
        CatalogListCursor? after = null,
        CatalogListCursor? before = null,
        string? category = null,
        decimal? minPrice = null,
        decimal? maxPrice = null,
        ProductListSortOption sort = ProductListSortOption.Newest,
        CancellationToken cancellationToken = default);
}
