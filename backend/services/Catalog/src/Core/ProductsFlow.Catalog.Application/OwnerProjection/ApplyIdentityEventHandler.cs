using System.Text.Json;
using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.OwnerProjection;

/// <summary>
/// Фиксирует inbox и частичную проекцию владельца в одной транзакции до подтверждения RabbitMQ.
/// </summary>
/// <param name="transactions">Фабрика транзакций Catalog.</param>
/// <param name="parser">Проверка контракта Identity.</param>
public sealed class ApplyIdentityEventHandler(
    ICatalogUnitOfWorkFactory transactions,
    IdentityEventParser parser) : ICommandHandler<ApplyIdentityEventCommand>
{
    /// <inheritdoc />
    public async Task<UnitResult<DomainError>> Handle(
        ApplyIdentityEventCommand command,
        CancellationToken cancellationToken)
    {
        var message = command.Message;
        var header = parser.Header(message);
        if (header.IsFailure)
        {
            return UnitResult.Failure(header.Error);
        }

        var trace = message.TraceContext.Count > 0 ? JsonSerializer.Serialize(message.TraceContext) : null;
        await using var unit = await transactions.BeginAsync(traceContext: trace, cancellationToken: cancellationToken);
        if (!await unit.IdentityEvents.TryClaimAsync(
                header.Value.MessageId,
                header.Value.EventType,
                trace,
                cancellationToken))
        {
            await unit.CommitAsync(cancellationToken);
            return UnitResult.Success<DomainError>();
        }

        var change = parser.Body(header.Value, message.Body);
        if (change.IsFailure)
        {
            return UnitResult.Failure(change.Error);
        }

        if (change.Value.Role is not null || change.Value.IsActive.HasValue)
        {
            await unit.Owners.ApplyAsync(
                change.Value.UserId,
                change.Value.Role,
                change.Value.IsActive,
                header.Value.MessageId,
                cancellationToken);
        }

        await unit.CommitAsync(cancellationToken);
        return UnitResult.Success<DomainError>();
    }
}
