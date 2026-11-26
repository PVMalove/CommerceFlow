namespace ProductsFlow.Order.Host.Migrator;

/// <summary>
/// Детерминированный парсер аргументов командной строки хоста миграций <c>Order.Host.Migrator</c>.
/// </summary>
public static class OrderMigratorCommandLine
{
    /// <summary>
    /// Команда применения идемпотентных миграций PostgreSQL и <c>order_saga</c>.
    /// </summary>
    public const string MigrateCommand = "--migrate";

    private static readonly string[] SupportedCommands = [MigrateCommand];

    /// <summary>
    /// Проверяет наличие ровно одной поддерживаемой команды обслуживания и возвращает оставшиеся аргументы хоста.
    /// </summary>
    /// <param name="args">Аргументы командной строки процесса.</param>
    /// <returns>Кортеж: выбранная команда и очищенный массив аргументов для <c>Host.CreateApplicationBuilder</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> равен <c>null</c>.</exception>
    /// <exception cref="ArgumentException">Команда не указана, продублирована или не поддерживается.</exception>
    public static (string Command, string[] HostArgs) Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var selectedCommands = args
            .Where(argument => SupportedCommands.Contains(argument, StringComparer.Ordinal))
            .ToArray();

        if (selectedCommands.Length != 1)
        {
            throw new ArgumentException($"Specify exactly one maintenance command: {MigrateCommand}.", nameof(args));
        }

        var unknownFlags = args
            .Where(argument => argument.StartsWith("--", StringComparison.Ordinal)
                               && !argument.Contains('=', StringComparison.Ordinal)
                               && !SupportedCommands.Contains(argument, StringComparer.Ordinal))
            .ToArray();
        if (unknownFlags.Length > 0)
        {
            throw new ArgumentException($"Unsupported maintenance command: {string.Join(", ", unknownFlags)}.",
                nameof(args));
        }

        var hostArgs = args
            .Where(argument => !SupportedCommands.Contains(argument, StringComparer.Ordinal))
            .ToArray();

        return (selectedCommands[0], hostArgs);
    }
}
