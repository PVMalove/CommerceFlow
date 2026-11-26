namespace ProductsFlow.Payment.Infrastructure.Psp;

/// <summary>
/// Ошибка неизвестного токена тестового сценария PSP.
/// </summary>
public sealed class UnknownPspScenarioTokenException() : ArgumentException("Unknown test PSP scenario.");
