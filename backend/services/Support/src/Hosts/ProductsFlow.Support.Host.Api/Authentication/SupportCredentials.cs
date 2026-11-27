using System.Net.Http.Headers;

namespace ProductsFlow.Support.Api.Authentication;

internal static class SupportCredentials
{
    public const string CookieName = "productsflow_support_session";

    public static string? ReadBearer(HttpRequest request)
    {
        var headers = request.Headers.Authorization;
        return headers.Count == 1 && AuthenticationHeaderValue.TryParse(headers[0], out var authorization) &&
               authorization.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase)
            ? authorization.Parameter
            : null;
    }

    public static string? ReadToken(HttpRequest request)
    {
        return request.Headers.ContainsKey("Authorization") ? ReadBearer(request) : request.Cookies[CookieName];
    }
}
