using System.Net.Http.Headers;
using System.Text.Json;
using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Order.Application.Abstractions;
using ProductsFlow.Order.Application.Checkout;

namespace ProductsFlow.Order.Infrastructure.Catalog;

/// <summary>
/// Получает авторитетную цену Catalog от имени покупателя, проверяя товар и количество в ответе.
/// </summary>
/// <param name="client">Клиент, созданный через <see cref="IHttpClientFactory"/> с ограничением времени и размера ответа.</param>
public sealed class HttpCheckoutQuoteProvider(HttpClient client) : ICheckoutQuoteProvider
{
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
        if (productId == Guid.Empty || quantity <= 0 || string.IsNullOrWhiteSpace(bearerToken)
            || bearerToken.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)))
        {
            return Result.Failure<long, DomainError>(CheckoutErrors.CatalogUnavailable());
        }

        using var request = new HttpRequestMessage(HttpMethod.Get,
            FormattableString.Invariant($"/api/v1/products/{productId:D}/quote?quantity={quantity}"));
        try
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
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
