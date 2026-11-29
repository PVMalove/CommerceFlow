using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace ProductsFlow.Storefront.Infrastructure.Redis;

/// <summary>
/// Аутентифицированное шифрование Web-сессий и OIDC-состояний для хранения в Redis по алгоритму <c>AES-256-GCM</c>
/// с версионированием ключей для бесшовной ротации.
/// </summary>
public sealed class BffSessionCipher(IOptionsMonitor<BffRedisOptions> optionsMonitor)
{
    private const int NonceSize = 12;
    private const int TagSize = 16;

    /// <summary>
    /// Шифрует полезную нагрузку UTF-8 в формат <c>{keyVersion}:{nonceBase64}:{tagBase64}:{cipherBase64}</c>.
    /// </summary>
    public string Encrypt(string plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);

        var options = optionsMonitor.CurrentValue;
        var key = DeriveKeyBytes(options.SessionEncryptionKey);
        var version = string.IsNullOrWhiteSpace(options.SessionEncryptionKeyVersion)
            ? "v1"
            : options.SessionEncryptionKeyVersion.Trim();

        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var ciphertext = new byte[plainBytes.Length];
        var tag = new byte[TagSize];
        var associatedData = Encoding.UTF8.GetBytes(version);

        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plainBytes, ciphertext, tag, associatedData);

        return string.Join(
            ':',
            version,
            Convert.ToBase64String(nonce),
            Convert.ToBase64String(tag),
            Convert.ToBase64String(ciphertext));
    }

    /// <summary>
    /// Расшифровывает и проверяет аутентичность полезной нагрузки, поддерживая текущий и предыдущие ключи ротации.
    /// </summary>
    public bool TryDecrypt(string payload, out string? plaintext)
    {
        plaintext = null;
        if (string.IsNullOrWhiteSpace(payload))
        {
            return false;
        }

        var parts = payload.Split(':');
        if (parts.Length != 4)
        {
            return false;
        }

        var version = parts[0];
        var options = optionsMonitor.CurrentValue;
        if (!TryResolveKey(options, version, out var key))
        {
            return false;
        }

        try
        {
            var nonce = Convert.FromBase64String(parts[1]);
            var tag = Convert.FromBase64String(parts[2]);
            var ciphertext = Convert.FromBase64String(parts[3]);
            if (nonce.Length != NonceSize || tag.Length != TagSize)
            {
                return false;
            }

            var plainBytes = new byte[ciphertext.Length];
            var associatedData = Encoding.UTF8.GetBytes(version);
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plainBytes, associatedData);
            plaintext = Encoding.UTF8.GetString(plainBytes);
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool TryResolveKey(BffRedisOptions options, string version, out byte[] key)
    {
        var currentVersion = string.IsNullOrWhiteSpace(options.SessionEncryptionKeyVersion)
            ? "v1"
            : options.SessionEncryptionKeyVersion.Trim();
        if (string.Equals(version, currentVersion, StringComparison.Ordinal))
        {
            key = DeriveKeyBytes(options.SessionEncryptionKey);
            return true;
        }

        if (options.PreviousSessionEncryptionKeys.TryGetValue(version, out var previous)
            && !string.IsNullOrWhiteSpace(previous))
        {
            key = DeriveKeyBytes(previous);
            return true;
        }

        key = [];
        return false;
    }

    private static byte[] DeriveKeyBytes(string rawKey)
    {
        if (string.IsNullOrWhiteSpace(rawKey))
        {
            throw new InvalidOperationException("BffRedis:SessionEncryptionKey must not be empty.");
        }

        try
        {
            var decoded = Convert.FromBase64String(rawKey);
            if (decoded.Length == 32)
            {
                return decoded;
            }
        }
        catch (FormatException)
        {
            // Не Base64 — нормализуем к 256-битному ключу через SHA-256.
        }

        return SHA256.HashData(Encoding.UTF8.GetBytes(rawKey));
    }
}
