using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.Images.Commands;

/// <summary>
/// Команда потоковой загрузки или замены изображения товара.
/// Использует <see cref="Stream"/> вместо <c>byte[]</c> для защиты Large Object Heap (LOH) от файлов размером до 5 МБ.
/// </summary>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="Actor">Подтверждённый вызывающий.</param>
/// <param name="Content">Читаемый поток содержимого изображения.</param>
/// <param name="ContentLengthBytes">Размер изображения в байтах (от 1 до 5 МБ).</param>
/// <param name="ContentType">MIME-тип из белого списка (<c>image/jpeg</c>, <c>image/png</c>, <c>image/webp</c>).</param>
public sealed record UpsertProductImageCommand(
    Guid ProductId,
    CatalogActor Actor,
    Stream Content,
    long ContentLengthBytes,
    string ContentType) : ICommand<ProductImageMutationView>;
