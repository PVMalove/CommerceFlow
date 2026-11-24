using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Domains.Tests;

/// <summary>
/// Проверки доменных правил и контрактов: Result.
/// </summary>
public class ResultTests
{
    /// <summary>
    /// Проверяет передачу ошибок и запрет доступа к отсутствующему результату.
    /// </summary>
    [Fact]
    public void ResultPropagatesErrorsAndGuardsAccess()
    {
        var error = DomainError.Validation("invalid_email", "Некорректный формат email", "email");
        var failed = Result.Failure<int, DomainError>(error);
        Assert.Equal(error, failed.Map(value => value.ToString()).Error);
        Assert.Throws<ResultFailureException<DomainError>>(() => failed.Value);
        Assert.Equal(4, Result.Success<int, DomainError>(2).Map(value => value * 2).Value);
        Assert.ThrowsAny<Exception>(() => Result.Success<int, DomainError>(2).Error);
    }

    /// <summary>
    /// Проверяет раскрытие вложенных ошибок и восстановление из транспортных форматов.
    /// </summary>
    [Fact]
    public void ErrorListsFlattenAndRoundTripAcrossFormats()
    {
        var email = DomainError.Validation("invalid_email", "Некорректный формат email", "email");
        var password = DomainError.Validation("password_too_short", "Короткий пароль", "password");
        Assert.Equal(email, DomainError.Deserialize(email.Serialize()));
        var nested = DomainErrorList.Of([email, DomainErrorList.Of([password, email])]);
        var restored = Assert.IsType<DomainErrorList>(DomainError.Deserialize(nested.Serialize()));
        Assert.Equal(new[] { email, password, email }, restored.Errors);
        Assert.Equal(email, DomainErrorList.Of([email]));
        Assert.Throws<ArgumentException>(() => DomainErrorList.Of([]));
        Assert.Throws<FormatException>(() => (email with { Code = "bad||code" }).Serialize());
    }
}
