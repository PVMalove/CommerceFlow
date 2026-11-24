using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Payment.Domain.Repositories;
using ProductsFlow.Payment.Domain.UnitOfWork;
using ProductsFlow.Payment.Infrastructure.Persistence;
using ProductsFlow.Payment.Infrastructure.Repositories;
using ProductsFlow.Payment.Infrastructure.Transactions;

namespace ProductsFlow.Payment.Infrastructure;

/// <summary>
/// Регистрация инфраструктурных зависимостей сервиса и их времени жизни.
/// </summary>
public static class DependencyInjection
{
    /// <summary>
    /// Регистрирует контекст Payment и репозитории с отдельной DI-областью на транзакцию.
    /// </summary>
    /// <param name="services">Коллекция регистрируемых зависимостей.</param>
    /// <param name="connectionString">Строка подключения PostgreSQL; не должна попадать в журналы.</param>
    /// <returns>Та же коллекция зависимостей для продолжения регистрации.</returns>
    /// <exception cref="ArgumentNullException">Требуемая строка равна <c>null</c>.</exception>
    /// <exception cref="ArgumentException">Требуемая строка пуста или состоит из пробелов.</exception>
    public static IServiceCollection AddPaymentInfrastructure(this IServiceCollection services, string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        services.AddDbContext<PaymentDbContext>(options => options.UseNpgsql(connectionString));
        services.AddScoped<IPaymentAuthorizationRepository, PostgresPaymentAuthorizationRepository>();
        services.AddSingleton<IPaymentUnitOfWorkFactory, PostgresPaymentUnitOfWorkFactory>();
        return services;
    }
}
