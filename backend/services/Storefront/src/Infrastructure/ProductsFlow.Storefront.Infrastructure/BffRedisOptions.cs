using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Storefront.Infrastructure;

/// <summary>
/// Параметры Redis для Web-сессий (шифрование AES-256-GCM) и публичного fail-open кэша витрины.
/// </summary>
public sealed class BffRedisOptions
{
    /// <summary>Имя секции конфигурации Redis в BFF.</summary>
    public const string SectionName = "BffRedis";

    /// <summary>Строка подключения StackExchange.Redis (пустая строка допускается только с подменёнными адаптерами в тестах).</summary>
    public string ConnectionString { get; set; } = "localhost:6379,abortConnect=false";

    /// <summary>Ключ шифрования Web-сессий AES-256-GCM в формате Base64 (32 байта) либо текстовый секрет, нормализуемый через SHA-256.</summary>
    [Required]
    public string SessionEncryptionKey { get; set; } = "dev-only-productsflow-bff-session-encryption-key-v1";

    /// <summary>Идентификатор текущей версии ключа шифрования сессий (для ротации ключей).</summary>
    [Required]
    public string SessionEncryptionKeyVersion { get; set; } = "v1";

    /// <summary>Предыдущие ключи расшифровки сессий (карта <c>keyVersion → key</c>) для бесшовной ротации.</summary>
    public Dictionary<string, string> PreviousSessionEncryptionKeys { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Таймаут синхронных/асинхронных операций Redis в миллисекундах.</summary>
    [Range(20, 5_000)]
    public int OperationTimeoutMs { get; set; } = 150;
}
