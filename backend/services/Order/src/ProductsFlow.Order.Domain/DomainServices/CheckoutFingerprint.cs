using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ProductsFlow.Order.Domain.Entities;

namespace ProductsFlow.Order.Domain.DomainServices;

/// <summary>
/// Канонический отпечаток корзины для проверки повторных запросов оформления.
/// </summary>
public static class CheckoutFingerprint
{
    // Python's json.dumps(..., separators=(",", ":")) over sorted tuples.
    /// <summary>
    /// Вычисляет SHA-256 канонического снимка корзины независимо от порядка строк.
    /// </summary>
    /// <param name="lines">Снимок товарных строк для операции.</param>
    /// <returns>SHA-256 в виде строчной шестнадцатеричной строки.</returns>
    public static string Compute(IEnumerable<CartLine> lines)
    {
        var canonical = lines
            .Select(line => (Id: line.Id.ToString("D"), ProductId: line.ProductId.ToString("D"), line.Quantity))
            .OrderBy(line => line.Id, StringComparer.Ordinal).ThenBy(line => line.ProductId, StringComparer.Ordinal)
            .ThenBy(line => line.Quantity).Select(line => new object[] { line.Id, line.ProductId, line.Quantity });
        var json = JsonSerializer.Serialize(canonical);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }
}
