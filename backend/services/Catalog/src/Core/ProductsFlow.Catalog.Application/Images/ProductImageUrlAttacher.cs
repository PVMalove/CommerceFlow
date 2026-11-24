using Microsoft.Extensions.Options;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.Products;
using ProductsFlow.Catalog.Domain.Repositories;
using ProductsFlow.Catalog.Domain.ValueObjects;

namespace ProductsFlow.Catalog.Application.Images;

/// <summary>
/// Батчевый обогатитель страниц товаров временными подписанными URL изображений.
/// Делает один запрос <see cref="IProductImageReader.GetProductImagesByIdsAsync"/> на всю страницу (устраняет N+1)
/// и вызывает <see cref="IProductImageUrlBuilder.BuildPresignedUrlAsync"/> через <see cref="ValueTask{TResult}"/>
/// (0 аллокаций <see cref="Task{TResult}"/> на локальную подпись каждой карточки).
/// </summary>
/// <param name="urlBuilder">Узкий интерфейс генерации подписанных URL.</param>
/// <param name="storageOptionsMonitor">Горячая конфигурация бакета и TTL ссылки (<c>IOptionsMonitor&lt;T&gt;</c>).</param>
public sealed class ProductImageUrlAttacher(
    IProductImageUrlBuilder urlBuilder,
    IOptionsMonitor<ProductImageStorageOptions> storageOptionsMonitor)
{
    /// <summary>
    /// Загружает метаданные картинок одним батчем и добавляет свежие presigned URL к каждому найденному товару.
    /// </summary>
    /// <param name="items">Элементы страницы без заполненного <c>ImageUrl</c>.</param>
    /// <param name="imageReader">Узкий читатель метаданных изображений (ISP).</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Список карточек с заполненными ссылками для товаров, имеющих изображение.</returns>
    public async Task<IReadOnlyList<ProductView>> AttachAsync(
        IReadOnlyList<ProductView> items,
        IProductImageReader imageReader,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(imageReader);

        if (items.Count == 0)
        {
            return items;
        }

        // Читаем снимок конфигурации в локальную переменную на стеке один раз на запрос (защита от частичного hot-reload).
        var options = storageOptionsMonitor.CurrentValue;

        var productIds = new List<ProductId>(items.Count);
        for (var index = 0; index < items.Count; index++)
        {
            var idResult = ProductId.Create(items[index].Id);
            if (idResult.IsSuccess)
            {
                productIds.Add(idResult.Value);
            }
        }

        if (productIds.Count == 0)
        {
            return items;
        }

        var images = await imageReader.GetProductImagesByIdsAsync(productIds, cancellationToken);
        if (images.Count == 0)
        {
            return items;
        }

        var enriched = new ProductView[items.Count];
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            var idResult = ProductId.Create(item.Id);
            if (idResult.IsSuccess && images.TryGetValue(idResult.Value, out var image))
            {
                var url = await urlBuilder.BuildPresignedUrlAsync(
                    options.BucketName,
                    image.S3Key,
                    options.PresignedUrlExpiry,
                    cancellationToken);
                enriched[index] = item with { ImageUrl = url };
            }
            else
            {
                enriched[index] = item;
            }
        }

        return enriched;
    }
}
