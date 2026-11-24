using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.ReadModels.Projections;

/// <summary>
/// Команда асинхронной проекции складских остатков из событий сервиса <c>Inventory</c>
/// в выделенную PostgreSQL Read-Model БД (убирает HTTP/gRPC вызовы к Inventory при чтении карточек).
/// </summary>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="AvailableStock">Доступный остаток на складе.</param>
/// <param name="ReservedStock">Зарезервированный остаток.</param>
/// <param name="InventoryVersion">Монотонная версия события Inventory.</param>
public sealed record ProjectInventoryStockCommand(
    Guid ProductId,
    int AvailableStock,
    int ReservedStock,
    long InventoryVersion) : ICommand;
