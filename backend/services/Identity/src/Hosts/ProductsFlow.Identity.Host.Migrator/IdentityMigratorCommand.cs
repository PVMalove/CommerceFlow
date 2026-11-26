namespace ProductsFlow.Identity.Host.Migrator;

/// <summary>Разобранная команда CLI для K8s PreSync Job <c>ProductsFlow.Identity.Host.Migrator</c>.</summary>
/// <param name="RunPostgresMigrations">Применить последовательные SQL-миграции PostgreSQL Identity (<c>--migrate</c>).</param>
public sealed record IdentityMigratorCommand(bool RunPostgresMigrations)
{
    /// <summary>Разбирает аргументы командной строки, отклоняя неизвестные флаги и пустой запуск.</summary>
    /// <param name="args">Аргументы процесса.</param>
    /// <returns>Разобранная команда выполнения.</returns>
    /// <exception cref="ArgumentException">Передан неизвестный аргумент либо не указан флаг <c>--migrate</c>.</exception>
    public static IdentityMigratorCommand Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var migrate = false;
        foreach (var arg in args)
        {
            switch (arg)
            {
                case "--migrate":
                    migrate = true;
                    break;
                default:
                    throw new ArgumentException($"Unknown Identity migrator argument '{arg}'. Supported: --migrate.");
            }
        }

        if (!migrate)
        {
            throw new ArgumentException("Specify the required flag: --migrate.");
        }

        return new IdentityMigratorCommand(migrate);
    }
}
