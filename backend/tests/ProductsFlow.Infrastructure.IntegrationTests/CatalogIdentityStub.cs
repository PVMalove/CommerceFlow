using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Catalog.Application.Errors;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Подменяет только внешний Identity; обработчики, DI и PostgreSQL остаются настоящими.
/// </summary>
internal sealed class CatalogIdentityStub : IIdentityGateway
{
    internal Dictionary<string, IdentityUser> Users { get; } = [];
    internal int Calls { get; private set; }
    internal DomainError? Failure { get; set; }

    /// <inheritdoc />
    public Task<Result<IdentityUser, DomainError>> FetchCurrentUserAsync(string token, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Calls++;
        if (Failure is not null)
        {
            return Task.FromResult(Result.Failure<IdentityUser, DomainError>(Failure));
        }
        return Task.FromResult(Users.TryGetValue(token, out var user)
            ? Result.Success<IdentityUser, DomainError>(user)
            : Result.Failure<IdentityUser, DomainError>(CatalogApplicationErrors.ProductAccessDenied()));
    }
}
