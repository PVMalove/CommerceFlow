using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace ProductsFlow.Support.Persistence.Postgres;

/// <summary>
/// Параметры подключения микросервиса Support к PostgreSQL (схема <c>support</c>).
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
    /// Строит эффективную строку подключения с фиксированным <c>SearchPath = "support,public"</c>.
    /// </summary>
    /// <returns>Нормализованная строка подключения PostgreSQL.</returns>
    public string BuildEffectiveConnectionString()
    {
        var builder = new NpgsqlConnectionStringBuilder(ConnectionString)
        {
            SearchPath = "support,public"
        };
        return builder.ConnectionString;
    }
}

/// <summary>
/// Модульная регистрация узкого адаптера хранения <c>ProductsFlow.Support.Persistence.Postgres</c>.
/// На Шаге 4 сюда будут перенесены DbContext, SQL-запросы тикетов/сообщений, outbox и миграции.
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
            })
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton<ISupportPostgresReadinessProbe, NpgsqlSupportPostgresReadinessProbe>();
        services.AddSingleton<ISupportPostgresConnectionFactory, NpgsqlSupportPostgresConnectionFactory>();

        return services;
    }
}
