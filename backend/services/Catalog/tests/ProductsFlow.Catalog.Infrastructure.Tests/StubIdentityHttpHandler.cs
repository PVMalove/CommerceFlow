namespace ProductsFlow.Catalog.Infrastructure.Tests;

/// <summary>
/// Управляет ответом транспорта при проверке реального типизированного HTTP-клиента.
/// </summary>
internal sealed class StubIdentityHttpHandler : HttpMessageHandler
{
    internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> RespondAsync
    {
        get;
        set;
    } =
        (_, _) => throw new InvalidOperationException("The test has not configured an Identity response.");

    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken) =>
        RespondAsync(request, cancellationToken);
}
