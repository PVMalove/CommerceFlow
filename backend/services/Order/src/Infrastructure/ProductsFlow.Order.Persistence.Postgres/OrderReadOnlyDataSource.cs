using Npgsql;

namespace ProductsFlow.Order.Persistence.Postgres;

/// <summary>
/// Источник соединений PostgreSQL для read-only запросов Order (read-replica либо fallback на primary).
/// </summary>
public sealed class OrderReadOnlyDataSource : IDisposable, IAsyncDisposable
{
    private readonly bool ownsDataSource;

    /// <summary>
    /// Инициализирует обёртку поверх <see cref="NpgsqlDataSource"/>.
    /// </summary>
    /// <param name="dataSource">Пул соединений для read-only запросов.</param>
    /// <param name="ownsDataSource"><c>true</c>, если пул выделен специально под read-replica.</param>
    public OrderReadOnlyDataSource(NpgsqlDataSource dataSource, bool ownsDataSource)
    {
        DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
        this.ownsDataSource = ownsDataSource;
    }

    /// <summary>
    /// Активный <see cref="NpgsqlDataSource"/> для read-only операций Order.
    /// </summary>
    public NpgsqlDataSource DataSource { get; }

    /// <summary>
    /// <c>true</c>, если используется выделенный пул read-replica; <c>false</c> при fallback на primary.
    /// </summary>
    public bool UsesDedicatedReplica => this.ownsDataSource;

    /// <inheritdoc />
    public void Dispose()
    {
        if (this.ownsDataSource)
        {
            DataSource.Dispose();
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() =>
        this.ownsDataSource ? DataSource.DisposeAsync() : ValueTask.CompletedTask;
}
