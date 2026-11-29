namespace ProductsFlow.Storefront.Application.Dtos;

/// <summary>
/// Представление корзины покупателя для чтения с опциональным обогащением (<c>GET /cart</c>).
/// </summary>
/// <param name="CartId">UUID корзины либо <c>null</c> для несозданной корзины.</param>
/// <param name="CartVersion">Непрозрачный UUID версии корзины либо <c>null</c>.</param>
/// <param name="HasLockedLines">Признак наличия заблокированных строк.</param>
/// <param name="Lines">Строки корзины (обогащённые либо базовые).</param>
public sealed record CartReadDto(
    string? CartId,
    string? CartVersion,
    bool HasLockedLines,
    IReadOnlyList<object> Lines);
