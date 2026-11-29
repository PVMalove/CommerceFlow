using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ProductsFlow.Kernel.Platform.Outbox;

namespace ProductsFlow.Observability.Core.Maintenance;

/// <summary>
/// Регистрация фоновой батчевой очистки (retention/pruning) для воркер-хостов ProductsFlow.
/// </summary>
public static class OutboxRetentionExtensions
{
    /// <summary>
    /// Регистрирует <see cref="OutboxRetentionOptions"/> с валидацией на старте
    /// и фоновый сервис <see cref="OutboxRetentionCleanupService"/>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей воркера.</param>
    /// <param name="configuration">Опциональная конфигурация хоста (секция <c>OutboxRetention</c>).</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddOutboxRetentionCleanup(
        this IServiceCollection services,
        IConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);

        var optionsBuilder = services.AddOptions<OutboxRetentionOptions>();
        if (configuration is not null)
        {
            optionsBuilder.Bind(configuration.GetSection(OutboxRetentionOptions.SectionName));
        }

        optionsBuilder.ValidateDataAnnotations().ValidateOnStart();

        services.TryAddSingleton<OutboxRetentionCleanupService>();
        services.AddHostedService(provider => provider.GetRequiredService<OutboxRetentionCleanupService>());
        return services;
    }
}
