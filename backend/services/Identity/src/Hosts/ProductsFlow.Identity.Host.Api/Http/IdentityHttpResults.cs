using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Http;

namespace ProductsFlow.Identity.Host.Api.Http;

/// <summary>Фабрика HTTP-ответов Identity API поверх единых BFF-конвертов <see cref="ApiResponse{T}"/> и <see cref="ApiErrors"/>.</summary>
public sealed class IdentityHttpResults
{
    /// <summary>Преобразует доменную или прикладную ошибку в HTTP JSON-ответ с корректным кодом статуса.</summary>
    /// <param name="error">Доменная ошибка.</param>
    /// <returns>Результат ASP.NET Core Minimal API.</returns>
    public IResult FromDomainError(DomainError error) =>
        Results.Json(ApiErrors.FromDomain(error), statusCode: ApiErrors.StatusCode(error.Type));
}
