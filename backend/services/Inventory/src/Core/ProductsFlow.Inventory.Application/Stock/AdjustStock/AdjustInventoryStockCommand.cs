using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Security;

namespace ProductsFlow.Inventory.Application.Stock.AdjustStock;

/// <summary>
/// Задаёт аудитируемую корректировку остатка подтверждённым администратором.
/// </summary>
/// <param name="Actor">Подтверждённый инициатор с актуальной ролью.</param>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="Delta">Изменение общего количества единиц; может быть отрицательным.</param>
/// <param name="Reason">Непустая причина корректировки для аудита.</param>
public sealed record AdjustInventoryStockCommand(Actor Actor, Guid ProductId, int Delta, string Reason)
    : ICommand<InventoryView>;
