using Grpc.Core;
using Microsoft.Extensions.Options;
using ProductsFlow.Storefront.Application.Abstractions;
using ProductsFlow.Storefront.Infrastructure.Resilience;
using ProductsFlow.Identity.Contracts.Grpc;
using ProductsFlow.Kernel.Platform.Resilience;

namespace ProductsFlow.Storefront.Infrastructure.Grpc;

/// <summary>
/// gRPC-клиент BFF к <c>IdentityProfileService</c> с независимым Circuit Breaker и бюджетом повторов на чтениях.
/// </summary>
public sealed class GrpcBffIdentityClient : IBffIdentityClient
{
    private const string AuthorizationHeader = "authorization";

    private readonly IdentityProfileService.IdentityProfileServiceClient client;
    private readonly IOptionsMonitor<BffGrpcClientOptions> optionsMonitor;
    private readonly BffGrpcCallExecutor executor;

    /// <summary>
    /// Создаёт клиент <c>IdentityProfileService</c> поверх пулированного канала <see cref="BffGrpcChannelFactory"/>.
    /// </summary>
    public GrpcBffIdentityClient(
        BffGrpcChannelFactory channelFactory,
        IOptionsMonitor<BffGrpcClientOptions> optionsMonitor,
        TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(channelFactory);
        ArgumentNullException.ThrowIfNull(optionsMonitor);
        ArgumentNullException.ThrowIfNull(clock);

        this.optionsMonitor = optionsMonitor;
        var initial = optionsMonitor.CurrentValue;
        var channel = channelFactory.CreateChannel(initial.IdentityAddress);
        client = new IdentityProfileService.IdentityProfileServiceClient(channel);
        executor = new BffGrpcCallExecutor(
            new ProductsFlowCircuitBreaker(
                "bff-identity-grpc",
                initial.CircuitBreakerFailureThreshold,
                TimeSpan.FromSeconds(initial.CircuitBreakerBreakSeconds),
                clock),
            new BffRetryBudget(initial.ReadRetryBudgetRatio, initial.ReadRetryBudgetMinRequests, clock: clock),
            clock);
    }

    /// <inheritdoc />
    public Task<UserProfile> GetCurrentUserProfileAsync(
        string identityProfileBearerToken,
        CancellationToken cancellationToken)
    {
        var metadata = new Metadata
        {
            { AuthorizationHeader, $"Bearer {identityProfileBearerToken}" }
        };

        return executor.ExecuteReadAsync(
            callOptions => client.GetCurrentUserProfileAsync(new GetCurrentUserProfileRequest(), callOptions).ResponseAsync,
            metadata,
            TimeSpan.FromMilliseconds(optionsMonitor.CurrentValue.SearchAndProfileRpcTimeoutMs),
            cancellationToken);
    }
}
