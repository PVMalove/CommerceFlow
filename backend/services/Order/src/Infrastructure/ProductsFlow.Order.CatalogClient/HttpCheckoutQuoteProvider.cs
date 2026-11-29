using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text.Json;
using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Order.Application.Abstractions;
using ProductsFlow.Order.Application.Checkout;

namespace ProductsFlow.Order.CatalogClient;

/// <summary>
/// Получает авторитетную цену Catalog от имени покупателя, проверяя товар и количество в ответе.
/// Поддерживает ограниченный параллельный батчинг позиций корзины без удержания транзакции БД.
/// </summary>
/// <param name="client">Клиент, созданный через <see cref="IHttpClientFactory"/> с ограничением времени и размера ответа.</param>
/// <param name="tokenProvider">Опциональный поставщик делегированного токена (<c>checkout-quote</c>).</param>
public sealed class HttpCheckoutQuoteProvider(
    HttpClient client,
    IOrderCatalogTokenProvider? tokenProvider = null) : ICheckoutQuoteProvider
{
    private const int DefaultMaxBatchConcurrency = 8;

    /// <summary>
    /// Запрашивает quote с отдельным bearer-заголовком и возвращает единый отказ при ошибке Catalog.
    /// </summary>
    /// <param name="productId">Непустой идентификатор товара; пустой идентификатор возвращает отказ без HTTP-запроса.</param>
    /// <param name="quantity">Положительное число единиц; неположительное значение возвращает отказ без HTTP-запроса.</param>
    /// <param name="bearerToken">Непустой токен покупателя без пробельных и управляющих символов; не журналируется.</param>
    /// <param name="cancellationToken">Токен отмены запроса и чтения ответа.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой содержит неотрицательную цену в целых копейках либо <c>CATALOG_UNAVAILABLE</c>. Допустимость цены для заказа проверяет прикладной обработчик.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> отменён вызывающей стороной.</exception>
    /// <remarks>
    /// Принимает snake_case-контракт в корневом JSON-объекте или его поле <c>data</c>.
    /// Все неуспешные HTTP-статусы, таймауты и повреждённые ответы имеют одинаковый исход; автоматические повторы отсутствуют.
    /// </remarks>
    public async Task<Result<long, DomainError>> GetUnitPriceKopecksAsync(Guid productId, int quantity,
        string bearerToken,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (productId == Guid.Empty || quantity <= 0 || !IsValidToken(bearerToken))
        {
            return Result.Failure<long, DomainError>(CheckoutErrors.CatalogUnavailable());
        }

        var effectiveToken = bearerToken;
        if (tokenProvider is not null)
        {
            var tokenResult = await tokenProvider.ResolveCatalogTokenAsync(bearerToken, cancellationToken);
            if (tokenResult.IsFailure)
            {
                return Result.Failure<long, DomainError>(tokenResult.Error);
            }

            effectiveToken = tokenResult.Value;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get,
            FormattableString.Invariant($"/api/v1/products/{productId:D}/quote?quantity={quantity}"));
        try
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", effectiveToken);
        }
        catch (FormatException)
        {
            return Result.Failure<long, DomainError>(CheckoutErrors.CatalogUnavailable());
        }

        try
        {
            // Буферизованный SendAsync распространяет таймаут и предел размера на всё тело ответа.
            using var response = await client.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return Result.Failure<long, DomainError>(CheckoutErrors.CatalogUnavailable());
            }

            await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document =
                await JsonDocument.ParseAsync(body, new JsonDocumentOptions { MaxDepth = 16 }, cancellationToken);
            return ReadPrice(document.RootElement, productId, quantity);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException
                                              or OperationCanceledException)
        {
            return Result.Failure<long, DomainError>(CheckoutErrors.CatalogUnavailable());
        }
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyDictionary<Guid, long>, DomainError>> GetUnitPricesKopecksAsync(
        IReadOnlyList<CheckoutQuoteItem> items,
        string bearerToken,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        cancellationToken.ThrowIfCancellationRequested();

        if (items.Count == 0)
        {
            return Result.Success<IReadOnlyDictionary<Guid, long>, DomainError>(new Dictionary<Guid, long>(0));
        }

        if (!IsValidToken(bearerToken))
        {
            return Result.Failure<IReadOnlyDictionary<Guid, long>, DomainError>(CheckoutErrors.CatalogUnavailable());
        }

        if (items.Count == 1)
        {
            var single = items[0];
            var singleResult = await GetUnitPriceKopecksAsync(
                single.ProductId, single.Quantity, bearerToken, cancellationToken);
            if (singleResult.IsFailure)
            {
                return Result.Failure<IReadOnlyDictionary<Guid, long>, DomainError>(singleResult.Error);
            }

            return Result.Success<IReadOnlyDictionary<Guid, long>, DomainError>(
                new Dictionary<Guid, long>(1) { [single.ProductId] = singleResult.Value });
        }

        var prices = new ConcurrentDictionary<Guid, long>();
        DomainError? firstError = null;

        await Parallel.ForEachAsync(
            items,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Min(DefaultMaxBatchConcurrency, items.Count),
                CancellationToken = cancellationToken
            },
            async (item, token) =>
            {
                if (Volatile.Read(ref firstError) is not null)
                {
                    return;
                }

                var quote = await GetUnitPriceKopecksAsync(item.ProductId, item.Quantity, bearerToken, token);
                if (quote.IsFailure)
                {
                    Interlocked.CompareExchange(ref firstError, quote.Error, null);
                    return;
                }

                prices[item.ProductId] = quote.Value;
            });

        if (firstError is not null)
        {
            return Result.Failure<IReadOnlyDictionary<Guid, long>, DomainError>(firstError);
        }

        return Result.Success<IReadOnlyDictionary<Guid, long>, DomainError>(
            new Dictionary<Guid, long>(prices));
    }

    internal static bool IsValidToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        var span = token.AsSpan();
        for (var index = 0; index < span.Length; index++)
        {
            var character = span[index];
            if (char.IsWhiteSpace(character) || char.IsControl(character))
            {
                return false;
            }
        }

        return true;
    }

    private Result<long, DomainError> ReadPrice(JsonElement body, Guid productId, int quantity)
    {
        if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("data", out var data))
        {
            body = data;
        }

        if (body.ValueKind != JsonValueKind.Object
            || !body.TryGetProperty("product_id", out var product) || product.ValueKind != JsonValueKind.String
            || !product.TryGetGuid(out var responseProduct) || responseProduct != productId
            || !body.TryGetProperty("quantity", out var count) || count.ValueKind != JsonValueKind.Number
            || !count.TryGetInt32(out var responseQuantity) || responseQuantity != quantity
            || !body.TryGetProperty("unit_price_kopecks", out var price) || price.ValueKind != JsonValueKind.Number
            || !price.TryGetInt64(out var kopecks) || kopecks < 0)
        {
            return Result.Failure<long, DomainError>(CheckoutErrors.CatalogUnavailable());
        }

        return Result.Success<long, DomainError>(kopecks);
    }
}
