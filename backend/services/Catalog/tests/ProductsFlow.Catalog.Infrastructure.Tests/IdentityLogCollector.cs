using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace ProductsFlow.Catalog.Infrastructure.Tests;

/// <summary>
/// Собирает сообщения HTTP-клиента для проверки редактирования секретных заголовков.
/// </summary>
internal sealed class IdentityLogCollector : ILoggerProvider
{
    internal ConcurrentQueue<string> Messages
    {
        get;
    } = new();

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName) => new CollectorLogger(Messages);

    /// <inheritdoc />
    public void Dispose()
    {
    }

    private sealed class CollectorLogger(ConcurrentQueue<string> messages) : ILogger
    {
        /// <inheritdoc />
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        /// <inheritdoc />
        public bool IsEnabled(LogLevel logLevel) => true;

        /// <inheritdoc />
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => messages.Enqueue(formatter(state, exception));
    }
}
