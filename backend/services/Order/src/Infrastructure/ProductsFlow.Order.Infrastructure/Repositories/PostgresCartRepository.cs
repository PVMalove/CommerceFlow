using Microsoft.EntityFrameworkCore;
using EFCore.PostgresExtensions.Extensions;
using ProductsFlow.Persistence.Postgres.EntityFramework;
using ProductsFlow.Order.Domain.Aggregates;
using ProductsFlow.Order.Domain.Repositories;
using ProductsFlow.Order.Domain.Snapshots;
using ProductsFlow.Order.Domain.ValueObjects;
using ProductsFlow.Order.Infrastructure.Persistence;
using ProductsFlow.Order.Infrastructure.Persistence.Models;

namespace ProductsFlow.Order.Infrastructure.Repositories;

/// <summary>
/// Хранение корзин в текущей транзакции PostgreSQL.
/// </summary>
/// <param name="context">Контекст EF Core, разделяемый операциями текущей транзакции.</param>
public sealed class PostgresCartRepository(OrderDbContext context) : ICartRepository
{
    /// <summary>
    /// Создаёт отсутствующую корзину пользователя и возвращает её под блокировкой.
    /// </summary>
    /// <param name="userId">Идентификатор пользователя.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — существующая или новая корзина под блокировкой текущей транзакции.</returns>
    /// <exception cref="InvalidOperationException">После вставки корзина не найдена либо активная транзакция отсутствует.</exception>
    public async Task<Cart> GetOrCreateForUserAsync(Guid userId, CancellationToken ct = default)
    {
        context.RequireTransaction();
        await PostgresInsert.TryAddAsync(context,
            new CartRow
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                CreatedAt = DateTimeOffset.UtcNow,
                CartVersion = Guid.NewGuid()
            },
            "carts_user_id_key", ct);
        return await GetLockedForUserAsync(userId, ct) ??
               throw new InvalidOperationException("Cart was not found after creation.");
    }

    /// <summary>
    /// Возвращает корзину пользователя без создания отсутствующей корзины.
    /// </summary>
    /// <param name="userId">Идентификатор пользователя.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — найденная запись; <c>null</c>, если подходящая запись отсутствует.</returns>
    public Task<Cart?> GetForUserAsync(Guid userId, CancellationToken ct = default) =>
        LoadAsync(context.Carts.Where(cart => cart.UserId == userId), ct);

    /// <summary>
    /// Возвращает корзину пользователя с блокировкой до завершения транзакции.
    /// </summary>
    /// <param name="userId">Идентификатор пользователя.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — найденная запись; <c>null</c>, если подходящая запись отсутствует.</returns>
    /// <exception cref="InvalidOperationException">Активная транзакция отсутствует; блокировка вне транзакции недопустима.</exception>
    public Task<Cart?> GetLockedForUserAsync(Guid userId, CancellationToken ct = default) =>
        LoadLockedAsync(context.Carts.Where(cart => cart.UserId == userId).ForUpdate(),
            ct);

    /// <summary>
    /// Блокирует корзину, содержащую указанную строку.
    /// </summary>
    /// <param name="lineId">Идентификатор строки корзины.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — найденная запись; <c>null</c>, если подходящая запись отсутствует.</returns>
    /// <exception cref="InvalidOperationException">Активная транзакция отсутствует; блокировка вне транзакции недопустима.</exception>
    public Task<Cart?> GetLineOwnerAsync(Guid lineId, CancellationToken ct = default) =>
        LoadLockedAsync(
            context.Carts.Where(cart => context.CartLines.Any(line => line.Id == lineId && line.CartId == cart.Id))
                .ForUpdate(), ct);

    /// <summary>
    /// Блокирует корзину со строками, закреплёнными за указанным заказом.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — найденная запись; <c>null</c>, если подходящая запись отсутствует.</returns>
    /// <exception cref="InvalidOperationException">Активная транзакция отсутствует; блокировка вне транзакции недопустима.</exception>
    public Task<Cart?> GetLockedByOrderAsync(Guid orderId, CancellationToken ct = default) =>
        LoadLockedAsync(context.Carts.Where(cart => cart.Id == context.CartLines
            .Where(line => line.LockedByOrderId == orderId)
            .Select(line => line.CartId).FirstOrDefault()).ForUpdate(), ct);

    /// <summary>
    /// Сохраняет строки корзины атомарно внутри текущей транзакции; при ошибке восстанавливает состояние до сохранения.
    /// </summary>
    /// <param name="cart">Корзина с изменениями, подготовленными агрегатом.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    /// <exception cref="InvalidOperationException">Активная транзакция отсутствует.</exception>
    public async Task SaveAsync(Cart cart, CancellationToken ct = default)
    {
        var transaction = context.RequireTransaction();
        const string savepoint = "save_cart";
        await transaction.CreateSavepointAsync(savepoint, ct);
        try
        {
            await SaveLinesAsync(cart, ct);
            await transaction.ReleaseSavepointAsync(savepoint, ct);
        }
        catch
        {
            await transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None);
            await transaction.ReleaseSavepointAsync(savepoint, CancellationToken.None);
            throw;
        }
        finally
        {
            foreach (var entry in context.ChangeTracker.Entries<CartLineRow>().ToArray())
            {
                entry.State = EntityState.Detached;
            }
        }
    }

    private async Task SaveLinesAsync(Cart cart, CancellationToken ct)
    {
        var cartId = cart.Id.Value;
        var lines = cart.Snapshot().Lines;
        var ids = lines.Select(line => line.Id.Value).ToArray();
        await context.CartLines.Where(line => line.CartId == cartId && !ids.Contains(line.Id)).ExecuteDeleteAsync(ct);
        var existing = await context.CartLines.Where(line => line.CartId == cartId && ids.Contains(line.Id))
            .ToDictionaryAsync(line => line.Id, ct);
        foreach (var line in lines)
        {
            if (existing.TryGetValue(line.Id.Value, out var row))
            {
                row.Quantity = line.Quantity.Value;
                row.LockedByOrderId = line.LockedByOrderId?.Value;
                row.UnavailableReason = line.UnavailableReason;
            }
            else
            {
                context.CartLines.Add(new CartLineRow
                {
                    Id = line.Id.Value,
                    CartId = cartId,
                    ProductId = line.ProductId.Value,
                    Quantity = line.Quantity.Value,
                    AddedAt = line.AddedAtUtc.ToUniversalTime(),
                    LockedByOrderId = line.LockedByOrderId?.Value,
                    UnavailableReason = line.UnavailableReason
                });
            }
        }

        await context.SaveChangesAsync(ct);
        await context.Carts
            .Where(row => row.Id == cartId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.CartVersion, cart.Version), ct);
    }

    private Task<Cart?> LoadLockedAsync(IQueryable<CartRow> query, CancellationToken ct)
    {
        context.RequireTransaction();
        return LoadAsync(query, ct);
    }

    private async Task<Cart?> LoadAsync(IQueryable<CartRow> query, CancellationToken ct)
    {
        var cart = await query.AsNoTracking().SingleOrDefaultAsync(ct);
        if (cart is null)
        {
            return null;
        }

        var lineRows = await context.CartLines.AsNoTracking().Where(line => line.CartId == cart.Id)
            .OrderBy(line => line.AddedAt).ThenBy(line => line.Id)
            .ToListAsync(ct);
        var lines = lineRows
            .Select(line => new CartLineState(
                CartLineId.Create(line.Id).Value,
                ProductId.Create(line.ProductId).Value,
                LineQuantity.Create(line.Quantity).Value,
                line.AddedAt,
                line.LockedByOrderId is { } lockedOrderId ? OrderId.Create(lockedOrderId).Value : null,
                line.UnavailableReason))
            .ToList();
        return Cart.Reconstitute(new CartState(
            CartId.Create(cart.Id).Value,
            CustomerId.Create(cart.UserId).Value,
            cart.CreatedAt,
            lines,
            cart.CartVersion == Guid.Empty ? cart.Id : cart.CartVersion));
    }
}
