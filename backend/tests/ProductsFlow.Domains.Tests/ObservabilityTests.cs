using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using ProductsFlow.Observability;
using ProductsFlow.Observability.Abstractions;
using ProductsFlow.Observability.Middleware;

namespace ProductsFlow.Domains.Tests;

/// <summary>
/// Проверки доменных правил и контрактов: Observability.
/// </summary>
public class ObservabilityTests
{
    private sealed class BrokenVerifier : ITokenVerifier
    {
        /// <summary>
        /// Имитирует отказ проверки токена для тестирования изоляции ошибок журналирования.
        /// </summary>
        /// <param name="token">Токен, передаваемый проверяющему адаптеру; значение не журналируется.</param>
        /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
        /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — идентификатор подтверждённого субъекта; <c>null</c>, если проверка не подтвердила субъект.</returns>
        /// <exception cref="InvalidOperationException">Тестовый сценарий намеренно имитирует отказ проверки токена.</exception>
        public Task<string?> VerifySubjectAsync(string token, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException();
    }

    /// <summary>
    /// Проверяет, что ошибка проверки субъекта для журнала не отклоняет HTTP-запрос.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task FailedLogOnlyVerificationDoesNotRejectRequestAsync()
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = "Bearer invalid";
        var reached = false;
        var middleware = new RequestContextMiddleware(_ =>
        {
            reached = true;
            return Task.CompletedTask;
        }, NullLogger<RequestContextMiddleware>.Instance, new BrokenVerifier());
        await middleware.InvokeAsync(context);
        Assert.True(reached);
    }

    /// <summary>
    /// Проверяет распространение исключений endpoint через middleware.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task EndpointExceptionsPropagateAsync()
    {
        var middleware = new RequestContextMiddleware(_ => throw new InvalidOperationException(),
            NullLogger<RequestContextMiddleware>.Instance);
        await Assert.ThrowsAsync<InvalidOperationException>(() => middleware.InvokeAsync(new DefaultHttpContext()));
    }
}
