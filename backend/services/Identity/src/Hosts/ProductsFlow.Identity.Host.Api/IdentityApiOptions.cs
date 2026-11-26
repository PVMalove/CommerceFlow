using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Identity.Host.Api;

/// <summary>Параметры HTTP-хоста <c>ProductsFlow.Identity.Host.Api</c>.</summary>
public sealed class IdentityApiOptions
{
    /// <summary>Имя секции конфигурации по умолчанию.</summary>
    public const string SectionName = "IdentityApi";

    /// <summary>Порт HTTP-сервера Kestrel.</summary>
    [Range(1, 65535)]
    public int HttpPort { get; set; } = 8080;

    /// <summary>Разрешить loopback HTTP discovery для локальных интеграционных тестов.</summary>
    public bool AllowLoopbackHttp { get; set; }
}
