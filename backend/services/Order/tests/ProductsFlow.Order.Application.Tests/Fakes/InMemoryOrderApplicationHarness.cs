using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Order.Application.Abstractions;
using ProductsFlow.Order.Application.Checkout;
using ProductsFlow.Order.Contracts.Sagas;
using CartAggregate = ProductsFlow.Order.Domain.Aggregates.Cart;
using ProductsFlow.Order.Domain.DomainEvents;
using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain.Repositories;
using ProductsFlow.Order.Domain.UnitOfWork;
using ProductsFlow.Order.Domain.ValueObjects;
using OrderAggregate = ProductsFlow.Order.Domain.Aggregates.Order;

namespace ProductsFlow.Order.Application.Tests.Fakes;

/// <summary>
/// Детерминированный in-memory стенд транзакций, репозиториев, outbox и часов для модульных тестов <c>Order.Application</c>.
/// </summary>
internal sealed class InMemoryOrderApplicationHarness
    : ICheckoutUnitOfWorkFactory, ICheckoutTransactionFactory, ICheckoutQuoteProvider
{
    public static readonly DateTimeOffset FixedUtcNow = DateTimeOffset.Parse("2026-03-15T12:00:00Z");

    public Dictionary<Guid, CartAggregate> CartsByUser
    {
        get;
    } = [];

    public Dictionary<Guid, OrderAggregate> OrdersById
    {
        get;
    } = [];

    public Dictionary<(Guid UserId, string Key), IdempotencyKeyRecord> KeysByUserAndKey
    {
        get;
    } = [];

    public List<StartOrderSaga> EnqueuedSagas
    {
        get;
    } = [];

    public List<string> OutboxCommands
    {
        get;
    } = [];

    public List<OrderDomainEvent> PublishedDomainEvents
    {
        get;
    } = [];

    public Dictionary<Guid, long> QuotesByProductId
    {
        get;
    } = [];

    public int BeginCalls
    {
        get;
        private set;
    }

    public int CommitCalls
    {
        get;
        private set;
    }

    public int QuoteCalls
    {
        get;
        private set;
    }

    public int ActiveTransactions
    {
        get;
        private set;
    }

    public int MaxActiveTransactionsDuringQuote
    {
        get;
        private set;
    }

    public bool FailCatalog
    {
        get;
        set;
    }

    public long DefaultQuoteKopecks
    {
        get;
        set;
    } = 1500;

    public TimeProvider Clock
    {
        get;
    } = new FixedTimeProvider(FixedUtcNow);

    public Task<ICheckoutUnitOfWork> BeginAsync(CancellationToken cancellationToken = default)
    {
        BeginCalls++;
        ActiveTransactions++;
        return Task.FromResult<ICheckoutUnitOfWork>(new InMemoryUnitOfWork(this));
    }

    Task<ICheckoutTransaction> ICheckoutTransactionFactory.BeginAsync(CancellationToken cancellationToken)
    {
        BeginCalls++;
        ActiveTransactions++;
        return Task.FromResult<ICheckoutTransaction>(new InMemoryUnitOfWork(this));
    }

    public Task<Result<long, DomainError>> GetUnitPriceKopecksAsync(
        Guid productId,
        int quantity,
        string bearerToken,
        CancellationToken cancellationToken = default)
    {
        QuoteCalls++;
        if (ActiveTransactions > MaxActiveTransactionsDuringQuote)
        {
            MaxActiveTransactionsDuringQuote = ActiveTransactions;
        }

        if (FailCatalog)
        {
            return Task.FromResult(Result.Failure<long, DomainError>(CheckoutErrors.CatalogUnavailable()));
        }

        var price = QuotesByProductId.TryGetValue(productId, out var configured) ? configured : DefaultQuoteKopecks;
        return Task.FromResult(Result.Success<long, DomainError>(price));
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class InMemoryUnitOfWork(InMemoryOrderApplicationHarness owner)
        : ICheckoutUnitOfWork, ICheckoutTransaction
    {
        private readonly Dictionary<Guid, CartAggregate> stagedCarts = [];
        private readonly Dictionary<Guid, OrderAggregate> stagedOrders = [];
        private readonly Dictionary<(Guid, string), IdempotencyKeyRecord> stagedKeys = [];
        private readonly List<StartOrderSaga> stagedSagas = [];
        private readonly List<string> stagedOutbox = [];
        private readonly List<OrderDomainEvent> stagedEvents = [];
        private bool committed;
        private bool disposed;

        public ICartRepository Carts => new CartRepo(owner, stagedCarts);
        public IOrderRepository Orders => new OrderRepo(owner, stagedOrders, stagedEvents);
        public IIdempotencyKeyRepository IdempotencyKeys => new KeyRepo(owner, stagedKeys);
        public ISagaCommandOutboxRepository SagaCommandOutbox => new OutboxRepo(stagedOutbox);

        public Task EnqueueSagaAsync(StartOrderSaga message, CancellationToken cancellationToken = default)
        {
            stagedSagas.Add(message);
            return Task.CompletedTask;
        }

        public Task CommitAsync(CancellationToken cancellationToken = default)
        {
            committed = true;
            owner.CommitCalls++;

            foreach (var (userId, cart) in stagedCarts)
            {
                owner.CartsByUser[userId] = CartAggregate.Reconstitute(cart.Snapshot());
            }

            foreach (var (orderId, order) in stagedOrders)
            {
                owner.OrdersById[orderId] = OrderAggregate.Reconstitute(order.Snapshot());
            }

            foreach (var (key, record) in stagedKeys)
            {
                owner.KeysByUserAndKey[key] = record;
            }

            owner.EnqueuedSagas.AddRange(stagedSagas);
            owner.OutboxCommands.AddRange(stagedOutbox);
            owner.PublishedDomainEvents.AddRange(stagedEvents);
            return Task.CompletedTask;
        }

        public Task RollbackAsync(CancellationToken cancellationToken = default)
        {
            stagedCarts.Clear();
            stagedOrders.Clear();
            stagedKeys.Clear();
            stagedSagas.Clear();
            stagedOutbox.Clear();
            stagedEvents.Clear();
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            if (!disposed)
            {
                disposed = true;
                owner.ActiveTransactions--;
            }

            if (!committed)
            {
                stagedCarts.Clear();
                stagedOrders.Clear();
                stagedKeys.Clear();
                stagedSagas.Clear();
                stagedOutbox.Clear();
                stagedEvents.Clear();
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class CartRepo(InMemoryOrderApplicationHarness owner, Dictionary<Guid, CartAggregate> staged)
        : ICartRepository
    {
        public Task<CartAggregate> GetOrCreateForUserAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            if (staged.TryGetValue(userId, out var existingStaged))
            {
                return Task.FromResult(existingStaged);
            }

            if (owner.CartsByUser.TryGetValue(userId, out var stored))
            {
                var copy = CartAggregate.Reconstitute(stored.Snapshot());
                staged[userId] = copy;
                return Task.FromResult(copy);
            }

            var created = CartAggregate.Create(CartId.NewId(), CustomerId.Create(userId).Value, FixedUtcNow).Value;
            staged[userId] = created;
            return Task.FromResult(created);
        }

        public Task<CartAggregate?> GetForUserAsync(Guid userId, CancellationToken cancellationToken = default) =>
            GetLockedForUserAsync(userId, cancellationToken);

        public Task<CartAggregate?> GetLockedForUserAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            if (staged.TryGetValue(userId, out var existingStaged))
            {
                return Task.FromResult<CartAggregate?>(existingStaged);
            }

            if (owner.CartsByUser.TryGetValue(userId, out var stored))
            {
                var copy = CartAggregate.Reconstitute(stored.Snapshot());
                staged[userId] = copy;
                return Task.FromResult<CartAggregate?>(copy);
            }

            return Task.FromResult<CartAggregate?>(null);
        }

        public Task<CartAggregate?> GetLineOwnerAsync(Guid lineId, CancellationToken cancellationToken = default)
        {
            var found = owner.CartsByUser.Values.FirstOrDefault(cart =>
                cart.Lines.Any(line => line.Id.Value == lineId));
            return found is null
                ? Task.FromResult<CartAggregate?>(null)
                : GetLockedForUserAsync(found.UserId.Value, cancellationToken);
        }

        public Task<CartAggregate?> GetLockedByOrderAsync(Guid orderId, CancellationToken cancellationToken = default)
        {
            var found = owner.CartsByUser.Values.FirstOrDefault(cart =>
                cart.Lines.Any(line => line.LockedByOrderId?.Value == orderId));
            return found is null
                ? Task.FromResult<CartAggregate?>(null)
                : GetLockedForUserAsync(found.UserId.Value, cancellationToken);
        }

        public Task SaveAsync(CartAggregate cart, CancellationToken cancellationToken = default)
        {
            staged[cart.UserId.Value] = cart;
            return Task.CompletedTask;
        }
    }

    private sealed class OrderRepo(
        InMemoryOrderApplicationHarness owner,
        Dictionary<Guid, OrderAggregate> staged,
        List<OrderDomainEvent> stagedEvents) : IOrderRepository
    {
        public Task<OrderAggregate?> GetByIdAsync(Guid orderId, CancellationToken cancellationToken = default) =>
            GetLockedByIdAsync(orderId, cancellationToken);

        public Task<OrderAggregate?> GetLockedByIdAsync(Guid orderId, CancellationToken cancellationToken = default)
        {
            if (staged.TryGetValue(orderId, out var existingStaged))
            {
                return Task.FromResult<OrderAggregate?>(existingStaged);
            }

            if (owner.OrdersById.TryGetValue(orderId, out var stored))
            {
                var copy = OrderAggregate.Reconstitute(stored.Snapshot());
                staged[orderId] = copy;
                return Task.FromResult<OrderAggregate?>(copy);
            }

            return Task.FromResult<OrderAggregate?>(null);
        }

        public Task SaveAsync(OrderAggregate order, CancellationToken cancellationToken = default)
        {
            staged[order.Id.Value] = order;
            stagedEvents.AddRange(order.PullEvents());
            return Task.CompletedTask;
        }
    }

    private sealed class KeyRepo(
        InMemoryOrderApplicationHarness owner,
        Dictionary<(Guid, string), IdempotencyKeyRecord> staged) : IIdempotencyKeyRepository
    {
        public Task<IdempotencyKeyRecord?> GetAsync(Guid userId, string key,
            CancellationToken cancellationToken = default)
        {
            if (staged.TryGetValue((userId, key), out var s))
            {
                return Task.FromResult<IdempotencyKeyRecord?>(s);
            }

            owner.KeysByUserAndKey.TryGetValue((userId, key), out var stored);
            return Task.FromResult(stored);
        }

        public Task SaveAsync(IdempotencyKeyRecord record, CancellationToken cancellationToken = default)
        {
            staged[(record.UserId, record.Key)] = record;
            return Task.CompletedTask;
        }
    }

    private sealed class OutboxRepo(List<string> stagedOutbox) : ISagaCommandOutboxRepository
    {
        public Task EnqueueAsync(Guid orderId, IReadOnlyList<OrderLine> lines,
            CancellationToken cancellationToken = default)
        {
            stagedOutbox.Add($"reserve:{orderId}");
            return Task.CompletedTask;
        }

        public Task EnqueueAuthorizationAsync(Guid orderId, long amountKopecks, string paymentMethodToken,
            CancellationToken cancellationToken = default)
        {
            stagedOutbox.Add($"authorize:{orderId}:{amountKopecks}");
            return Task.CompletedTask;
        }

        public Task EnqueueReleaseAsync(Guid orderId, CancellationToken cancellationToken = default)
        {
            stagedOutbox.Add($"release:{orderId}");
            return Task.CompletedTask;
        }

        public Task EnqueueAllocationAsync(Guid orderId, CancellationToken cancellationToken = default)
        {
            stagedOutbox.Add($"allocate:{orderId}");
            return Task.CompletedTask;
        }

        public Task EnqueueCaptureAsync(Guid orderId, Guid authorizationId,
            CancellationToken cancellationToken = default)
        {
            stagedOutbox.Add($"capture:{orderId}:{authorizationId}");
            return Task.CompletedTask;
        }

        public Task EnqueueVoidAsync(Guid orderId, Guid authorizationId, CancellationToken cancellationToken = default)
        {
            stagedOutbox.Add($"void:{orderId}:{authorizationId}");
            return Task.CompletedTask;
        }
    }
}
