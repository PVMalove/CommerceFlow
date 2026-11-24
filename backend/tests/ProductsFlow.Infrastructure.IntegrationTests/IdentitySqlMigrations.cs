using Npgsql;

namespace ProductsFlow.Infrastructure.IntegrationTests;

internal static class IdentitySqlMigrations
{
    internal static async Task ApplyAsync(NpgsqlDataSource source)
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "Migrations", "Identity");
        foreach (var file in Directory.GetFiles(directory, "*.sql").Order(StringComparer.Ordinal))
        {
            await using var setup = source.CreateCommand(await File.ReadAllTextAsync(file));
            await setup.ExecuteNonQueryAsync();
        }
    }
}
