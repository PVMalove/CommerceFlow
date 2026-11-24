using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.Images.Commands;

/// <summary>
/// Команда удаления привязанного изображения товара.
/// </summary>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="Actor">Подтверждённый вызывающий.</param>
public sealed record DeleteProductImageCommand(Guid ProductId, CatalogActor Actor) : ICommand;
