using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ProductsFlow.Order.Domain.Entities;

namespace ProductsFlow.Order.Domain.Services;

/// <summary>
/// Доменный сервис вычисления канонического SHA-256 отпечатка корзины для идемпотентной проверки повторных запросов оформления.
/// Не зависит от <c>System.Text.Json</c> и не боксит <see cref="int"/> в <c>object[]</c>, сохраняя байт-в-байт совместимость
/// с Python <c>json.dumps(..., separators=(",", ":"))</c>.
/// </summary>
public static class CheckoutFingerprint
{
    /// <summary>
    /// Вычисляет SHA-256 канонического снимка строк корзины независимо от их исходного порядка.
    /// </summary>
    /// <param name="lines">Снимок товарных строк корзины.</param>
    /// <returns>SHA-256 в виде строчной шестнадцатеричной строки (64 символа).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="lines"/> равен <c>null</c>.</exception>
    public static string Compute(IEnumerable<CartLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);

        var ordered = lines
            .Select(line => (
                Id: line.Id.Value.ToString("D"),
                ProductId: line.ProductId.Value.ToString("D"),
                Quantity: line.Quantity.Value))
            .OrderBy(item => item.Id, StringComparer.Ordinal)
            .ThenBy(item => item.ProductId, StringComparer.Ordinal)
            .ThenBy(item => item.Quantity)
            .ToArray();

        // Оценка длины: ~86 байт на строку вида ["<36>","<36>",123],
        var builder = new StringBuilder(2 + ordered.Length * 90);
        builder.Append('[');
        for (var index = 0; index < ordered.Length; index++)
        {
            if (index > 0)
            {
                builder.Append(',');
            }

            var item = ordered[index];
            builder.Append("[\"");
            builder.Append(item.Id);
            builder.Append("\",\"");
            builder.Append(item.ProductId);
            builder.Append("\",");
            builder.Append(item.Quantity.ToString(CultureInfo.InvariantCulture));
            builder.Append(']');
        }

        builder.Append(']');

        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()), hash);
        return Convert.ToHexStringLower(hash);
    }
}
