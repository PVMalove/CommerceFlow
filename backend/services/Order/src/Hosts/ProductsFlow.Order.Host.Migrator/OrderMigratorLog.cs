using Microsoft.Extensions.Logging;

namespace ProductsFlow.Order.Host.Migrator;

/// <summary>
/// Структурированное журналирование хоста миграций Order через <c>[LoggerMessage]</c> (без строк подключения).
/// </summary>
internal static partial class OrderMigratorLog
{
    [LoggerMessage(
        EventId = 6101,
        Level = LogLevel.Information,
        Message = "Order PostgreSQL base schema (public.carts) already initialized; skipping initial script")]
    internal static partial void BaseSchemaAlreadyInitialized(ILogger logger);

    [LoggerMessage(
        EventId = 6102,
        Level = LogLevel.Information,
        Message = "Order PostgreSQL base schema initialized from script {ScriptName}")]
    internal static partial void BaseSchemaInitialized(ILogger logger, string scriptName);

    [LoggerMessage(
        EventId = 6103,
        Level = LogLevel.Information,
        Message = "EF Core order_saga schema migrations applied successfully")]
    internal static partial void SagaMigrationsApplied(ILogger logger);

    [LoggerMessage(
        EventId = 6104,
        Level = LogLevel.Information,
        Message = "Order PostgreSQL incremental migration {ScriptName} applied successfully")]
    internal static partial void IncrementalMigrationApplied(ILogger logger, string scriptName);
}
