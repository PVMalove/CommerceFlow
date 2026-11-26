using ProductsFlow.Catalog.Application.Authorization;

namespace ProductsFlow.Catalog.Api.Authentication;

/// <summary>
/// Per-request фича <c>HttpContext.Features</c>, хранящая уже разобранный <see cref="CatalogActor"/>
/// после верификации JWT в <see cref="CatalogBearerHandler"/> (O(1) доступ без повторного парсинга Claims и заголовка Authorization).
/// </summary>
public interface ICatalogActorFeature
{
    /// <summary>
    /// Подтверждённый вызывающий текущего запроса.
    /// </summary>
    CatalogActor Actor
    {
        get;
    }
}

internal sealed class CatalogActorFeature(CatalogActor actor) : ICatalogActorFeature
{
    public CatalogActor Actor
    {
        get;
    } = actor;
}
