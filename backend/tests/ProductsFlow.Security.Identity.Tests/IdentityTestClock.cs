namespace ProductsFlow.Security.Identity.Tests;

/// <summary>
/// Управляет временем токенов и кэша без задержек в тестах.
/// </summary>
internal sealed class IdentityTestClock : TimeProvider
{
    internal DateTimeOffset Now
    {
        get;
        set;
    } = new(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);

    /// <inheritdoc />
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    /// <inheritdoc />
    public override long GetTimestamp() => Now.UtcTicks;

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => Now;
}
