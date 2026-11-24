using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Order.Application.Abstractions;
using ProductsFlow.Order.Application.Checkout;

namespace ProductsFlow.Order.Infrastructure.Tests;

/// <summary>
/// Проверяет контракт quote, изоляцию токенов и отказы настоящего HTTP-клиента Catalog.
/// </summary>
public sealed class HttpCheckoutQuoteProviderTests
{
    /// <summary>
    /// Проверяет оба формата ответа и целые цены без преждевременного применения ограничений заказа.
    /// </summary>
    /// <param name="wrapped">Признак конверта <c>data</c>.</param>
    /// <param name="price">Цена единицы в копейках.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после проверки пути, заголовков и цены.</returns>
    [Theory]
    [InlineData(false, 0L)]
    [InlineData(true, 0L)]
    [InlineData(false, 150L)]
    [InlineData(true, 150L)]
    [InlineData(false, long.MaxValue)]
    [InlineData(true, long.MaxValue)]
    public async Task ReadsMatchingQuoteAsync(bool wrapped, long price)
    {
        var product = Guid.NewGuid();
        string? authorization = null;
        string? path = null;
        string? quantity = null;
        await using var server = await CatalogHttpTestHost.StartAsync(async context =>
        {
            authorization = context.Request.Headers.Authorization;
            path = context.Request.Path;
            quantity = context.Request.Query["quantity"];
            var json = FormattableString.Invariant(
                $"{{\"product_id\":\"{product}\",\"quantity\":3,\"unit_price_kopecks\":{price}}}");
            await context.Response.WriteAsync(wrapped ? $"{{\"data\":{json},\"meta\":{{}}}}" : json);
        });
        await using var services = Client(new Uri(server.Address, "/ignored/base/"));
        var result = await services.GetRequiredService<ICheckoutQuoteProvider>()
            .GetUnitPriceKopecksAsync(product, 3, "buyer-token");
        Assert.True(result.IsSuccess);
        Assert.Equal(price, result.Value);
        Assert.Equal("Bearer buyer-token", authorization);
        Assert.Equal($"/api/v1/products/{product:D}/quote", path);
        Assert.Equal("3", quantity);
    }

    /// <summary>
    /// Проверяет единый отказ для HTTP-ошибок и отсутствие автоматических повторов и переходов по редиректу.
    /// </summary>
    /// <param name="status">Ответ Catalog.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после единственного запроса.</returns>
    [Theory]
    [InlineData(301)]
    [InlineData(302)]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(409)]
    [InlineData(422)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(503)]
    public async Task CollapsesHttpFailuresWithoutRedirectOrRetryAsync(int status)
    {
        var calls = 0;
        await using var server = await CatalogHttpTestHost.StartAsync(context =>
        {
            Interlocked.Increment(ref calls);
            context.Response.StatusCode = status;
            context.Response.Headers.Location = "/redirect-target";
            return context.Response.WriteAsync("private-upstream-details");
        });
        await using var services = Client(server.Address);
        var result = await services.GetRequiredService<ICheckoutQuoteProvider>()
            .GetUnitPriceKopecksAsync(Guid.NewGuid(), 1, "private-token");
        Assert.True(result.IsFailure);
        Assert.Equal(CheckoutErrors.CatalogUnavailable(), result.Error);
        Assert.Equal(1, calls);
        Assert.DoesNotContain("private", result.Error.ToString());
    }

    /// <summary>
    /// Проверяет отклонение повреждённых ответов и несовпадающих строк quote.
    /// </summary>
    /// <param name="body">Ответ с шаблоном <c>PRODUCT</c> для запрошенного идентификатора.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается с именованным отказом.</returns>
    [Theory]
    [InlineData("not-json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"data\":null}")]
    [InlineData("{\"data\":[]}")]
    [InlineData("{\"product_id\":\"invalid\",\"quantity\":3,\"unit_price_kopecks\":5}")]
    [InlineData("{\"product_id\":\"00000000-0000-0000-0000-000000000000\",\"quantity\":3,\"unit_price_kopecks\":5}")]
    [InlineData("{\"product_id\":\"PRODUCT\",\"quantity\":4,\"unit_price_kopecks\":5}")]
    [InlineData("{\"product_id\":\"PRODUCT\",\"quantity\":\"3\",\"unit_price_kopecks\":5}")]
    [InlineData("{\"product_id\":\"PRODUCT\",\"quantity\":true,\"unit_price_kopecks\":5}")]
    [InlineData("{\"product_id\":\"PRODUCT\",\"quantity\":3}")]
    [InlineData("{\"product_id\":\"PRODUCT\",\"quantity\":3,\"unit_price_kopecks\":-1}")]
    [InlineData("{\"product_id\":\"PRODUCT\",\"quantity\":3,\"unit_price_kopecks\":1.5}")]
    [InlineData("{\"product_id\":\"PRODUCT\",\"quantity\":3,\"unit_price_kopecks\":\"5\"}")]
    [InlineData("{\"product_id\":\"PRODUCT\",\"quantity\":3,\"unit_price_kopecks\":true}")]
    [InlineData("{\"product_id\":\"PRODUCT\",\"quantity\":3,\"unit_price_kopecks\":9223372036854775808}")]
    public async Task RejectsMalformedOrMismatchedQuoteAsync(string body)
    {
        var product = Guid.NewGuid();
        await using var server = await CatalogHttpTestHost.StartAsync(context =>
            context.Response.WriteAsync(body.Replace("PRODUCT", product.ToString())));
        await using var services = Client(server.Address);
        var result = await services.GetRequiredService<ICheckoutQuoteProvider>()
            .GetUnitPriceKopecksAsync(product, 3, "buyer");
        Assert.True(result.IsFailure);
        Assert.Equal(CheckoutErrors.CatalogUnavailable(), result.Error);
    }

    /// <summary>
    /// Проверяет отсутствие HTTP-запроса для некорректного количества или токена.
    /// </summary>
    /// <param name="quantity">Количество для проверки.</param>
    /// <param name="token">Токен покупателя либо <c>null</c>.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается без обращения к серверу.</returns>
    [Theory]
    [InlineData(0, "buyer")]
    [InlineData(-1, "buyer")]
    [InlineData(1, null)]
    [InlineData(1, "")]
    [InlineData(1, " ")]
    [InlineData(1, "buyer token")]
    [InlineData(1, "buyer\r\nInjected: true")]
    public async Task RejectsInvalidRequestWithoutHttpAsync(int quantity, string? token)
    {
        var calls = 0;
        await using var server = await CatalogHttpTestHost.StartAsync(context =>
        {
            Interlocked.Increment(ref calls);
            return Task.CompletedTask;
        });
        await using var services = Client(server.Address);
        var result = await services.GetRequiredService<ICheckoutQuoteProvider>()
            .GetUnitPriceKopecksAsync(Guid.NewGuid(), quantity, token!);
        Assert.True(result.IsFailure);
        Assert.Equal(0, calls);
    }

    /// <summary>
    /// Проверяет предел ответа 64 КБ независимо от наличия Content-Length.
    /// </summary>
    /// <param name="chunked">Признак передачи тела без заранее указанной длины.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается безопасным отказом.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BoundsResponseBodyAsync(bool chunked)
    {
        await using var server = await CatalogHttpTestHost.StartAsync(async context =>
        {
            if (!chunked)
            {
                context.Response.ContentLength = 70 * 1024;
            }

            await context.Response.StartAsync();
            await context.Response.WriteAsync(new string('x', 70 * 1024));
        });
        await using var services = Client(server.Address);
        var result = await services.GetRequiredService<ICheckoutQuoteProvider>()
            .GetUnitPriceKopecksAsync(Guid.NewGuid(), 1, "buyer");
        Assert.True(result.IsFailure);
        Assert.Equal(CheckoutErrors.CatalogUnavailable(), result.Error);
    }

    /// <summary>
    /// Проверяет таймаут всего ответа, включая тело после получения заголовков.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается именованным отказом по таймауту.</returns>
    [Fact]
    public async Task TimesOutWhileReadingBodyAsync()
    {
        await using var server = await CatalogHttpTestHost.StartAsync(async context =>
        {
            await context.Response.StartAsync();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
            }
        });
        await using var services = Client(server.Address, TimeSpan.FromMilliseconds(150));
        var result = await services.GetRequiredService<ICheckoutQuoteProvider>()
            .GetUnitPriceKopecksAsync(Guid.NewGuid(), 1, "buyer");
        Assert.True(result.IsFailure);
        Assert.Equal(CheckoutErrors.CatalogUnavailable(), result.Error);
    }

    /// <summary>
    /// Проверяет распространение отмены вызывающего вместо ошибки недоступности Catalog.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после отмены активного запроса.</returns>
    [Fact]
    public async Task PreservesCallerCancellationAsync()
    {
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = await CatalogHttpTestHost.StartAsync(async context =>
        {
            arrived.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
            }
        });
        await using var services = Client(server.Address);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var request = services.GetRequiredService<ICheckoutQuoteProvider>()
            .GetUnitPriceKopecksAsync(Guid.NewGuid(), 1, "buyer", cancellation.Token);
        await arrived.Task.WaitAsync(cancellation.Token);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
    }

    /// <summary>
    /// Проверяет изоляцию bearer-токенов одновременных запросов и отключение общих cookies.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после сверки всех токенов.</returns>
    [Fact]
    public async Task IsolatesConcurrentBuyerTokensAndCookiesAsync()
    {
        var seen = new ConcurrentDictionary<Guid, string>();
        var cookies = new ConcurrentQueue<string>();
        await using var server = await CatalogHttpTestHost.StartAsync(async context =>
        {
            var product = Guid.Parse(context.Request.Path.Value!.Split('/')[4]);
            seen[product] = context.Request.Headers.Authorization.ToString();
            cookies.Enqueue(context.Request.Headers.Cookie.ToString());
            context.Response.Headers.SetCookie = "private_session=do-not-forward; Path=/";
            await context.Response.WriteAsJsonAsync(new
                { data = new { product_id = product, quantity = 1, unit_price_kopecks = 100 } });
        });
        await using var services = Client(server.Address);
        var client = services.GetRequiredService<ICheckoutQuoteProvider>();
        var buyers = Enumerable.Range(0, 12).Select(index => (Product: Guid.NewGuid(), Token: $"buyer-{index}"))
            .ToArray();
        var results =
            await Task.WhenAll(buyers.Select(buyer => client.GetUnitPriceKopecksAsync(buyer.Product, 1, buyer.Token)));
        Assert.All(results, result => Assert.True(result.IsSuccess));
        foreach (var buyer in buyers)
        {
            Assert.Equal($"Bearer {buyer.Token}", seen[buyer.Product]);
        }

        var next = await client.GetUnitPriceKopecksAsync(Guid.NewGuid(), 1, "next-buyer");
        Assert.True(next.IsSuccess);
        Assert.All(cookies, value => Assert.Equal("", value));
    }

    /// <summary>
    /// Проверяет отказ конфигурации адреса до создания HTTP-клиента.
    /// </summary>
    /// <param name="address">Некорректный адрес Catalog.</param>
    [Theory]
    [InlineData("/relative")]
    [InlineData("ftp://catalog")]
    [InlineData("http://user:password@catalog")]
    [InlineData("http://catalog?query=value")]
    [InlineData("http://catalog#fragment")]
    public void RejectsInvalidBaseAddress(string address)
    {
        Assert.Throws<ArgumentException>(() =>
            new ServiceCollection().AddOrderCatalogClient(new Uri(address, UriKind.RelativeOrAbsolute)));
    }

    /// <summary>
    /// Проверяет отказ неположительного или бесконечного таймаута.
    /// </summary>
    /// <param name="milliseconds">Таймаут в миллисекундах.</param>
    [Theory]
    [InlineData(-1d)]
    [InlineData(0d)]
    [InlineData(2147483648d)]
    public void RejectsInvalidTimeout(double milliseconds)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ServiceCollection().AddOrderCatalogClient(new Uri("http://catalog"),
                TimeSpan.FromMilliseconds(milliseconds)));
    }

    /// <summary>
    /// Проверяет единый отказ при обрыве TCP-соединения сервером.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается безопасной ошибкой без сетевых деталей.</returns>
    [Fact]
    public async Task CollapsesConnectionFailureAsync()
    {
        await using var server = await CatalogHttpTestHost.StartAsync(context =>
        {
            context.Abort();
            return Task.CompletedTask;
        });
        await using var services = Client(server.Address);
        var result = await services.GetRequiredService<ICheckoutQuoteProvider>()
            .GetUnitPriceKopecksAsync(Guid.NewGuid(), 1, "buyer");
        Assert.True(result.IsFailure);
        Assert.Equal(CheckoutErrors.CatalogUnavailable(), result.Error);
    }

    /// <summary>
    /// Проверяет отказ пустого идентификатора без обращения к сети.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается до HTTP-запроса.</returns>
    [Fact]
    public async Task RejectsEmptyProductAsync()
    {
        await using var services = Client(new Uri("http://127.0.0.1:1"));
        var result = await services.GetRequiredService<ICheckoutQuoteProvider>()
            .GetUnitPriceKopecksAsync(Guid.Empty, 1, "buyer");
        Assert.True(result.IsFailure);
        Assert.Equal(CheckoutErrors.CatalogUnavailable(), result.Error);
    }

    private ServiceProvider Client(Uri address, TimeSpan? timeout = null)
    {
        var services = new ServiceCollection();
        services.AddOrderCatalogClient(address, timeout);
        return services.BuildServiceProvider();
    }
}
