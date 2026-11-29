namespace ProductsFlow.Storefront.Application.Dtos;

/// <summary>
/// Представление корзины покупателя для ответов мутаций (<c>POST/PUT /cart/lines</c>).
/// </summary>
/// <param name="CartId">UUID корзины либо <c>null</c> для несозданной корзины.</param>
/// <param name="CartVersion">Непрозрачный UUID версии корзины либо <c>null</c>.</param>
/// <param name="HasLockedLines">Признак наличия заблокированных строк.</param>
/// <param name="Lines">Строки корзины.</param>
public sealed record CartDto(
    string? CartId,
    string? CartVersion,
    bool HasLockedLines,
    IReadOnlyList<CartLineDto> Lines);
