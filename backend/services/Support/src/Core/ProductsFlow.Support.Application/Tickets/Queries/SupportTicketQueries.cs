using CSharpFunctionalExtensions;
using FluentValidation;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Support.Application.Tickets.Queries;

/// <summary>
/// Запрос доски обращений Support для текущего участника.
/// </summary>
/// <param name="Actor">Авторизованный участник.</param>
public sealed record GetSupportBoardQuery(SupportActor Actor) : IQuery<IReadOnlyList<SupportTicketView>>;

/// <summary>
/// Валидатор запроса <see cref="GetSupportBoardQuery"/> (<c>Singleton</c>).
/// </summary>
public sealed class GetSupportBoardQueryValidator : AbstractValidator<GetSupportBoardQuery>
{
    /// <summary>
    /// Настраивает проверку участника запроса доски.
    /// </summary>
    public GetSupportBoardQueryValidator()
    {
        RuleFor(x => x.Actor).NotNull();
        RuleFor(x => x.Actor.Id).NotEmpty().When(x => x.Actor is not null);
    }
}

/// <summary>
/// Обработчик запроса <see cref="GetSupportBoardQuery"/>.
/// </summary>
/// <param name="store">Хранилище чтения обращений.</param>
public sealed class GetSupportBoardQueryHandler(ISupportTicketStore store)
    : IQueryHandler<GetSupportBoardQuery, IReadOnlyList<SupportTicketView>>
{
    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<SupportTicketView>, DomainError>> Handle(
        GetSupportBoardQuery query,
        CancellationToken cancellationToken)
    {
        var board = await store.ReadBoardAsync(query.Actor, cancellationToken);
        return Result.Success<IReadOnlyList<SupportTicketView>, DomainError>(board);
    }
}

/// <summary>
/// Запрос курсорной истории обращений (собственной либо всех обращений для оператора).
/// </summary>
/// <param name="Actor">Авторизованный участник.</param>
/// <param name="All">Признак выборки всех обращений (требует прав оператора).</param>
/// <param name="Page">Параметры курсорной пагинации (1..100).</param>
public sealed record GetSupportHistoryQuery(
    SupportActor Actor,
    bool All,
    TicketPageRequest Page) : IQuery<TicketHistoryPage<SupportTicketView>>;

/// <summary>
/// Валидатор запроса <see cref="GetSupportHistoryQuery"/> (<c>Singleton</c>).
/// </summary>
public sealed class GetSupportHistoryQueryValidator : AbstractValidator<GetSupportHistoryQuery>
{
    /// <summary>
    /// Настраивает проверку участника и границ курсорной страницы.
    /// </summary>
    public GetSupportHistoryQueryValidator()
    {
        RuleFor(x => x.Actor).NotNull();
        RuleFor(x => x.Actor.Id).NotEmpty().When(x => x.Actor is not null);
        RuleFor(x => x.Page).NotNull();
        RuleFor(x => x.Page.Limit).InclusiveBetween(1, 100).When(x => x.Page is not null);
        RuleFor(x => x.Page)
            .Must(p => p.After is null || p.Before is null)
            .When(x => x.Page is not null)
            .WithErrorCode("invalid_cursor")
            .WithMessage("Нельзя передавать курсоры after и before одновременно");
    }
}

/// <summary>
/// Обработчик запроса <see cref="GetSupportHistoryQuery"/>.
/// </summary>
/// <param name="store">Хранилище чтения обращений.</param>
public sealed class GetSupportHistoryQueryHandler(ISupportTicketStore store)
    : IQueryHandler<GetSupportHistoryQuery, TicketHistoryPage<SupportTicketView>>
{
    /// <inheritdoc />
    public async Task<Result<TicketHistoryPage<SupportTicketView>, DomainError>> Handle(
        GetSupportHistoryQuery query,
        CancellationToken cancellationToken)
    {
        if (query.All && !query.Actor.IsOperator)
        {
            return Result.Failure<TicketHistoryPage<SupportTicketView>, DomainError>(SupportTicketErrors.Forbidden());
        }

        var page = await store.ReadHistoryAsync(query.All ? null : query.Actor.Id, query.Page, cancellationToken);
        return Result.Success<TicketHistoryPage<SupportTicketView>, DomainError>(page);
    }
}

/// <summary>
/// Запрос детальной карточки обращения и страницы сообщений.
/// </summary>
/// <param name="TicketId">Идентификатор обращения.</param>
/// <param name="Actor">Авторизованный участник.</param>
/// <param name="RequireOperator">Требовать права оператора (для административного маршрута).</param>
/// <param name="Page">Параметры курсорной пагинации сообщений (1..100).</param>
public sealed record GetTicketDetailQuery(
    Guid TicketId,
    SupportActor Actor,
    bool RequireOperator,
    TicketPageRequest Page) : IQuery<TicketDetail>;

/// <summary>
/// Валидатор запроса <see cref="GetTicketDetailQuery"/> (<c>Singleton</c>).
/// </summary>
public sealed class GetTicketDetailQueryValidator : AbstractValidator<GetTicketDetailQuery>
{
    /// <summary>
    /// Настраивает проверку идентификатора обращения, участника и курсора.
    /// </summary>
    public GetTicketDetailQueryValidator()
    {
        RuleFor(x => x.TicketId).NotEmpty();
        RuleFor(x => x.Actor).NotNull();
        RuleFor(x => x.Actor.Id).NotEmpty().When(x => x.Actor is not null);
        RuleFor(x => x.Page).NotNull();
        RuleFor(x => x.Page.Limit).InclusiveBetween(1, 100).When(x => x.Page is not null);
        RuleFor(x => x.Page)
            .Must(p => p.After is null || p.Before is null)
            .When(x => x.Page is not null)
            .WithErrorCode("invalid_cursor")
            .WithMessage("Нельзя передавать курсоры after и before одновременно");
    }
}

/// <summary>
/// Обработчик запроса <see cref="GetTicketDetailQuery"/>.
/// </summary>
/// <param name="store">Хранилище чтения обращений.</param>
public sealed class GetTicketDetailQueryHandler(ISupportTicketStore store)
    : IQueryHandler<GetTicketDetailQuery, TicketDetail>
{
    /// <inheritdoc />
    public async Task<Result<TicketDetail, DomainError>> Handle(
        GetTicketDetailQuery query,
        CancellationToken cancellationToken)
    {
        if (query.RequireOperator && !query.Actor.IsOperator)
        {
            return Result.Failure<TicketDetail, DomainError>(SupportTicketErrors.Forbidden());
        }

        var detail = await store.ReadAsync(query.TicketId, query.Actor, query.Page, cancellationToken);
        return detail is null
            ? Result.Failure<TicketDetail, DomainError>(SupportTicketErrors.NotFound())
            : Result.Success<TicketDetail, DomainError>(detail);
    }
}
