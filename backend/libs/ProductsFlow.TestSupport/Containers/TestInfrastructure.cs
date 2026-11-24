using Testcontainers.MsSql;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using Testcontainers.Redis;

namespace ProductsFlow.TestSupport.Containers;

/// <summary>
/// Фабрики изолированных контейнеров (MS SQL Server, PostgreSQL, RabbitMQ, Redis) для воспроизводимых интеграционных проверок.
/// </summary>
public static class TestInfrastructure
{
    /// <summary>
    /// Тег образа MS SQL Server для воспроизводимых интеграционных тестов Write DB Catalog.
    /// </summary>
    public const string MsSqlImage = "mcr.microsoft.com/mssql/server:2022-CU16-ubuntu-22.04";

    /// <summary>
    /// Тег образа PostgreSQL для воспроизводимых интеграционных тестов Read-Model и остальных 5 сервисов.
    /// </summary>
    public const string PostgreSqlImage = "postgres:18.0";

    /// <summary>
    /// Тег образа RabbitMQ для воспроизводимых интеграционных тестов.
    /// </summary>
    public const string RabbitMqImage = "rabbitmq:4.1-management";

    /// <summary>
    /// Тег образа Redis для воспроизводимых интеграционных тестов.
    /// </summary>
    public const string RedisImage = "redis:8.2-alpine";

    // Caller owns the containers, starts them asynchronously and disposes them after the fixture.
    /// <summary>
    /// Создаёт изолированный контейнер MS SQL Server; запуск и освобождение выполняет вызывающая сторона (рекомендуется <c>ICollectionFixture</c>).
    /// </summary>
    /// <returns>Незапущенный контейнер MS SQL Server.</returns>
    public static MsSqlContainer MsSql() =>
        new MsSqlBuilder(MsSqlImage).Build();

    /// <summary>
    /// Создаёт изолированный контейнер PostgreSQL; запуск и освобождение выполняет вызывающая сторона.
    /// </summary>
    /// <param name="database">Имя изолированной тестовой базы PostgreSQL.</param>
    /// <returns>Незапущенный контейнер; вызывающая сторона запускает и освобождает его.</returns>
    public static PostgreSqlContainer PostgreSql(string database = "test") =>
        new PostgreSqlBuilder(PostgreSqlImage).WithDatabase(database).Build();

    /// <summary>
    /// Создаёт контейнер RabbitMQ; запуск и освобождение выполняет вызывающая сторона.
    /// </summary>
    /// <returns>Незапущенный контейнер; вызывающая сторона запускает и освобождает его.</returns>
    public static RabbitMqContainer RabbitMq() => new RabbitMqBuilder(RabbitMqImage).Build();

    /// <summary>
    /// Создаёт контейнер Redis; запуск и освобождение выполняет вызывающая сторона.
    /// </summary>
    /// <returns>Незапущенный контейнер; вызывающая сторона запускает и освобождает его.</returns>
    public static RedisContainer Redis() => new RedisBuilder(RedisImage).Build();
}
