using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ProductsFlow.Order.Application.Checkout;

/// <summary>
/// Вычисляет и сверяет версионируемый HMAC-SHA256 отпечаток запроса checkout v2
/// (канонический <c>cart_version</c>, подтверждённая сумма в копейках, валюта, непрозрачный PSP-токен и <c>tenant_id</c>).
/// Исходный PSP-токен никогда не сохраняется и не логируется.
/// </summary>
public static class CheckoutFingerprintV2
{
    /// <summary>
    /// Номер формата отпечатка v2 в столбце <c>idempotency_keys.fingerprint_format</c>.
    /// </summary>
    public const short FormatVersion = 2;

    /// <summary>
    /// Идентификатор версии ключа HMAC по умолчанию.
    /// </summary>
    public const string DefaultKeyVersion = "v1";

    private static readonly byte[] DefaultHmacKey =
        SHA256.HashData(Encoding.UTF8.GetBytes("productsflow.order.checkout.fingerprint.v2.default"));

    /// <summary>
    /// Вычисляет HMAC-SHA256 отпечаток v2 в шестнадцатеричном нижнем регистре.
    /// </summary>
    /// <param name="cartVersion">Канонический UUID версии корзины.</param>
    /// <param name="expectedTotalKopecks">Подтверждённая сумма заказа в копейках.</param>
    /// <param name="currency">Валюта суммы (<c>RUB</c>).</param>
    /// <param name="paymentMethodToken">Непрозрачный токен PSP.</param>
    /// <param name="tenantId">Подтверждённый контекст витрины либо <c>null</c>.</param>
    /// <param name="hmacKey">Ключ HMAC либо <c>null</c> для ключа по умолчанию.</param>
    /// <returns>Hex-строка HMAC-SHA256.</returns>
    public static string Compute(
        Guid cartVersion,
        long expectedTotalKopecks,
        string currency,
        string paymentMethodToken,
        string? tenantId = null,
        byte[]? hmacKey = null)
    {
        var key = hmacKey is { Length: > 0 } ? hmacKey : DefaultHmacKey;
        var canonical = string.Create(
            CultureInfo.InvariantCulture,
            $"v2|{cartVersion:D}|{expectedTotalKopecks}|{currency.Trim().ToUpperInvariant()}|{paymentMethodToken}|{tenantId ?? string.Empty}");
        var mac = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexStringLower(mac);
    }

    /// <summary>
    /// Сравнивает два отпечатка за константное время.
    /// </summary>
    /// <param name="expected">Ожидаемый сохранённый отпечаток.</param>
    /// <param name="actual">Вычисленный отпечаток текущего запроса.</param>
    /// <returns><c>true</c>, если отпечатки совпадают.</returns>
    public static bool EqualsConstantTime(string? expected, string? actual)
    {
        if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(actual))
        {
            return false;
        }

        var left = Encoding.UTF8.GetBytes(expected);
        var right = Encoding.UTF8.GetBytes(actual);
        return left.Length == right.Length && CryptographicOperations.FixedTimeEquals(left, right);
    }
}
