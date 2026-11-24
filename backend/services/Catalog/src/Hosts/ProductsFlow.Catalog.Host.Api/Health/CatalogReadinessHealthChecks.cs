using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;
using ProductsFlow.Catalog.Persistence.SqlServer.Persistence;

namespace ProductsFlow.Catalog.Api.Health;

/// <summary>
/// Проверка готовности write-БД MS SQL Server для <c>/health/ready</c> (не вызывается в <c>/health/live</c>!).
/// </summary>
public sealed class SqlServerWriteReadinessHealthCheck(
    IDbContextFactory<CatalogSqlServerDbContext> contextFactory) : IHealthCheck
{
    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));

        try
        {
            await using var db = await contextFactory.CreateDbContextAsync(timeout.Token);
            var canConnect = await db.Database.CanConnectAsync(timeout.Token);
            return canConnect
                ? HealthCheckResult.Healthy("MS SQL Server write database is reachable.")
                : HealthCheckResult.Unhealthy("MS SQL Server write database refused connection.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy("MS SQL Server write database check failed.", exception);
        }
    }
}

/// <summary>
/// Проверка готовности выделенной PostgreSQL Read-Model БД для <c>/health/ready</c> поверх <see cref="NpgsqlDataSource"/>.
/// </summary>
public sealed class PostgresReadModelReadinessHealthCheck(NpgsqlDataSource dataSource) : IHealthCheck
{
    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));

        try
        {
            await using var command = dataSource.CreateCommand("SELECT 1;");
            command.CommandTimeout = 2;
            _ = await command.ExecuteScalarAsync(timeout.Token);
            return HealthCheckResult.Healthy("PostgreSQL Read-Model database is reachable.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy("PostgreSQL Read-Model database check failed.", exception);
        }
    }
}
