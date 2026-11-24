using System.Text.Json;
using Npgsql;
using ProductsFlow.Identity.Infrastructure.Transactions;
using ProductsFlow.Kernel.Platform.Messaging;

namespace ProductsFlow.Identity.Infrastructure.Deactivation;

/// <summary>Применяет доверенное подтверждение Catalog в административной транзакции Identity.</summary>
public sealed class CatalogBarrierConfirmationHandler(NpgsqlDataSource dataSource, OwnerBarrierProof proof)
{
    /// <summary>Завершает совпадающую операцию после проверки подписанного подтверждения.</summary>
    /// <returns>True, если состояние изменилось. Повтор и запоздалое подтверждение возвращают false.</returns>
    public async Task<bool> ApplyConfirmationAsync(IncomingEvent message, CancellationToken cancellationToken = default)
    {
        var (userId, operationId) = ParseConfirmation(message);
        var trace = message.TraceContext.Count > 0 ? JsonSerializer.Serialize(message.TraceContext) : null;
        await using var unit = await PostgresIdentityUnitOfWork.BeginAsync(dataSource, traceContext: trace,
            cancellationToken: cancellationToken);
        var user = await unit.Users.GetForUpdateAsync(userId, cancellationToken);
        if (user is null || !user.ConfirmDeactivation(operationId))
        {
            return false;
        }

        await unit.Users.SaveAsync(user, cancellationToken);
        await unit.CommitAsync(cancellationToken);
        return true;
    }

    private (Guid UserId, Guid OperationId) ParseConfirmation(IncomingEvent message)
    {
        if (message.EventType != OwnerBarrierProof.EventType || message.Body.Length is 0 or > 2048)
        {
            throw new InvalidDataException("Invalid Catalog barrier confirmation.");
        }

        using var document = JsonDocument.Parse(message.Body, new JsonDocumentOptions { MaxDepth = 4 });
        var body = document.RootElement;
        if (body.ValueKind != JsonValueKind.Object
            || !TryReadId(body, "user_id", out var userId)
            || !TryReadId(body, "operation_id", out var operationId)
            || !body.TryGetProperty("identity_version", out var version)
            || version.ValueKind != JsonValueKind.Number || !version.TryGetInt64(out var identityVersion)
            || identityVersion <= 0
            || !body.TryGetProperty("proof", out var signature)
            || signature.ValueKind != JsonValueKind.String
            || !proof.Verify(userId, operationId, identityVersion, signature.GetString()!))
        {
            throw new InvalidDataException("Invalid Catalog barrier confirmation.");
        }

        return (userId, operationId);
    }

    private static bool TryReadId(JsonElement body, string name, out Guid id)
    {
        id = Guid.Empty;
        return body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            && value.TryGetGuid(out id) && id != Guid.Empty;
    }
}
