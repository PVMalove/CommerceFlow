using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Identity.Host.KeycloakWorker;

/// <summary>Параметры цикла фонового воркера жизненного цикла Keycloak.</summary>
public sealed class KeycloakLifecycleWorkerOptions
{
    /// <summary>Имя секции конфигурации по умолчанию.</summary>
    public const string SectionName = "IdentityKeycloakWorker";

    /// <summary>Интервал ожидания при пустых очередях (в миллисекундах).</summary>
    [Range(50, 60000)]
    public int IdlePollIntervalMilliseconds { get; set; } = 1000;

    /// <summary>Задержка повтора при необработанной ошибке цикла (в миллисекундах).</summary>
    [Range(250, 60000)]
    public int ErrorRetryDelayMilliseconds { get; set; } = 5000;
}
