using Microsoft.Extensions.Options;

namespace ProductsFlow.Storefront.Host.Api.Http;

/// <summary>
/// Неблокирующий ограничитель одновременных запросов по группам маршрутов BFF:
/// при насыщении немедленно отклоняет лишний трафик (<c>503 upstream_unavailable</c>) без накопления очередей.
/// </summary>
public sealed class BffConcurrencyLimiter : IDisposable
{
    private readonly SemaphoreSlim catalogGate;
    private readonly SemaphoreSlim customerGate;
    private readonly SemaphoreSlim checkoutGate;

    /// <summary>Инициализирует раздельные семафоры по классам маршрутов BFF.</summary>
    public BffConcurrencyLimiter(IOptions<BffApiOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var value = options.Value;
        catalogGate = new SemaphoreSlim(Math.Max(1, value.CatalogMaxConcurrency), Math.Max(1, value.CatalogMaxConcurrency));
        customerGate = new SemaphoreSlim(Math.Max(1, value.CustomerMaxConcurrency), Math.Max(1, value.CustomerMaxConcurrency));
        checkoutGate = new SemaphoreSlim(Math.Max(1, value.CheckoutMaxConcurrency), Math.Max(1, value.CheckoutMaxConcurrency));
    }

    /// <summary>
    /// Пытается немедленно получить слот выполнения для указанного класса маршрутов.
    /// </summary>
    /// <returns>Дескриптор освобождения слота либо <c>null</c> при перегрузке.</returns>
    public IDisposable? TryEnter(BffConcurrencyBucket bucket)
    {
        var gate = bucket switch
        {
            BffConcurrencyBucket.Catalog => catalogGate,
            BffConcurrencyBucket.Customer => customerGate,
            BffConcurrencyBucket.Checkout => checkoutGate,
            _ => customerGate
        };

        return gate.Wait(0) ? new Lease(gate) : null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        catalogGate.Dispose();
        customerGate.Dispose();
        checkoutGate.Dispose();
    }

    private sealed class Lease(SemaphoreSlim gate) : IDisposable
    {
        private int released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) == 0)
            {
                gate.Release();
            }
        }
    }
}
