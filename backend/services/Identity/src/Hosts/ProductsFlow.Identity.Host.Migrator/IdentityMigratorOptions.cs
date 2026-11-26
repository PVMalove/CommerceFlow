using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Identity.Host.Migrator;

/// <summary>Параметры одноразового K8s PreSync Job миграции PostgreSQL микросервиса Identity.</summary>
public sealed class IdentityMigratorOptions
{
    /// <summary>Имя секции конфигурации по умолчанию.</summary>
    public const string SectionName = "IdentityMigrator";

    /// <summary>Каталог с упорядоченными SQL-скриптами миграций Identity (<c>001_*.sql .. 012_*.sql</c>).</summary>
    [Required]
    public string MigrationsDirectory { get; set; } = Path.Combine(AppContext.BaseDirectory, "Migrations", "Identity");
}
