using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Storefront.Infrastructure;

/// <summary>
/// Параметры внутренних gRPC-клиентов BFF (<c>Catalog</c>, <c>Order</c>, <c>Identity</c>),
/// бюджеты дедлайнов, Circuit Breaker и 5% бюджет повторов только для идемпотентных чтений (<c>bff-spec.md</c> §5).
/// </summary>
public sealed class BffGrpcClientOptions
{
    /// <summary>Имя секции конфигурации gRPC-клиентов BFF.</summary>
    public const string SectionName = "BffGrpc";

    /// <summary>Базовый адрес gRPC-порта Catalog (HTTP/2 h2c, например <c>http://catalog-api:8081</c>).</summary>
    [Required]
    public string CatalogAddress { get; set; } = "http://catalog-api:8081";

    /// <summary>Базовый адрес gRPC-порта Order (HTTP/2 h2c, например <c>http://order-api:8081</c>).</summary>
    [Required]
    public string OrderAddress { get; set; } = "http://order-api:8081";

    /// <summary>Базовый адрес gRPC-порта Identity (HTTP/2 h2c, например <c>http://identity-api:8081</c>).</summary>
    [Required]
    public string IdentityAddress { get; set; } = "http://identity-api:8081";

    /// <summary>Дедлайн RPC для быстрых чтений Catalog/Cart/Order/CheckoutResult (по умолчанию 220 мс).</summary>
    [Range(50, 10_000)]
    public int FastReadRpcTimeoutMs { get; set; } = 220;

    /// <summary>Дедлайн RPC для поиска и чтения профиля Identity (по умолчанию 300 мс).</summary>
    [Range(50, 10_000)]
    public int SearchAndProfileRpcTimeoutMs { get; set; } = 300;

    /// <summary>Дедлайн RPC для котировки, мутаций корзины и отмены заказа (по умолчанию 450 мс).</summary>
    [Range(50, 15_000)]
    public int MutationAndQuoteRpcTimeoutMs { get; set; } = 450;

    /// <summary>Дедлайн RPC для <c>OrderCustomerService.Checkout</c> (по умолчанию 750 мс).</summary>
    [Range(100, 30_000)]
    public int CheckoutRpcTimeoutMs { get; set; } = 750;

    /// <summary>Число последовательных сбоев до размыкания Circuit Breaker отдельной зависимости.</summary>
    [Range(1, 100)]
    public int CircuitBreakerFailureThreshold { get; set; } = 5;

    /// <summary>Длительность паузы Circuit Breaker в секундах.</summary>
    [Range(1, 300)]
    public int CircuitBreakerBreakSeconds { get; set; } = 15;

    /// <summary>Доля допустимых автоповторов на идемпотентных чтениях (по умолчанию 0.05 = 5%).</summary>
    [Range(0.0, 0.5)]
    public double ReadRetryBudgetRatio { get; set; } = 0.05;

    /// <summary>Минимальное число базовых запросов в окне бюджета повторов.</summary>
    [Range(1, 10_000)]
    public int ReadRetryBudgetMinRequests { get; set; } = 20;
}
