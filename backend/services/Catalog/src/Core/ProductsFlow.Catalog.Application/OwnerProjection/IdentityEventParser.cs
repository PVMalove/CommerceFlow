using System.Globalization;
using System.Text.Json;
using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Messaging;

namespace ProductsFlow.Catalog.Application.OwnerProjection;

/// <summary>
/// Проверяет контракт Python/C# Identity, включая совместимые имена <c>id</c> и <c>new_role</c>.
/// Защищён лимитом тела 64 КБ и <c>MaxDepth = 16</c> от DoS-сообщений.
/// </summary>
public sealed class IdentityEventParser
{
    private const int MaxPayloadBytes = 64 * 1024;
    private const string DefaultUserRole = "user";

    /// <summary>
    /// Проверяет метаданные до открытия транзакции и чтения тела.
    /// </summary>
    /// <param name="message">Входящая доставка с нормализованным типом события.</param>
    /// <returns>Проверенные метаданные либо безопасная ошибка протокола.</returns>
    public Result<IdentityEventHeader, DomainError> Header(IncomingEvent message)
    {
        if (!TryParseKind(message.EventType, out _)
            || !long.TryParse(message.MessageId, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            || id <= 0)
        {
            return Result.Failure<IdentityEventHeader, DomainError>(IdentityEventErrors.InvalidEvent());
        }

        return Result.Success<IdentityEventHeader, DomainError>(new IdentityEventHeader(id, message.EventType));
    }

    /// <summary>
    /// Проверяет частичные поля и применяет семантику типа события к активности владельца.
    /// </summary>
    /// <param name="header">Предварительно проверенный тип события.</param>
    /// <param name="body">JSON-объект не более 64 КБ.</param>
    /// <returns>Изменение владельца либо ошибка без содержимого исходного сообщения.</returns>
    public Result<OwnerProjectionChange, DomainError> Body(IdentityEventHeader header, ReadOnlyMemory<byte> body)
    {
        if (body.Length > MaxPayloadBytes || !TryParseKind(header.EventType, out var kind))
        {
            return Result.Failure<OwnerProjectionChange, DomainError>(IdentityEventErrors.InvalidEvent());
        }

        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Result.Failure<OwnerProjectionChange, DomainError>(IdentityEventErrors.InvalidEvent());
            }

            if (!root.TryGetProperty("user_id", out var id))
            {
                root.TryGetProperty("id", out id);
            }

            if (id.ValueKind != JsonValueKind.String
                || !Guid.TryParse(id.GetString(), out var userId)
                || userId == Guid.Empty)
            {
                return Result.Failure<OwnerProjectionChange, DomainError>(IdentityEventErrors.InvalidEvent());
            }

            if (kind == IdentityEventKind.DeactivationRequested)
            {
                if (!root.TryGetProperty("operation_id", out var operation)
                    || operation.ValueKind != JsonValueKind.String
                    || !operation.TryGetGuid(out var operationId)
                    || operationId == Guid.Empty)
                {
                    return Result.Failure<OwnerProjectionChange, DomainError>(IdentityEventErrors.InvalidEvent());
                }

                return Result.Success<OwnerProjectionChange, DomainError>(
                    new OwnerProjectionChange(userId, null, false) { DeactivationId = operationId });
            }

            if (kind == IdentityEventKind.PasswordChanged)
            {
                return Result.Success<OwnerProjectionChange, DomainError>(
                    new OwnerProjectionChange(userId, null, null));
            }

            if (!root.TryGetProperty("role", out var roleValue))
            {
                root.TryGetProperty("new_role", out roleValue);
            }

            string? role = null;
            if (roleValue.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            {
                if (roleValue.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(roleValue.GetString()))
                {
                    return Result.Failure<OwnerProjectionChange, DomainError>(IdentityEventErrors.InvalidEvent());
                }

                role = roleValue.GetString();
            }

            root.TryGetProperty("is_active", out var activeValue);
            bool? active = null;
            if (activeValue.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            {
                if (activeValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    return Result.Failure<OwnerProjectionChange, DomainError>(IdentityEventErrors.InvalidEvent());
                }

                active = activeValue.GetBoolean();
            }

            switch (kind)
            {
                case IdentityEventKind.Registered:
                    role ??= DefaultUserRole;
                    active ??= true;
                    break;
                case IdentityEventKind.Activated:
                    active = true;
                    break;
                case IdentityEventKind.Deactivated:
                case IdentityEventKind.Deleted:
                    active = false;
                    break;
                case IdentityEventKind.RoleChanged when role is null:
                    return Result.Failure<OwnerProjectionChange, DomainError>(IdentityEventErrors.InvalidEvent());
            }

            return Result.Success<OwnerProjectionChange, DomainError>(new OwnerProjectionChange(userId, role, active));
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return Result.Failure<OwnerProjectionChange, DomainError>(IdentityEventErrors.InvalidEvent());
        }
    }

    /// <summary>
    /// Преобразует wire-имя события Identity в типизированный <see cref="IdentityEventKind"/>.
    /// </summary>
    /// <param name="eventType">Строковое имя события из заголовка AMQP.</param>
    /// <param name="kind">Распознанный вид события.</param>
    /// <returns><c>true</c>, если событие поддерживается проекцией; иначе <c>false</c>.</returns>
    public static bool TryParseKind(string? eventType, out IdentityEventKind kind)
    {
        switch (eventType)
        {
            case "user.registered.v1":
                kind = IdentityEventKind.Registered;
                return true;
            case "user.activated.v1":
                kind = IdentityEventKind.Activated;
                return true;
            case "user.deactivation_requested.v1":
                kind = IdentityEventKind.DeactivationRequested;
                return true;
            case "user.deactivated.v1":
                kind = IdentityEventKind.Deactivated;
                return true;
            case "user.role_changed.v1":
                kind = IdentityEventKind.RoleChanged;
                return true;
            case "user.deleted.v1":
                kind = IdentityEventKind.Deleted;
                return true;
            case "user.password_changed.v1":
                kind = IdentityEventKind.PasswordChanged;
                return true;
            default:
                kind = default;
                return false;
        }
    }
}
