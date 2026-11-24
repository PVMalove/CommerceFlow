using System.Net;

namespace ProductsFlow.Catalog.Infrastructure.Tests;

/// <summary>
/// Задерживает тело после успешных заголовков, проверяя общий таймаут HTTP-клиента.
/// </summary>
internal sealed class DelayedIdentityContent : HttpContent
{
    /// <inheritdoc />
    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        throw new NotSupportedException("Use the cancellation-aware overload.");

    /// <inheritdoc />
    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context,
        CancellationToken cancellationToken) =>
        Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

    /// <inheritdoc />
    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }
}
