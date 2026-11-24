using System.Text.Json;
using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Catalog.Domain.DomainEvents;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Messaging;

namespace ProductsFlow.Catalog.Application.OwnerProjection;

/// <summary>
/// Фиксирует inbox и частичную проекцию владельца в одной транзакции до подтверждения RabbitMQ.
/// </summary>
/// <param name="transactions">Фабрика транзакций Catalog.</param>
/// <param name="parser">Проверка контракта Identity.</param>
/// <param name="proof">Подпись протокола деактивации.</param>
public sealed class ApplyIdentityEventHandler(
    ICatalogUnitOfWorkFactory transactions,
    IdentityEventParser parser,
    OwnerBarrierProof? proof = null) : ICommandHandler<ApplyIdentityEventCommand>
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
            var applied = await unit.Owners.ApplyAsync(
                change.Value.UserId,
                change.Value.Role,
                change.Value.IsActive,
                header.Value.MessageId,
                cancellationToken);

            if (change.Value.DeactivationId is { } operationId)
            {
                // A newer activation can win an out-of-order delivery. Never attest an active barrier.
                if (applied || await unit.Owners.LockForWriteAsync(change.Value.UserId, cancellationToken)
                                  is { IsActive: false })
                {
                    var signer = proof ?? throw new InvalidOperationException("Catalog barrier proof key is missing.");
                    var signature = signer.Sign(change.Value.UserId, operationId, header.Value.MessageId);
                    await unit.AppendOutboxAsync(new OwnerWriteBarrierCommitted(
                        change.Value.UserId, operationId, header.Value.MessageId, signature), cancellationToken);
                }
            }
        }

        await unit.CommitAsync(cancellationToken);
        return UnitResult.Success<DomainError>();
    }
}
