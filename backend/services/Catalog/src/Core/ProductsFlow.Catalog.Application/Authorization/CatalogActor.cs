namespace ProductsFlow.Catalog.Application.Authorization;

/// <summary>
/// Подтверждённый вызывающий Catalog; роль запрашивается у Identity, а токен не включается в строковое представление.
/// </summary>
/// <param name="Id">Идентификатор из проверенного токена, а не из тела HTTP-запроса.</param>
/// <param name="Token">Bearer-токен для Identity; не журналируется.</param>
public sealed record CatalogActor(Guid Id, string Token)
{
    /// <summary>
    /// Возвращает идентификатор вызывающего без содержимого токена.
    /// </summary>
    /// <returns>Название типа и идентификатор вызывающего.</returns>
    public override string ToString() => $"CatalogActor {{ Id = {Id} }}";
}
