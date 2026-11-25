using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ProductsFlow.Order.Infrastructure.Persistence;
using ProductsFlow.Order.Infrastructure.Persistence.Models;
using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain.Repositories;

namespace ProductsFlow.Order.Infrastructure.Repositories;

/// <summary>
/// Хранение исходящих команд саги в текущей транзакции PostgreSQL.
/// </summary>
/// <param name="context">Контекст EF Core, разделяемый операциями текущей транзакции.</param>
public sealed class PostgresSagaCommandOutboxRepository(OrderDbContext context) : ISagaCommandOutboxRepository
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
        { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <summary>
    /// Записывает команду резервирования строк заказа в текущую транзакцию outbox.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="lines">Снимок товарных строк для операции.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    public Task EnqueueAsync(Guid orderId, IReadOnlyList<OrderLine> lines, CancellationToken ct = default) =>
        AddAsync(orderId, "inventory.reserve.v1",
            new
            {
                OrderId = orderId.ToString(),
                Lines = lines.Select(line => new
                    {
                        ProductId = line.ProductId.Value.ToString(),
                        Quantity = line.Quantity.Value
                    })
                    .ToArray()
            }, ct);

    /// <summary>
    /// Записывает команду авторизации суммы в копейках с токеном PSP в outbox.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="amountKopecks">Сумма авторизации в копейках.</param>
    /// <param name="paymentMethodToken">Токен платёжного провайдера; значение не предназначено для журналирования.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    public Task EnqueueAuthorizationAsync(Guid orderId, long amountKopecks, string paymentMethodToken,
        CancellationToken ct = default) =>
        AddAsync(orderId, "payment.authorize.v1",
            new { Amount = amountKopecks, PaymentMethodToken = paymentMethodToken }, ct);

    /// <summary>
    /// Записывает команду освобождения товаров заказа в outbox.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    public Task EnqueueReleaseAsync(Guid orderId, CancellationToken ct = default) => AddAsync(orderId,
        "inventory.release.v1", new { OrderId = orderId.ToString() }, ct);

    /// <summary>
    /// Записывает команду выделения зарезервированных товаров в текущую транзакцию outbox.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    public Task EnqueueAllocationAsync(Guid orderId, CancellationToken ct = default) => AddAsync(orderId,
        "inventory.allocate.v1", new { OrderId = orderId.ToString() }, ct);

    /// <summary>
    /// Записывает команду списания указанной авторизации в outbox.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="authorizationId">Идентификатор авторизации PSP.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    public Task EnqueueCaptureAsync(Guid orderId, Guid authorizationId, CancellationToken ct = default) =>
        AddAsync(orderId, "payment.capture.v1", new { AuthorizationId = authorizationId.ToString() }, ct);

    /// <summary>
    /// Записывает команду отмены указанной авторизации в outbox.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="authorizationId">Идентификатор авторизации PSP.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    public Task EnqueueVoidAsync(Guid orderId, Guid authorizationId, CancellationToken ct = default) =>
        AddAsync(orderId, "payment.void.v1", new { AuthorizationId = authorizationId.ToString() }, ct);

    private async Task AddAsync(Guid orderId, string commandType, object payload, CancellationToken ct)
    {
        context.RequireTransaction();
        var entry = context.SagaCommands.Add(new SagaCommandRow
        {
            Id = Guid.NewGuid(),
            OrderId = orderId,
            CommandType = commandType,
            Payload = JsonSerializer.Serialize(payload, SerializerOptions)
        });
        try
        {
            await context.SaveChangesAsync(ct);
        }
        finally
        {
            entry.State = EntityState.Detached;
        }
    }
}
