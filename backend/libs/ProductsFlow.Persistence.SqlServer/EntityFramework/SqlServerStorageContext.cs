using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ProductsFlow.Persistence.SqlServer.EntityFramework.Models;

namespace ProductsFlow.Persistence.SqlServer.EntityFramework;

/// <summary>
/// Базовый контекст платформенных таблиц MS SQL Server (<c>event_streams</c>, <c>event_store_events</c>,
/// <c>outbox_messages</c>, <c>command_inbox</c>) для автономного подключения к существующей транзакции.
/// </summary>
/// <param name="options">Настройки подключения MS SQL Server.</param>
public sealed class SqlServerStorageContext(DbContextOptions<SqlServerStorageContext> options) : DbContext(options)
{
    /// <summary>
    /// Заголовки потоков событий.
    /// </summary>
    public DbSet<SqlServerEventStreamRow> EventStreams => Set<SqlServerEventStreamRow>();

    /// <summary>
    /// Неизменяемые записи журнала событий.
    /// </summary>
    public DbSet<SqlServerStoredEventRow> StoredEvents => Set<SqlServerStoredEventRow>();

    /// <summary>
    /// Записи таблицы исходящих сообщений (Transactional Outbox).
    /// </summary>
    public DbSet<SqlServerEventOutboxRow> Events => Set<SqlServerEventOutboxRow>();

    /// <summary>
    /// Записи таблицы идемпотентной обработки команд (Transactional Inbox).
    /// </summary>
    public DbSet<SqlServerCommandInboxRow> CommandInbox => Set<SqlServerCommandInboxRow>();

    /// <summary>
    /// Подключает контекст к уже открытому соединению и активной транзакции MS SQL Server.
    /// </summary>
    /// <param name="connection">Открытое соединение SQL Server.</param>
    /// <param name="transaction">Активная транзакция на данном соединении.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Контекст EF Core, привязанный к внешней транзакции.</returns>
    public static async Task<SqlServerStorageContext> AttachAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);

        var options = new DbContextOptionsBuilder<SqlServerStorageContext>()
            .UseSqlServer(connection)
            .Options;
        var context = new SqlServerStorageContext(options);
        await context.Database.UseTransactionAsync(transaction, cancellationToken);
        return context;
    }

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(SqlServerStorageContext).Assembly);
    }
}
