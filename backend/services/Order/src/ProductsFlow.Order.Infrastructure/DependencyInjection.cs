using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using ProductsFlow.Order.Application.Abstractions;
using ProductsFlow.Order.Infrastructure.Catalog;
using ProductsFlow.Order.Domain.Repositories;
using ProductsFlow.Order.Domain.UnitOfWork;
using ProductsFlow.Order.Infrastructure.Outbox;
using ProductsFlow.Order.Infrastructure.Persistence;
using ProductsFlow.Order.Infrastructure.Repositories;
using ProductsFlow.Order.Infrastructure.Transactions;

namespace ProductsFlow.Order.Infrastructure;

/// <summary>
/// Регистрация инфраструктурных зависимостей сервиса и их времени жизни.
/// </summary>
public static class DependencyInjection
{
    /// <summary>
    /// Регистрирует контекст Order, репозитории и фабрику изолированных транзакций.
    /// </summary>
    /// <param name="services">Коллекция регистрируемых зависимостей.</param>
    /// <param name="connectionString">Строка подключения PostgreSQL; не должна попадать в журналы.</param>
    /// <returns>Та же коллекция зависимостей для продолжения регистрации.</returns>
    /// <exception cref="ArgumentNullException">Требуемая строка равна <c>null</c>.</exception>
    /// <exception cref="ArgumentException">Требуемая строка пуста или состоит из пробелов.</exception>
    public static IServiceCollection AddOrderInfrastructure(this IServiceCollection services, string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
        services.AddDbContextFactory<OrderDbContext>((provider, options) =>
            options.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>()));
        services.AddScoped(_ => new OrderTransactionContext());
        services.AddScoped<ICartRepository, PostgresCartRepository>();
        services.AddScoped<IOrderRepository>(provider => new PostgresOrderRepository(
            provider.GetRequiredService<OrderDbContext>(),
            provider.GetRequiredService<OrderTransactionContext>().TraceContext));
        services.AddScoped<IIdempotencyKeyRepository, PostgresIdempotencyKeyRepository>();
        services.AddScoped<ISagaCommandOutboxRepository, PostgresSagaCommandOutboxRepository>();
        services.AddScoped(provider =>
        {
            var context = provider.GetRequiredService<OrderDbContext>();
            var transaction = context.Database.CurrentTransaction ??
                              throw new InvalidOperationException("An active order transaction is required.");
            return new PostgresProcessedMessageRepository((NpgsqlConnection)context.Database.GetDbConnection(),
                (NpgsqlTransaction)transaction.GetDbTransaction());
        });
        services.AddSingleton<PostgresCheckoutUnitOfWorkFactory>();
        services.AddSingleton<ICheckoutUnitOfWorkFactory>(provider =>
            provider.GetRequiredService<PostgresCheckoutUnitOfWorkFactory>());
        services.TryAddSingleton(TimeProvider.System);
        services.AddTransient<PostgresSagaOutboxPublisher>();
        return services;
    }

    /// <summary>
    /// Регистрирует типизированный клиент авторитетных цен Catalog без cookies, редиректов и автоматических повторов.
    /// </summary>
    /// <param name="services">Коллекция зависимостей Order.</param>
    /// <param name="baseAddress">Абсолютный HTTP(S)-адрес Catalog без учётных данных, query и fragment; путь API задаётся от корня сервера.</param>
    /// <param name="timeout">Общий таймаут заголовков и тела; <c>null</c> выбирает пять секунд.</param>
    /// <returns>Построитель клиента для дополнительной настройки транспорта.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="baseAddress"/> равен <c>null</c>.</exception>
    /// <exception cref="ArgumentException"><paramref name="baseAddress"/> не является допустимым HTTP(S)-адресом.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> неположителен либо превышает диапазон <see cref="HttpClient.Timeout"/>.</exception>
    public static IHttpClientBuilder AddOrderCatalogClient(this IServiceCollection services, Uri baseAddress,
        TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(baseAddress);
        if (!baseAddress.IsAbsoluteUri || baseAddress.Scheme is not ("http" or "https") ||
            baseAddress.UserInfo.Length != 0
            || baseAddress.Query.Length != 0 || baseAddress.Fragment.Length != 0)
        {
            throw new ArgumentException(
                "Catalog requires an absolute HTTP(S) address without credentials, query or fragment.",
                nameof(baseAddress));
        }

        var requestTimeout = timeout ?? TimeSpan.FromSeconds(5);
        if (requestTimeout <= TimeSpan.Zero || requestTimeout.TotalMilliseconds > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "Catalog timeout must be positive and finite.");
        }

        return services.AddHttpClient<ICheckoutQuoteProvider, HttpCheckoutQuoteProvider>(client =>
            {
                client.BaseAddress = baseAddress;
                client.Timeout = requestTimeout;
                client.MaxResponseContentBufferSize = 64 * 1024;
                client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            })
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
                { AllowAutoRedirect = false, UseCookies = false })
            .RedactLoggedHeaders(["Authorization", "Cookie", "Set-Cookie"]);
    }
}
