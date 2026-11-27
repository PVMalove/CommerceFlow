using System.Diagnostics.Metrics;
using CSharpFunctionalExtensions;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Support.Application;
using ProductsFlow.Support.Application.Decorators;
using ProductsFlow.Support.Application.Intakes;
using ProductsFlow.Support.Application.Intakes.Commands;
using ProductsFlow.Support.Application.Telegram;
using ProductsFlow.Support.Application.Telegram.Commands;
using ProductsFlow.Support.Application.Tickets;
using ProductsFlow.Support.Application.Tickets.Commands;
using ProductsFlow.Support.Application.Tickets.Queries;
using ProductsFlow.Support.Domain.Aggregates;
using ProductsFlow.Support.Domain.Snapshots;
using ProductsFlow.Support.Domain.Specifications;
using ProductsFlow.Support.Domain.ValueObjects;

namespace ProductsFlow.Support.Application.Tests;

/// <summary>
/// Unit-тесты прикладного CQRS-конвейера <c>ProductsFlow.Support.Application</c>:
/// регистрация <c>Scrutor</c>, порядок декораторов <c>Logging → Metrics → Validation → Handler</c>,
/// время жизни <c>Singleton</c>-валидаторов, телеметрия <see cref="SupportApplicationMetrics"/> и все сценарии Support.
/// </summary>
public sealed class SupportApplicationSmokeTests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Проверяет, что <see cref="Inject.AddSupportApplication"/> регистрирует все 11 валидаторов как <c>Singleton</c>
    /// и проходит <c>ValidateOnBuild = true</c> и <c>ValidateScopes = true</c>.
    /// </summary>
    [Fact]
    public void AddSupportApplicationRegistersAllValidatorsAsSingletonAndBuildsValidGraph()
    {
        var services = new ServiceCollection();
        services.AddSupportApplication();

        var validatorDescriptors = services
            .Where(d => d.ServiceType.IsGenericType && d.ServiceType.GetGenericTypeDefinition() == typeof(IValidator<>))
            .ToArray();

        Assert.Equal(11, validatorDescriptors.Length);
        Assert.All(validatorDescriptors, d => Assert.Equal(ServiceLifetime.Singleton, d.Lifetime));

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });

        Assert.NotNull(provider.GetRequiredService<SupportApplicationMetrics>());
        Assert.NotNull(provider.GetRequiredService<TimeProvider>());
    }

    /// <summary>
    /// Проверяет полный граф <see cref="Inject.AddSupportAllUseCases"/> с <c>ValidateOnBuild = true</c>,
    /// порядок декораторов и короткое замыкание на валидации без обращения к хранилищу.
    /// </summary>
    [Fact]
    public async Task ValidationDecoratorShortCircuitsBeforeStoreAndRecordsMetrics()
    {
        var store = new FakeTicketStore();
        var intake = new FakeSupportIntake();
        var grants = new FakeTelegramGrants();
        using var provider = BuildFullProvider(store, intake, grants);

        var recorded = new List<(string Handler, string Kind, string Outcome, string ErrorType)>();
        using var listener = CreateMetricsListener(recorded);

        var handler = provider.GetRequiredService<ICommandHandler<CreateSupportTicketCommand, TicketDetail>>();
        Assert.Equal("LoggingCommandHandlerDecorator`2", handler.GetType().Name);

        var invalid = await handler.Handle(
            new CreateSupportTicketCommand(new SupportActor(Guid.NewGuid(), false), "   ", string.Empty),
            CancellationToken.None);

        Assert.True(invalid.IsFailure);
        Assert.Equal(ErrorType.Validation, invalid.Error.Type);
        Assert.Equal(0, store.CreateCalls);
        Assert.Contains(recorded, r => r == ("CreateSupportTicketCommand", "command", "failure", "Validation"));

        var valid = await handler.Handle(
            new CreateSupportTicketCommand(new SupportActor(Guid.NewGuid(), false), "Доставка", "Уточните статус"),
            CancellationToken.None);

        Assert.True(valid.IsSuccess);
        Assert.Equal(1, store.CreateCalls);
        Assert.Contains(recorded, r => r == ("CreateSupportTicketCommand", "command", "success", "none"));
    }

    /// <summary>
    /// Проверяет команды изменения обращений, операторскую проверку прав на смену статуса и запросы чтения.
    /// </summary>
    [Fact]
    public async Task TicketCommandsAndQueriesEnforceOperatorAuthorizationAndCursorRules()
    {
        var store = new FakeTicketStore();
        using var provider = BuildFullProvider(store, new FakeSupportIntake(), new FakeTelegramGrants());
        var user = new SupportActor(Guid.NewGuid(), IsOperator: false);
        var admin = new SupportActor(Guid.NewGuid(), IsOperator: true);

        var createHandler = provider.GetRequiredService<ICommandHandler<CreateSupportTicketCommand, TicketDetail>>();
        var created = (await createHandler.Handle(new CreateSupportTicketCommand(user, "Оплата", "Двойное списание"), CancellationToken.None)).Value;
        var ticketId = created.Ticket.Id;
        var messageId = created.Messages.Items[0].Id;

        var addHandler = provider.GetRequiredService<ICommandHandler<AddTicketMessageCommand, SupportTicketView>>();
        var editHandler = provider.GetRequiredService<ICommandHandler<EditTicketMessageCommand, SupportTicketView>>();
        var deleteHandler = provider.GetRequiredService<ICommandHandler<DeleteTicketMessageCommand, SupportTicketView>>();
        var statusHandler = provider.GetRequiredService<ICommandHandler<ChangeTicketStatusCommand, SupportTicketView>>();

        Assert.True((await addHandler.Handle(new AddTicketMessageCommand(ticketId, user, "Прикладываю номер чека"), CancellationToken.None)).IsSuccess);
        Assert.True((await editHandler.Handle(new EditTicketMessageCommand(ticketId, messageId, user, "Исправленный текст"), CancellationToken.None)).IsSuccess);
        Assert.True((await deleteHandler.Handle(new DeleteTicketMessageCommand(ticketId, messageId, user), CancellationToken.None)).IsSuccess);

        var forbiddenStatus = await statusHandler.Handle(new ChangeTicketStatusCommand(ticketId, user, TicketStatus.InProgress), CancellationToken.None);
        Assert.True(forbiddenStatus.IsFailure);
        Assert.Equal("forbidden", forbiddenStatus.Error.Code);

        var allowedStatus = await statusHandler.Handle(new ChangeTicketStatusCommand(ticketId, admin, TicketStatus.InProgress, Version: 1), CancellationToken.None);
        Assert.True(allowedStatus.IsSuccess);
        Assert.Equal(TicketStatus.InProgress, allowedStatus.Value.Status);

        var boardHandler = provider.GetRequiredService<IQueryHandler<GetSupportBoardQuery, IReadOnlyList<SupportTicketView>>>();
        Assert.Single((await boardHandler.Handle(new GetSupportBoardQuery(user), CancellationToken.None)).Value);

        var historyHandler = provider.GetRequiredService<IQueryHandler<GetSupportHistoryQuery, TicketHistoryPage<SupportTicketView>>>();
        Assert.Equal("forbidden", (await historyHandler.Handle(new GetSupportHistoryQuery(user, All: true, new TicketPageRequest(20)), CancellationToken.None)).Error.Code);
        Assert.Equal(ErrorType.Validation, (await historyHandler.Handle(
            new GetSupportHistoryQuery(admin, All: true, new TicketPageRequest(20, new Cursor(BaseUtc, Guid.NewGuid()), new Cursor(BaseUtc, Guid.NewGuid()))),
            CancellationToken.None)).Error.Type);
        Assert.True((await historyHandler.Handle(new GetSupportHistoryQuery(admin, All: true, new TicketPageRequest(20)), CancellationToken.None)).IsSuccess);

        var detailHandler = provider.GetRequiredService<IQueryHandler<GetTicketDetailQuery, TicketDetail>>();
        Assert.Equal("forbidden", (await detailHandler.Handle(new GetTicketDetailQuery(ticketId, user, RequireOperator: true, new TicketPageRequest(20)), CancellationToken.None)).Error.Code);
        Assert.Equal("ticket_not_found", (await detailHandler.Handle(new GetTicketDetailQuery(Guid.NewGuid(), admin, RequireOperator: true, new TicketPageRequest(20)), CancellationToken.None)).Error.Code);
        Assert.True((await detailHandler.Handle(new GetTicketDetailQuery(ticketId, admin, RequireOperator: true, new TicketPageRequest(20)), CancellationToken.None)).IsSuccess);
    }

    /// <summary>
    /// Проверяет сценарии intake (XOR текст/аудио, чтение статуса) и выдачу одноразового Telegram-кода.
    /// </summary>
    [Fact]
    public async Task IntakeAndTelegramCommandsValidatePayloadAndMapNullToDomainErrors()
    {
        var intake = new FakeSupportIntake();
        var grants = new FakeTelegramGrants();
        using var provider = BuildFullProvider(new FakeTicketStore(), intake, grants);
        var authorId = Guid.NewGuid();

        var acceptHandler = provider.GetRequiredService<ICommandHandler<AcceptSupportIntakeCommand, SupportIntakeView>>();
        var getIntakeHandler = provider.GetRequiredService<IQueryHandler<GetSupportIntakeQuery, SupportIntakeView>>();
        var grantHandler = provider.GetRequiredService<ICommandHandler<IssueTelegramGrantCommand, string>>();

        using var audioStream = new MemoryStream([1, 2, 3]);
        var bothPayloads = await acceptHandler.Handle(
            new AcceptSupportIntakeCommand(authorId, "src-1", "Тема", "Текст", audioStream),
            CancellationToken.None);
        Assert.Equal(ErrorType.Validation, bothPayloads.Error.Type);

        var accepted = await acceptHandler.Handle(
            new AcceptSupportIntakeCommand(authorId, "src-2", "Голосовое", null, audioStream, TelegramChatId: 42),
            CancellationToken.None);
        Assert.True(accepted.IsSuccess);
        Assert.Equal(IntakeStatus.WaitingForTranscription, accepted.Value.Status);

        var readIntake = await getIntakeHandler.Handle(new GetSupportIntakeQuery(accepted.Value.Id, authorId), CancellationToken.None);
        Assert.True(readIntake.IsSuccess);

        var missingIntake = await getIntakeHandler.Handle(new GetSupportIntakeQuery(Guid.NewGuid(), authorId), CancellationToken.None);
        Assert.Equal("intake_not_found", missingIntake.Error.Code);

        var issuedCode = await grantHandler.Handle(new IssueTelegramGrantCommand(authorId), CancellationToken.None);
        Assert.True(issuedCode.IsSuccess);
        Assert.Equal("TG-CODE-1234", issuedCode.Value);

        grants.ReturnNull = true;
        var unavailable = await grantHandler.Handle(new IssueTelegramGrantCommand(authorId), CancellationToken.None);
        Assert.Equal("telegram_grant_unavailable", unavailable.Error.Code);
    }

    private static ServiceProvider BuildFullProvider(
        ISupportTicketStore store,
        ISupportIntake intake,
        ISupportTelegramGrants grants)
    {
        var services = new ServiceCollection();
        services.AddSingleton(store);
        services.AddSingleton(intake);
        services.AddSingleton(grants);
        services.AddSupportAllUseCases();

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });
    }

    private static MeterListener CreateMetricsListener(
        List<(string Handler, string Kind, string Outcome, string ErrorType)> recorded)
    {
        var listener = new MeterListener
        {
            InstrumentPublished = (instrument, meterListener) =>
            {
                if (instrument.Meter.Name == SupportApplicationMetrics.MeterName && instrument.Name == "support.cqrs.requests")
                {
                    meterListener.EnableMeasurementEvents(instrument);
                }
            }
        };

        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            string handler = string.Empty, kind = string.Empty, outcome = string.Empty, errorType = string.Empty;
            foreach (var tag in tags)
            {
                switch (tag.Key)
                {
                    case "handler": handler = tag.Value?.ToString() ?? string.Empty; break;
                    case "kind": kind = tag.Value?.ToString() ?? string.Empty; break;
                    case "outcome": outcome = tag.Value?.ToString() ?? string.Empty; break;
                    case "error_type": errorType = tag.Value?.ToString() ?? string.Empty; break;
                }
            }

            recorded.Add((handler, kind, outcome, errorType));
        });

        listener.Start();
        return listener;
    }

    private sealed class FakeTicketStore : ISupportTicketStore
    {
        private readonly Dictionary<Guid, Ticket> tickets = [];

        public int CreateCalls { get; private set; }

        public Task<IReadOnlyList<SupportTicketView>> ReadBoardAsync(SupportActor actor, CancellationToken cancellationToken)
        {
            IReadOnlyList<SupportTicketView> items = this.tickets.Values.Select(ToView).ToArray();
            return Task.FromResult(items);
        }

        public Task<TicketHistoryPage<SupportTicketView>> ReadHistoryAsync(Guid? authorId, TicketPageRequest page, CancellationToken cancellationToken)
        {
            var items = this.tickets.Values
                .Where(t => authorId is null || t.AuthorId == authorId)
                .Select(ToView)
                .ToArray();
            return Task.FromResult(new TicketHistoryPage<SupportTicketView>(items, null, null));
        }

        public Task<TicketDetail?> ReadAsync(Guid id, SupportActor actor, TicketPageRequest page, CancellationToken cancellationToken)
        {
            if (!this.tickets.TryGetValue(id, out var ticket))
            {
                return Task.FromResult<TicketDetail?>(null);
            }

            return Task.FromResult<TicketDetail?>(ToDetail(ticket));
        }

        public Task<Result<TicketDetail, DomainError>> CreateAsync(Ticket ticket, CancellationToken cancellationToken)
        {
            CreateCalls++;
            this.tickets[ticket.Id] = ticket;
            return Task.FromResult(Result.Success<TicketDetail, DomainError>(ToDetail(ticket)));
        }

        public Task<Result<SupportTicketView, DomainError>> ChangeAsync(
            Guid id,
            SupportActor actor,
            int? version,
            Func<Ticket, UnitResult<DomainError>> change,
            CancellationToken cancellationToken)
        {
            if (!this.tickets.TryGetValue(id, out var ticket))
            {
                return Task.FromResult(Result.Failure<SupportTicketView, DomainError>(SupportTicketErrors.NotFound()));
            }

            var result = change(ticket);
            return Task.FromResult(result.IsFailure
                ? Result.Failure<SupportTicketView, DomainError>(result.Error)
                : Result.Success<SupportTicketView, DomainError>(ToView(ticket)));
        }

        private static SupportTicketView ToView(Ticket ticket) => SupportTicketView.From(ticket, 1);

        private static TicketDetail ToDetail(Ticket ticket) =>
            new(
                ToView(ticket),
                new TicketHistoryPage<TicketMessageState>(
                    ticket.Snapshot().Messages,
                    null,
                    null));
    }

    private sealed class FakeSupportIntake : ISupportIntake
    {
        private readonly Dictionary<Guid, SupportIntakeView> intakes = [];

        public Task<SupportIntakeView?> AcceptAsync(
            Guid authorId,
            string sourceKey,
            string subject,
            string? text,
            Stream? audio,
            CancellationToken cancellationToken,
            long? telegramChatId = null)
        {
            var status = audio is not null ? IntakeStatus.WaitingForTranscription : IntakeStatus.Ready;
            var view = new SupportIntakeView(Guid.NewGuid(), status, null, null);
            this.intakes[view.Id] = view;
            return Task.FromResult<SupportIntakeView?>(view);
        }

        public Task<SupportIntakeView?> ReadAsync(Guid id, Guid authorId, CancellationToken cancellationToken)
        {
            this.intakes.TryGetValue(id, out var view);
            return Task.FromResult(view);
        }
    }

    private sealed class FakeTelegramGrants : ISupportTelegramGrants
    {
        public bool ReturnNull { get; set; }

        public Task<string?> IssueAsync(Guid authorId, CancellationToken cancellationToken) =>
            Task.FromResult<string?>(ReturnNull ? null : "TG-CODE-1234");
    }
}
