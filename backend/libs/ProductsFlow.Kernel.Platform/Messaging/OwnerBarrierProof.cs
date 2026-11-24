using System.Buffers.Binary;
using System.Security.Cryptography;

namespace ProductsFlow.Kernel.Platform.Messaging;

/// <summary>Подписывает связь между владельцем, операцией и версией запроса барьера Catalog.</summary>
public sealed class OwnerBarrierProof
{
    /// <summary>Тип подписанного подтверждения в RabbitMQ.</summary>
    public const string EventType = "catalog.owner_write_barrier_committed.v1";

    /// <summary>Долговечная очередь Identity для подтверждений барьера.</summary>
    public const string ConfirmationQueue = "identity.catalog-barrier-events";

    /// <summary>Операция Identity, для которой требуется барьер записи.</summary>
    public const string RequestEventType = "user.deactivation_requested.v1";

    private readonly byte[] key;

    /// <summary>Использует выделенный ключ протокола длиной 32 байта в Base64.</summary>
    public OwnerBarrierProof(string base64Key)
    {
        Span<byte> bytes = stackalloc byte[32];
        try
        {
            if (!Convert.TryFromBase64String(base64Key, bytes, out var written) || written != bytes.Length)
            {
                throw new ArgumentException("The Catalog barrier proof key must contain 32 Base64-encoded bytes.",
                    nameof(base64Key));
            }

            this.key = bytes.ToArray();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    /// <summary>Формирует подпись события в Base64.</summary>
    public string Sign(Guid userId, Guid operationId, long identityVersion)
    {
        Span<byte> signature = stackalloc byte[32];
        Compute(userId, operationId, identityVersion, signature);
        return Convert.ToBase64String(signature);
    }

    /// <summary>Проверяет подпись с сравнением фиксированного времени.</summary>
    public bool Verify(Guid userId, Guid operationId, long identityVersion, string signature)
    {
        Span<byte> received = stackalloc byte[32];
        if (signature.Length != 44 ||
            !Convert.TryFromBase64String(signature, received, out var written) || written != received.Length)
        {
            return false;
        }

        Span<byte> expected = stackalloc byte[32];
        Compute(userId, operationId, identityVersion, expected);
        return CryptographicOperations.FixedTimeEquals(received, expected);
    }

    private void Compute(Guid userId, Guid operationId, long identityVersion, Span<byte> signature)
    {
        ReadOnlySpan<byte> purpose = "productsflow/catalog/owner-write-barrier/v1"u8;
        Span<byte> signed = stackalloc byte[purpose.Length + 40];
        purpose.CopyTo(signed);
        var fields = signed[purpose.Length..];
        userId.TryWriteBytes(fields, bigEndian: true, out _);
        operationId.TryWriteBytes(fields[16..], bigEndian: true, out _);
        BinaryPrimitives.WriteInt64BigEndian(fields[32..], identityVersion);
        HMACSHA256.HashData(this.key, signed, signature);
    }
}
