using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace ProductsFlow.Identity.Persistence.Postgres;

/// <summary>
/// Модульная регистрация параметров подключения, <see cref="NpgsqlDataSource"/>
/// и readiness-пробы PostgreSQL микросервиса Identity.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует <see cref="IdentityPostgresOptions"/> с валидацией на старте (поддерживая как секцию
    /// <c>IdentityPostgres:ConnectionString</c>, так и обратную совместимость с <c>ConnectionStrings:Identity</c>),
    /// пул подключений <see cref="NpgsqlDataSource"/> и <see cref="IdentityPostgresReadinessProbe"/>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <param name="sectionName">Имя секции параметров PostgreSQL.</param>
    /// <param name="configureOptions">Опциональное программное переопределение параметров.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddIdentityPostgresPersistence(
        this IServiceCollection services,
        IConfiguration configuration,
        string sectionName = IdentityPostgresOptions.SectionName,
        Action<IdentityPostgresOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);

        services.AddLogging();
        services.TryAddSingleton(TimeProvider.System);

        var fallbackConnectionString = configuration.GetConnectionString("Identity");
        var fallbackReadOnlyConnectionString = configuration.GetConnectionString("IdentityReadOnly");

        var optionsBuilder = services.AddOptions<IdentityPostgresOptions>()
            .Bind(configuration.GetSection(sectionName))
            .PostConfigure(options =>
            {
                if (string.IsNullOrWhiteSpace(options.ConnectionString)
                    && !string.IsNullOrWhiteSpace(fallbackConnectionString))
                {
                    options.ConnectionString = fallbackConnectionString;
                }

                if (string.IsNullOrWhiteSpace(options.ReadOnlyConnectionString)
                    && !string.IsNullOrWhiteSpace(fallbackReadOnlyConnectionString))
                {
                    options.ReadOnlyConnectionString = fallbackReadOnlyConnectionString;
                }
            })
            .ValidateDataAnnotations()
            .Validate(
                options => !string.IsNullOrWhiteSpace(options.ConnectionString),
                "IdentityPostgres:ConnectionString or ConnectionStrings:Identity must be configured.")
            .ValidateOnStart();

        if (configureOptions is not null)
        {
            optionsBuilder.Configure(configureOptions);
        }

        services.TryAddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IOptionsMonitor<IdentityPostgresOptions>>().CurrentValue;
            return new NpgsqlDataSourceBuilder(options.BuildEffectiveConnectionString()).Build();
        });

        services.TryAddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IOptionsMonitor<IdentityPostgresOptions>>().CurrentValue;
            if (options.HasDedicatedReadReplica)
            {
                return new IdentityReadOnlyDataSource(
                    new NpgsqlDataSourceBuilder(options.BuildEffectiveReadOnlyConnectionString()).Build(),
                    ownsDataSource: true);
            }

            return new IdentityReadOnlyDataSource(
                provider.GetRequiredService<NpgsqlDataSource>(),
                ownsDataSource: false);
        });

        services.TryAddSingleton<IdentityPostgresReadinessProbe>();
        return services;
    }

    /// <summary>
    /// Регистрирует <see cref="NpgsqlDataSource"/> и <see cref="IdentityPostgresReadinessProbe"/> по явной строке подключения.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="connectionString">Строка подключения PostgreSQL Identity.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddIdentityPostgresPersistence(
        this IServiceCollection services,
        string connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.AddLogging();
        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<IdentityPostgresOptions>()
            .Configure(options => options.ConnectionString = connectionString)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.TryAddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IOptionsMonitor<IdentityPostgresOptions>>().CurrentValue;
            return new NpgsqlDataSourceBuilder(options.BuildEffectiveConnectionString()).Build();
        });
        services.TryAddSingleton(provider => new IdentityReadOnlyDataSource(
            provider.GetRequiredService<NpgsqlDataSource>(),
            ownsDataSource: false));
        services.TryAddSingleton<IdentityPostgresReadinessProbe>();
        return services;
    }
}
