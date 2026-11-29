namespace ProductsFlow.Storefront.Application.Abstractions;

/// <summary>
/// Одноразовая запись OIDC Authorization Code + PKCE S256 на время редиректа входа (<c>state</c> → <c>nonce</c>, <c>code_verifier</c>, <c>return_to</c>).
/// </summary>
/// <param name="State">Одноразовый параметр <c>state</c>.</param>
/// <param name="Nonce">Одноразовый <c>nonce</c> для проверки <c>id_token</c>.</param>
/// <param name="CodeVerifier">PKCE <c>code_verifier</c> (S256).</param>
/// <param name="ReturnTo">Проверенный относительный путь возврата в Web-приложении.</param>
/// <param name="CreatedAtUtc">Время создания записи в UTC.</param>
public sealed record BffOidcStateRecord(
    string State,
    string Nonce,
    string CodeVerifier,
    string ReturnTo,
    DateTimeOffset CreatedAtUtc)
{
    /// <summary>
    /// Возвращает безопасное представление без <c>code_verifier</c>, <c>state</c> и <c>nonce</c>.
    /// </summary>
    public override string ToString() => $"BffOidcStateRecord {{ ReturnTo = {ReturnTo} }}";
}
