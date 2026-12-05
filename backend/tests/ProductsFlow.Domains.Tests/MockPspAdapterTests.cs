using ProductsFlow.Payment.Domain.Enums;
using ProductsFlow.Payment.Domain.ValueObjects;
using ProductsFlow.Payment.Infrastructure.Psp;

namespace ProductsFlow.Domains.Tests;

/// <summary>
/// Проверки доменных правил и контрактов: MockPspAdapter.
/// </summary>
public class MockPspAdapterTests
{
    /// <summary>
    /// Проверяет соответствие результата авторизации заданному сценарию PSP.
    /// </summary>
    /// <param name="token">Токен, передаваемый проверяющему адаптеру; значение не журналируется.</param>
    /// <param name="expected">Ожидаемый результат проверяемого сценария.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Theory]
    [InlineData("success", PspAuthorizeOutcome.Success)]
    [InlineData("unknown_capture", PspAuthorizeOutcome.Success)]
    [InlineData("decline", PspAuthorizeOutcome.Decline)]
    [InlineData("timeout", PspAuthorizeOutcome.Timeout)]
    public async Task AuthorizationUsesDeterministicScenarioAsync(string token, PspAuthorizeOutcome expected)
    {
        var psp = MockPspAdapter.Create("test");
        Assert.Equal(expected, await psp.AuthorizeAsync(token, 100));
    }

    /// <summary>
    /// Проверяет сверку неизвестного списания без повторного обращения за списанием.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task UnknownCaptureIsResolvedWithoutIssuingAnotherCaptureAsync()
    {
        var psp = MockPspAdapter.Create("test");
        Assert.Equal(PspCaptureOutcome.Unknown, await psp.CaptureAsync("unknown_capture", "key"));
        Assert.Equal(PspCaptureLookupOutcome.Captured, await psp.LookupCaptureAsync("unknown_capture", "key"));
        await Assert.ThrowsAsync<UnknownPspScenarioTokenException>(() => psp.CaptureAsync("decline", "key"));
    }

    /// <summary>
    /// Проверяет запрет тестового PSP в production и без явно заданного окружения.
    /// </summary>
    /// <param name="environment">Явно заданное непроизводственное окружение тестового PSP.</param>
    [Theory]
    [InlineData("")]
    [InlineData("prod")]
    [InlineData("Production")]
    public void MockCannotBeCreatedInProductionOrWithoutEnvironment(string environment) =>
        Assert.Throws<InvalidOperationException>(() => MockPspAdapter.Create(environment));
}
