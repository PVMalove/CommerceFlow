using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace ProductsFlow.Support.Persistence.Postgres;

/// <summary>
/// Параметры подключения микросервиса Support к PostgreSQL (схема <c>support</c>)
/// с явной конфигурацией пула соединений (<c>MaxPoolSize</c>, <c>MinPoolSize</c>) и таймаута команд.
/// </summary>
public sealed class SupportPostgresOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "SupportPostgres";

    /// <summary>
    /// Строка подключения к PostgreSQL.
    /// </summary>
    [Required]
    public string ConnectionString { get; set; } = string.Empty;

    /// <summary>
    /// Опциональная строка подключения к read-replica PostgreSQL Support для read-only запросов
    /// (доска, история и просмотр тикетов). Если не задана, используется primary <see cref="ConnectionString"/>.
    /// </summary>
    public string? ReadOnlyConnectionString { get; set; }

    /// <summary>
    /// Максимальный размер пула соединений Npgsql (по умолчанию 100).
    /// </summary>
    [Range(1, 500)]
    public int MaxPoolSize { get; set; } = 100;

    /// <summary>
    /// Минимальный размер прогретого пула соединений Npgsql (по умолчанию 5).
    /// </summary>
    [Range(0, 100)]
    public int MinPoolSize { get; set; } = 5;

    /// <summary>
    /// Таймаут выполнения SQL-команд в секундах (по умолчанию 30).
    /// </summary>
    [Range(1, 300)]
    public int CommandTimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// Признак того, что настроена отдельная строка подключения к read-replica.
    /// </summary>
    public bool HasDedicatedReadReplica =>
        !string.IsNullOrWhiteSpace(ReadOnlyConnectionString)
        && !string.Equals(ReadOnlyConnectionString.Trim(), ConnectionString.Trim(), StringComparison.Ordinal);

    /// <summary>
    /// Строит эффективную строку подключения с фиксированным <c>SearchPath = "support,public"</c>,
    /// параметрами пула соединений и таймаутом команд (не перезаписывает значения, явно заданные в строке подключения).
    /// </summary>
    /// <returns>Нормализованная строка подключения PostgreSQL.</returns>
    public string BuildEffectiveConnectionString() => ApplyDefaults(ConnectionString);

    /// <summary>
    /// Строит эффективную строку подключения к read-replica Support (или fallback на primary).
    /// </summary>
    /// <returns>Нормализованная строка подключения PostgreSQL для read-only запросов.</returns>
    public string BuildEffectiveReadOnlyConnectionString() =>
        ApplyDefaults(HasDedicatedReadReplica ? ReadOnlyConnectionString! : ConnectionString);

    private string ApplyDefaults(string rawConnectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(rawConnectionString)
        {
            SearchPath = "support,public"
        };

        if (!builder.ShouldSerialize("Maximum Pool Size"))
        {
            builder.MaxPoolSize = MaxPoolSize;
        }

        if (!builder.ShouldSerialize("Minimum Pool Size"))
        {
            builder.MinPoolSize = Math.Min(MinPoolSize, builder.MaxPoolSize);
        }

        if (!builder.ShouldSerialize("Command Timeout"))
        {
            builder.CommandTimeout = CommandTimeoutSeconds;
        }

        return builder.ConnectionString;
    }
}

/// <summary>
/// Модульная регистрация узкого адаптера хранения <c>ProductsFlow.Support.Persistence.Postgres</c>.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует параметры подключения PostgreSQL для сервиса Support.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddSupportPostgresPersistence(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<SupportPostgresOptions>()
            .Bind(configuration.GetSection(SupportPostgresOptions.SectionName))
            .PostConfigure(options =>
            {
                if (string.IsNullOrWhiteSpace(options.ConnectionString))
                {
                    options.ConnectionString = configuration.GetConnectionString("Support") ?? string.Empty;
                }

                if (string.IsNullOrWhiteSpace(options.ReadOnlyConnectionString))
                {
                    options.ReadOnlyConnectionString = configuration.GetConnectionString("SupportReadOnly");
                }
            })
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ISupportPostgresReadinessProbe, NpgsqlSupportPostgresReadinessProbe>();
        services.AddSingleton<ISupportPostgresConnectionFactory, NpgsqlSupportPostgresConnectionFactory>();
        services.AddSingleton<ISupportTelegramWebhookStore, PostgresSupportTelegramWebhookStore>();

        return services;
    }
}
