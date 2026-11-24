using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ProductsFlow.Persistence.SqlServer.Configuration;

namespace ProductsFlow.Persistence.SqlServer;

/// <summary>
/// Регистрирует базовые настройки и инфраструктурные примитивы MS SQL Server.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует и валидирует на старте <see cref="SqlServerPersistenceOptions"/> для доступа через <see cref="IOptionsMonitor{TOptions}"/>.
    /// </summary>
    /// <param name="services">Коллекция сервисов DI.</param>
    /// <param name="sectionName">Секция конфигурации параметров SQL Server.</param>
    /// <returns>Та же коллекция сервисов для цепочки регистраций.</returns>
    public static IServiceCollection AddSqlServerPersistence(
        this IServiceCollection services,
        string sectionName = SqlServerPersistenceOptions.SectionName)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);

        // IOptionsMonitor<T> (Singleton): кэширует текущий объект и пересоздаёт его
        // только в момент реального изменения файла/секрета. Идеально для hot-reload без штрафа на каждый запрос.
        services.AddOptions<SqlServerPersistenceOptions>()
            .BindConfiguration(sectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        return services;
    }
}
