namespace ProductsFlow.Storefront.Application.Dtos;

/// <summary>
/// Денежная сумма в публичном контракте BFF (<c>amount_minor</c> в копейках и валюта <c>RUB</c>).
/// </summary>
/// <param name="AmountMinor">Сумма в минимальных единицах валюты (копейках), от 0 до 9 007 199 254 740 991.</param>
/// <param name="Currency">Код валюты ISO-4217 (<c>RUB</c>).</param>
public sealed record MoneyDto(long AmountMinor, string Currency);
