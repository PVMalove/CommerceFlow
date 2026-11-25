using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ProductsFlow.Order.Application.Abstractions;
using ProductsFlow.Order.Domain.Repositories;
using ProductsFlow.Order.Infrastructure.Persistence;
using ProductsFlow.Order.Sagas.Persistence;

namespace ProductsFlow.Order.Infrastructure.Checkout;

/// <summary>
/// Создаёт DI-область и общую транзакцию OrderDbContext и OrderSagaDbContext для атомарного старта саги.
/// </summary>
/// <param name="scopes">Фабрика независимых областей оформления.</param>
public sealed class MassTransitCheckoutTransactionFactory(IServiceScopeFactory scopes) : ICheckoutTransactionFactory
{
    /// <summary>
    /// Подключает оба контекста к одному соединению и транзакции, затем разрешает scoped репозитории и outbox publisher.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены открытия транзакции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — транзакция checkout, отменяемая при освобождении без фиксации.</returns>
    /// <exception cref="InvalidOperationException">Контексты настроены на разные базы или scoped зависимости не зарегистрированы.</exception>
    /// <remarks>Контексты должны использовать один сервер, базу и пользователя PostgreSQL. Состояние саги может храниться в отдельной схеме той же базы.</remarks>
    public async Task<ICheckoutTransaction> BeginAsync(CancellationToken cancellationToken = default)
    {
        var scope = scopes.CreateAsyncScope();
        try
        {
            var services = scope.ServiceProvider;
            var orders = services.GetRequiredService<OrderDbContext>();
            var sagas = services.GetRequiredService<OrderSagaDbContext>();
            var orderConnection = orders.Database.GetDbConnection();
            var sagaConnection = sagas.Database.GetDbConnection();
            if (!SameDatabase(orderConnection.ConnectionString, sagaConnection.ConnectionString))
            {
                throw new InvalidOperationException(
                    "Order checkout and saga outbox must use the same PostgreSQL database and user.");
            }

            sagas.Database.SetDbConnection(orderConnection, contextOwnsConnection: false);
            var transaction = await orders.Database.BeginTransactionAsync(cancellationToken);
            await sagas.Database.UseTransactionAsync(transaction.GetDbTransaction(), cancellationToken);
            return new MassTransitCheckoutTransaction(scope, transaction, orders, sagas,
                services.GetRequiredService<IPublishEndpoint>(), services.GetRequiredService<ICartRepository>(),
                services.GetRequiredService<IOrderRepository>(),
                services.GetRequiredService<IIdempotencyKeyRepository>());
        }
        catch
        {
            await scope.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Проверяет адрес и область данных без раскрытия строк подключения в диагностике.
    /// </summary>
    /// <param name="first">Настройки базы заказов.</param>
    /// <param name="second">Настройки базы outbox.</param>
    /// <returns><c>true</c>, если совпадают сервер, порт, база и пользователь; иначе <c>false</c>.</returns>
    private static bool SameDatabase(string first, string second)
    {
        var orders = new NpgsqlConnectionStringBuilder(first);
        var sagas = new NpgsqlConnectionStringBuilder(second);
        return string.Equals(orders.Host, sagas.Host, StringComparison.OrdinalIgnoreCase)
               && orders.Port == sagas.Port && orders.Database == sagas.Database && orders.Username == sagas.Username;
    }
}
