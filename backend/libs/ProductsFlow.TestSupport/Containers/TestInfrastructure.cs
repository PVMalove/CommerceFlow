using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using Testcontainers.Redis;

namespace ProductsFlow.TestSupport.Containers;

/// <summary>
/// Фабрики изолированных контейнеров для интеграционных проверок.
/// </summary>
public static class TestInfrastructure
{
    /// <summary>
    /// Тег образа PostgreSQL для воспроизводимых интеграционных тестов.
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
