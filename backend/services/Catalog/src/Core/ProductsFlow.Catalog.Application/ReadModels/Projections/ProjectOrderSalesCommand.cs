using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.ReadModels.Projections;

/// <summary>
/// Команда асинхронной проекции завершённой продажи из события сервиса <c>Order</c>
/// в выделенную PostgreSQL Read-Model БД (счётчик продаж и бестселлеры без HTTP-вызовов к Order).
/// </summary>
/// <param name="ProductId">Идентификатор проданного товара.</param>
/// <param name="SoldDelta">Положительное количество проданных единиц.</param>
/// <param name="SoldAtUtc">Время завершения заказа в UTC.</param>
/// <param name="OrderEventVersion">Монотонная версия события Order для идемпотентности.</param>
public sealed record ProjectOrderSalesCommand(
    Guid ProductId,
    int SoldDelta,
    DateTimeOffset SoldAtUtc,
    long OrderEventVersion) : ICommand;
