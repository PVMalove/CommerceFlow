namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Приостанавливает одну мутацию до принудительного сбоя, позволяя проверить отсутствие незафиксированных эффектов.
/// </summary>
internal sealed class ProjectionFailureProbe
{
    internal long Version { get; set; } = -1;
    internal int Remaining = 1;
    internal TaskCompletionSource Written { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}
