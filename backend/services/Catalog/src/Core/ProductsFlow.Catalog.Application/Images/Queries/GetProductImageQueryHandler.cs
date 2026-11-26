using CSharpFunctionalExtensions;
using Microsoft.Extensions.Options;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.Errors;
using ProductsFlow.Catalog.Application.Products;
using ProductsFlow.Catalog.Application.Products.Queries;
using ProductsFlow.Catalog.Domain.Entities;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.Images.Queries;

/// <summary>
/// Возвращает временный подписанный URL изображения после проверки видимости товара через <see cref="GetProductQuery"/>.
/// </summary>
/// <param name="productQueryHandler">Обработчик проверки видимости товара.</param>
/// <param name="transactions">Фабрика транзакций чтения метаданных.</param>
/// <param name="urlBuilder">Узкий генератор подписанных URL (<see cref="ValueTask{TResult}"/>).</param>
/// <param name="storageOptionsMonitor">Горячая конфигурация бакета и TTL ссылки.</param>
public sealed class GetProductImageQueryHandler(
    IQueryHandler<GetProductQuery, ProductView> productQueryHandler,
    ICatalogUnitOfWorkFactory transactions,
    IProductImageUrlBuilder urlBuilder,
    IOptionsMonitor<ProductImageStorageOptions> storageOptionsMonitor)
    : IQueryHandler<GetProductImageQuery, ProductImageView>
{
    /// <inheritdoc />
    public async Task<Result<ProductImageView, DomainError>> Handle(
        GetProductImageQuery query,
        CancellationToken cancellationToken)
    {
        var visible = await productQueryHandler.Handle(
            new GetProductQuery(query.ProductId, query.Actor),
            cancellationToken);
        if (visible.IsFailure)
        {
            return Result.Failure<ProductImageView, DomainError>(visible.Error);
        }

        var productId = ProductId.Create(visible.Value.Id).Value;
        ProductImage? image;
        await using (var unit = await transactions.BeginAsync(cancellationToken: cancellationToken))
        {
            image = await unit.Products.GetProductImageAsync(productId, cancellationToken);
        }

        if (image is null)
        {
            return Result.Failure<ProductImageView, DomainError>(CatalogApplicationErrors.ProductImageNotFound());
        }

        var options = storageOptionsMonitor.CurrentValue;
        var presignedUrl = await urlBuilder.BuildPresignedUrlAsync(
            options.BucketName,
            image.S3Key,
            options.PresignedUrlExpiry,
            cancellationToken);

        return Result.Success<ProductImageView, DomainError>(new ProductImageView(presignedUrl, image.UpdatedAtUtc));
    }
}
