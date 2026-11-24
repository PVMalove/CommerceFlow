namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Фиксирует время создания резерва и аудита в интеграционных сценариях Inventory.
/// </summary>
internal sealed class InventoryTestClock : TimeProvider
{
    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow()
    {
        return DateTimeOffset.Parse("2026-11-22T10:00:00Z");
    }
}
