using System.Globalization;
using System.Text;

namespace ProductsFlow.Kernel.Platform.Pagination;

/// <summary>
/// Совместимое с исходным сервисом кодирование курсоров и границы размера страницы.
/// </summary>
public static class Pagination
{
    /// <summary>
    /// Размер страницы по умолчанию: 20 элементов.
    /// </summary>
    public const int DefaultPageLimit = 20;

    /// <summary>
    /// Верхняя граница размера страницы: 100 элементов.
    /// </summary>
    public const int MaxPageLimit = 100;

    /// <summary>
    /// Кодирует временную метку и идентификатор в совместимый с исходным сервисом курсор Base64URL.
    /// </summary>
    /// <param name="createdAt">Временная метка создания с часовым поясом.</param>
    /// <param name="id">Идентификатор записи.</param>
    /// <returns>Строка курсора Base64URL, сохраняющая временную метку и идентификатор.</returns>
    public static string EncodeCursor(DateTimeOffset createdAt, Guid id)
    {
        // Python datetime.isoformat emits six fractional digits only when nonzero.
        var timestamp =
            createdAt.ToString(
                createdAt.Ticks % TimeSpan.TicksPerSecond == 0
                    ? "yyyy-MM-dd'T'HH:mm:sszzz"
                    : "yyyy-MM-dd'T'HH:mm:ss.ffffffzzz", CultureInfo.InvariantCulture);
        return Convert.ToBase64String(Encoding.UTF8.GetBytes($"{timestamp}|{id:D}")).Replace('+', '-')
            .Replace('/', '_');
    }

    /// <summary>
    /// Декодирует курсор Base64URL и проверяет временную метку и идентификатор.
    /// </summary>
    /// <param name="token">Строка курсора Base64URL.</param>
    /// <returns>Позиция страницы; некорректный курсор приводит к исключению.</returns>
    /// <exception cref="InvalidCursorException">Курсор содержит некорректный Base64, UTF-8, дату или идентификатор.</exception>
    public static Cursor DecodeCursor(string token)
    {
        try
        {
            var raw = new UTF8Encoding(false, true).GetString(
                Convert.FromBase64String(token.Replace('-', '+').Replace('_', '/')));
            var parts = raw.Split('|');
            if (parts.Length != 2 ||
                !DateTimeOffset.TryParse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.None,
                    out var createdAt) || !Guid.TryParse(parts[1], out var id))
            {
                throw new FormatException();
            }

            return new(createdAt, id);
        }
        catch (Exception ex) when (ex is FormatException or DecoderFallbackException or ArgumentException)
        {
            throw new InvalidCursorException(ex);
        }
    }
}
