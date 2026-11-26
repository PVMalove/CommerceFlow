using Microsoft.AspNetCore.Authentication;

namespace ProductsFlow.Identity.Host.Api.Authentication;

/// <summary>Параметры схемы Bearer-аутентификации Identity с проверкой аудитории и доверенных <c>azp</c>.</summary>
public sealed class IdentityBearerOptions : AuthenticationSchemeOptions
{
    /// <summary>Требуемая аудитория (<c>aud</c>) JWT.</summary>
    public string Audience { get; set; } = string.Empty;

    /// <summary>Одиночный доверенный <c>azp</c> (если не задан набор <see cref="AuthorizedParties"/>).</summary>
    public string? AuthorizedParty { get; set; }

    /// <summary>Белый список доверенных <c>azp</c> для обменянного токена.</summary>
    public IReadOnlySet<string>? AuthorizedParties { get; set; }
}
