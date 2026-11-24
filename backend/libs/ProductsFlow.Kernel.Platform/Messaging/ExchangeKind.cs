namespace ProductsFlow.Kernel.Platform.Messaging;

/// <summary>
/// Тип маршрутизации обменника сообщений.
/// </summary>
public enum ExchangeKind
{
    /// <summary>
    /// Маршрутизация по шаблонам ключей.
    /// </summary>
    Topic,

    /// <summary>
    /// Маршрутизация по точному совпадению ключа.
    /// </summary>
    Direct
}
