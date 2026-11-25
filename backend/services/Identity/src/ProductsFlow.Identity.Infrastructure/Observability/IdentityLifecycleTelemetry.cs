using System.Diagnostics;
using System.Diagnostics.Metrics;
using ProductsFlow.Identity.Infrastructure.Deactivation;

namespace ProductsFlow.Identity.Infrastructure.Observability;

/// <summary>
/// Метрики и распределённая трассировка жизненного цикла учётных записей Identity и интеграции с Keycloak.
/// Не записывает токены, секреты и PII в теги телеметрии.
/// </summary>
public static class IdentityLifecycleTelemetry
{
    /// <summary>Каноническое имя <see cref="Meter"/> сервиса Identity.</summary>
    public const string MeterName = "ProductsFlow.Identity";

    /// <summary>Каноническое имя <see cref="ActivitySource"/> сервиса Identity.</summary>
    public const string ActivitySourceName = "ProductsFlow.Identity";

    /// <summary>Источник спанов OpenTelemetry для операций жизненного цикла Identity и Keycloak.</summary>
    public static readonly ActivitySource ActivitySource = new(ActivitySourceName, "1.0.0");

    internal static readonly Meter Meter = new(MeterName, "1.0.0");

    private static readonly Counter<long> DeactivationRequests = Meter.CreateCounter<long>(
        "identity.deactivation.requests",
        unit: "{request}",
        description: "Количество принятых запросов деактивации.");

    private static readonly Counter<long> ReactivationRequests = Meter.CreateCounter<long>(
        "identity.reactivation.requests",
        unit: "{request}",
        description: "Количество принятых запросов согласованной реактивации.");

    private static readonly Histogram<double> DeactivationPhaseDuration = Meter.CreateHistogram<double>(
        "identity.deactivation.phase.duration",
        unit: "s",
        description: "Время от принятия запроса деактивации до фиксации фазы в Identity.");

    private static readonly Counter<long> KeycloakOperations = Meter.CreateCounter<long>(
        "identity.keycloak.operations",
        unit: "{operation}",
        description: "Результаты фоновых операций Keycloak (отзыв, реактивация, сверка).");

    private static readonly Histogram<double> KeycloakOperationDuration = Meter.CreateHistogram<double>(
        "identity.keycloak.operation.duration",
        unit: "s",
        description: "Длительность попытки фоновой операции Keycloak.");

    /// <summary>Регистрирует принятие запроса деактивации.</summary>
    public static void RecordDeactivationRequest(bool idempotent)
    {
        var tags = new TagList { { "result", idempotent ? "idempotent" : "accepted" } };
        DeactivationRequests.Add(1, tags);
    }

    /// <summary>Регистрирует принятие запроса согласованной реактивации.</summary>
    public static void RecordReactivationRequest(bool idempotent)
    {
        var tags = new TagList { { "result", idempotent ? "idempotent" : "accepted" } };
        ReactivationRequests.Add(1, tags);
    }

    /// <summary>Регистрирует длительность фазы деактивации (<c>catalog_barrier</c>, <c>keycloak_revocation</c>, <c>total</c>).</summary>
    public static void RecordDeactivationPhaseDuration(string phase, TimeSpan elapsed)
    {
        var seconds = Math.Max(0d, elapsed.TotalSeconds);
        var tags = new TagList { { "phase", phase } };
        DeactivationPhaseDuration.Record(seconds, tags);
    }

    /// <summary>Регистрирует исход и длительность попытки операции Keycloak.</summary>
    public static void RecordKeycloakOperation(string operation, string outcome, TimeSpan duration)
    {
        var tags = new TagList
        {
            { "operation", operation },
            { "outcome", outcome }
        };
        KeycloakOperations.Add(1, tags);
        KeycloakOperationDuration.Record(Math.Max(0d, duration.TotalSeconds), tags);
    }

    /// <summary>Преобразует код отказа Keycloak в низкокардинальный тег метрики.</summary>
    public static string FailureTag(KeycloakRevocationFailure failure) => failure switch
    {
        KeycloakRevocationFailure.BindingMissing => "binding_missing",
        KeycloakRevocationFailure.BindingMismatch => "binding_mismatch",
        KeycloakRevocationFailure.AccessDenied => "access_denied",
        _ => "keycloak_unavailable"
    };
}
