using Grpc.Net.Client;

namespace ProductsFlow.Storefront.Infrastructure.Grpc;

/// <summary>
/// Фабрика долгоживущих пулированных HTTP/2 gRPC-каналов BFF с поддержкой <c>EnableMultipleHttp2Connections</c>
/// и HTTP/2 keepalive-пингов для предотвращения разрывов idle-соединений.
/// </summary>
public sealed class BffGrpcChannelFactory : IDisposable
{
    private readonly SocketsHttpHandler sharedHandler;
    private readonly List<GrpcChannel> ownedChannels = [];
    private readonly Lock sync = new();
    private bool disposed;

    /// <summary>
    /// Инициализирует общий пул HTTP/2-соединений для внутренних gRPC-каналов.
    /// </summary>
    public BffGrpcChannelFactory()
    {
        sharedHandler = new SocketsHttpHandler
        {
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
            KeepAlivePingDelay = TimeSpan.FromSeconds(30),
            KeepAlivePingTimeout = TimeSpan.FromSeconds(10),
            EnableMultipleHttp2Connections = true,
            ConnectTimeout = TimeSpan.FromSeconds(2)
        };
    }

    /// <summary>
    /// Создаёт и регистрирует пулированный <see cref="GrpcChannel"/> для указанного внутреннего адреса.
    /// </summary>
    /// <param name="address">Абсолютный HTTP/HTTPS адрес gRPC-сервиса.</param>
    /// <returns>Настроенный экземпляр <see cref="GrpcChannel"/>.</returns>
    public GrpcChannel CreateChannel(string address)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(address);
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var channel = GrpcChannel.ForAddress(address, new GrpcChannelOptions
            {
                HttpHandler = sharedHandler,
                DisposeHttpClient = false
            });
            ownedChannels.Add(channel);
            return channel;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (sync)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            foreach (var channel in ownedChannels)
            {
                channel.Dispose();
            }

            ownedChannels.Clear();
        }

        sharedHandler.Dispose();
    }
}
