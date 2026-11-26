namespace ProductsFlow.Identity.Host.Api.Authentication;

/// <summary>Фича <see cref="HttpContext.Features"/> с проверенным идентификатором субъекта (0 <c>IHttpContextAccessor</c>).</summary>
public interface IIdentityActorFeature
{
    /// <summary>Подтверждённый доменный UUID субъекта (<c>pf_user_id</c>).</summary>
    Guid ActorId { get; }
}
