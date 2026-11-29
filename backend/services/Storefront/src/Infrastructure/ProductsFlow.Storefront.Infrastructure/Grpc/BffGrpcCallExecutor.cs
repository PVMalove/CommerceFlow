using System.Diagnostics;
using Grpc.Core;
using ProductsFlow.Storefront.Infrastructure.Resilience;
using ProductsFlow.Kernel.Platform.Resilience;

namespace ProductsFlow.Storefront.Infrastructure.Grpc;

/// <summary>
/// Исполнитель внутренних gRPC-вызовов с независимым <see cref="ProductsFlowCircuitBreaker"/>,
/// дедлайном по классу маршрута, пробросом <c>traceparent</c> и 1 повтором только для идемпотентных чтений
/// в пределах 5% бюджета <see cref="BffRetryBudget"/>.
/// </summary>
internal sealed class BffGrpcCallExecutor(
    ProductsFlowCircuitBreaker circuitBreaker,
    BffRetryBudget retryBudget,
    TimeProvider clock)
{
    internal async Task<TResponse> ExecuteReadAsync<TResponse>(
        Func<CallOptions, Task<TResponse>> call,
        Metadata headers,
        TimeSpan rpcTimeout,
        CancellationToken cancellationToken)
    {
        retryBudget.RecordRequest();
        return await ExecuteCoreAsync(call, headers, rpcTimeout, allowSingleRetry: true, cancellationToken);
    }

    internal Task<TResponse> ExecuteWriteAsync<TResponse>(
        Func<CallOptions, Task<TResponse>> call,
        Metadata headers,
        TimeSpan rpcTimeout,
        CancellationToken cancellationToken) =>
        ExecuteCoreAsync(call, headers, rpcTimeout, allowSingleRetry: false, cancellationToken);

    private async Task<TResponse> ExecuteCoreAsync<TResponse>(
        Func<CallOptions, Task<TResponse>> call,
        Metadata headers,
        TimeSpan rpcTimeout,
        bool allowSingleRetry,
        CancellationToken cancellationToken)
    {
        InjectTraceParent(headers);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (!circuitBreaker.TryAcquire())
            {
                throw new RpcException(new Status(StatusCode.Unavailable, "Circuit breaker is open for upstream service."));
            }

            var deadline = clock.GetUtcNow().UtcDateTime.Add(rpcTimeout);
            var callOptions = new CallOptions(headers, deadline, cancellationToken);

            try
            {
                var response = await call(callOptions);
                circuitBreaker.RecordSuccess();
                return response;
            }
            catch (RpcException ex) when (IsTransientInfrastructureError(ex.StatusCode))
            {
                circuitBreaker.RecordFailure();

                if (allowSingleRetry
                    && attempt == 0
                    && !cancellationToken.IsCancellationRequested
                    && ex.StatusCode == StatusCode.Unavailable
                    && retryBudget.TryConsumeRetry())
                {
                    continue;
                }

                throw;
            }
            catch (RpcException)
            {
                // Бизнес-ошибки (NotFound, InvalidArgument, Aborted, FailedPrecondition, Unauthenticated) не размыкают Circuit Breaker.
                circuitBreaker.RecordSuccess();
                throw;
            }
        }

        throw new RpcException(new Status(StatusCode.Unavailable, "Upstream call exhausted attempts."));
    }

    private static bool IsTransientInfrastructureError(StatusCode statusCode) =>
        statusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded or StatusCode.Internal;

    private static void InjectTraceParent(Metadata headers)
    {
        var activity = Activity.Current;
        if (activity is null || string.IsNullOrWhiteSpace(activity.Id))
        {
            return;
        }

        if (headers.Get("traceparent") is null)
        {
            headers.Add("traceparent", activity.Id);
        }
    }
}
