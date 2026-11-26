using System.Diagnostics;

namespace ProductsFlow.Messaging.Kafka.Diagnostics;

/// <summary>
/// Базовый источник трассировки OpenTelemetry для библиотеки <c>ProductsFlow.Messaging.Kafka</c>.
/// </summary>
public static class KafkaDiagnostics
{
    /// <summary>
    /// Каноническое имя <see cref="ActivitySource"/> библиотеки Kafka.
    /// </summary>
    public const string SourceName = "ProductsFlow.Messaging.Kafka";

    /// <summary>
    /// Источник спанов <c>messaging.system=kafka</c>.
    /// </summary>
    public static readonly ActivitySource ActivitySource = new(SourceName, "1.0.0");
}
