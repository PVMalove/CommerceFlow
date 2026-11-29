using Npgsql;

namespace ProductsFlow.Identity.Persistence.Postgres;

/// <summary>
/// Источник соединений PostgreSQL для read-only запросов Identity (read-replica либо fallback на primary).
/// </summary>
public sealed class IdentityReadOnlyDataSource : IDisposable, IAsyncDisposable
{
    private readonly bool ownsDataSource;

    /// <summary>
    /// Инициализирует обёртку поверх <see cref="NpgsqlDataSource"/>.
    /// </summary>
    /// <param name="dataSource">Пул соединений для read-only операций.</param>
    /// <param name="ownsDataSource"><c>true</c>, если пул выделен специально под read-replica и должен освобождаться здесь.</param>
    public IdentityReadOnlyDataSource(NpgsqlDataSource dataSource, bool ownsDataSource)
    {
        DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
        this.ownsDataSource = ownsDataSource;
    }

    /// <summary>
    /// Активный <see cref="NpgsqlDataSource"/> для read-only запросов.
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
