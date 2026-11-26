using FluentValidation;

namespace ProductsFlow.Identity.Application.Profile;

/// <summary>Валидатор <see cref="GetCurrentUserProfileQuery"/> (Singleton).</summary>
public sealed class GetCurrentUserProfileQueryValidator : AbstractValidator<GetCurrentUserProfileQuery>
{
    /// <summary>Инициализирует правила валидации запроса профиля пользователя.</summary>
    public GetCurrentUserProfileQueryValidator()
    {
        RuleFor(x => x.UserId).NotEmpty().WithErrorCode("invalid_user_id").WithMessage("Идентификатор пользователя обязателен");
    }
}
