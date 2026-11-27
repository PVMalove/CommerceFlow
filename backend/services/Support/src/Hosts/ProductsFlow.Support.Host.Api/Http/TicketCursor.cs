using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using ProductsFlow.Support.Application.Tickets;
using ProductsFlow.Support.Domain.Specifications;

namespace ProductsFlow.Support.Api.Http;

internal static class TicketCursor
{
    public static (TicketPageRequest? Page, IResult? Error) Parse(HttpRequest request)
    {
        var query = request.Query;
        var limit = 20;
        if (query.TryGetValue("limit", out var size) &&
            (!int.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out limit) || limit is < 1 or > 100))
        {
            return (null,
                TicketResponses.PageError(422, "VALIDATION_ERROR", "Число элементов должно быть от 1 до 100"));
        }

        if (query.ContainsKey("after") && query.ContainsKey("before"))
        {
            return (null, TicketResponses.PageError(400, "TICKET_LIST_CURSOR_CONFLICT",
                "Нельзя одновременно указать after и before"));
        }

        try
        {
            return (new TicketPageRequest(limit, Decode(query, "after"), Decode(query, "before")), null);
        }
        catch (FormatException)
        {
            return (null,
                TicketResponses.PageError(400, "TICKET_LIST_INVALID_CURSOR", "Некорректный курсор пагинации"));
        }
    }

    public static string? Encode(Cursor? cursor)
    {
        if (cursor is null)
        {
            return null;
        }

        var text = string.Create(CultureInfo.InvariantCulture, $"{cursor.CreatedAt:O}|{cursor.Id:D}");
        var buffer = Encoding.UTF8.GetBytes(text);
        var encoded = WebEncoders.Base64UrlEncode(buffer);
        return encoded.PadRight((encoded.Length + 3) / 4 * 4, '=');
    }

    private static Cursor? Decode(IQueryCollection query, string direction)
    {
        if (!query.TryGetValue(direction, out var value))
        {
            return null;
        }

        if (value.Count != 1 || value[0] is not { Length: > 0 and <= 256 } token)
        {
            throw new FormatException("Invalid pagination cursor.");
        }

        var raw = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(token.TrimEnd('='))).Split('|');
        if (raw.Length != 2 ||
            !DateTimeOffset.TryParse(raw[0], CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time) ||
            !Guid.TryParseExact(raw[1], "D", out var id) || id == Guid.Empty)
        {
            throw new FormatException("Invalid pagination cursor.");
        }

        return new Cursor(time, id);
    }
}
