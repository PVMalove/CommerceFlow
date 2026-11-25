namespace ProductsFlow.Order.Persistence.Postgres;

/// <summary>
/// Проверяет доступность базы данных PostgreSQL микросервиса Order для проб готовности.
/// </summary>
public interface IOrderPostgresReadinessProbe
{
    /// <summary>
    /// Выполняет лёгкую проверку подключения к PostgreSQL без модификации состояния базы.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены проверки готовности.</param>
    /// <returns><c>true</c>, если база данных отвечает на запрос; иначе <c>false</c>.</returns>
    Task<bool> IsReadyAsync(CancellationToken cancellationToken = default);
}
