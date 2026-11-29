using Amazon.Runtime;
using Amazon.S3;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Kernel.Platform.Resilience;
using ProductsFlow.Messaging.RabbitMq;
using ProductsFlow.Persistence.Postgres.Outbox;
using ProductsFlow.Security.Identity;
using ProductsFlow.Support.Application.Identity;
using ProductsFlow.Support.Application.Intakes;
using ProductsFlow.Support.Application.Realtime;
using ProductsFlow.Support.Application.Telegram;
using ProductsFlow.Support.Application.Tickets;
using ProductsFlow.Support.Infrastructure.Audio;
using ProductsFlow.Support.Infrastructure.History;
using ProductsFlow.Support.Infrastructure.Intakes;
using ProductsFlow.Support.Infrastructure.Identity;
using ProductsFlow.Support.Infrastructure.Messaging;
using ProductsFlow.Support.Infrastructure.Persistence;
using ProductsFlow.Support.Infrastructure.Privacy;
using ProductsFlow.Support.Infrastructure.Telegram;
using ProductsFlow.Support.Infrastructure.Tickets;
using RabbitMQ.Client;
using StackExchange.Redis;

namespace ProductsFlow.Support.Infrastructure;

/// <summary>
/// Подключает хранилище, транспорт и фоновые процессы Support.
/// </summary>
public static class SupportInfrastructure
{
    /// <summary>
    /// Подключает PostgreSQL и транзакционную запись доменных событий с опциональной маршрутизацией read-only запросов
    /// на выделенную read-replica (<paramref name="readOnlyConnectionString"/>).
    /// </summary>
    public static void AddSupportStorage(
        this IServiceCollection services,
        string connectionString,
        string? readOnlyConnectionString = null)
    {
        var effectivePrimary = BuildEffectiveConnectionString(connectionString);

        services.AddDbContext<SupportDbContext>(options => options.UseNpgsql(effectivePrimary,
            postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "support")));
        services.AddSingleton(_ => NpgsqlDataSource.Create(effectivePrimary));
        services.AddSingleton<IOutboxTransactionFactory, PostgresOutboxFactory>();
        services.AddScoped<ITransactionalEventOutbox, PostgresTransactionalEventOutbox<SupportDbContext>>();

        var hasReplica = !string.IsNullOrWhiteSpace(readOnlyConnectionString)
            && !string.Equals(readOnlyConnectionString.Trim(), connectionString.Trim(), StringComparison.Ordinal);
        if (hasReplica)
        {
            var effectiveReadOnly = BuildEffectiveConnectionString(readOnlyConnectionString!);
            var readOnlyOptions = new DbContextOptionsBuilder<SupportDbContext>()
                .UseNpgsql(effectiveReadOnly, postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "support"))
                .Options;
            services.AddSingleton(new SupportReadOnlyDbContextFactory(readOnlyOptions));
        }
        else
        {
            services.AddSingleton(new SupportReadOnlyDbContextFactory());
        }
    }

    private static string BuildEffectiveConnectionString(string connectionString)
    {
        var connection = new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = "support,public" };
        if (!connection.ShouldSerialize("Maximum Pool Size"))
        {
            connection.MaxPoolSize = 100;
        }

        if (!connection.ShouldSerialize("Minimum Pool Size"))
        {
            connection.MinPoolSize = Math.Min(5, connection.MaxPoolSize);
        }

        if (!connection.ShouldSerialize("Command Timeout"))
        {
            connection.CommandTimeout = 30;
        }

        return connection.ConnectionString;
    }

    /// <summary>
    /// Подключает клиент приватного бакета с оригиналами аудио.
    /// </summary>
    public static void AddSupportAudio(this IServiceCollection services, IConfiguration settings)
    {
        services.AddSingleton<IAmazonS3>(_ => new AmazonS3Client(
            new BasicAWSCredentials(Required("Audio:AccessKey"), Required("Audio:SecretKey")),
            new AmazonS3Config
            {
                ServiceURL = Required("Audio:Endpoint"),
                ForcePathStyle = true,
                AuthenticationRegion = settings["Audio:Region"] ?? "us-east-1",
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
                Timeout = TimeSpan.FromSeconds(20),
                MaxErrorRetry = 0
            }));
        services.AddSingleton<SupportAudioStore>();
        string Required(string name) => ReadSetting(settings, name);
    }

    /// <summary>
    /// Подключает прикладные порты, MassTransit, Redis и фоновые обработчики Support.
    /// </summary>
    public static void AddSupportRuntime(this IServiceCollection services, IConfiguration settings, bool runWorkers)
    {
        var rabbitAddress = new Uri(Required("RabbitMq:Address"));
        var rabbitUsername = Required("RabbitMq:Username");
        var rabbitPassword = Required("RabbitMq:Password");
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IConnectionMultiplexer>(_ =>
        {
            var options = ConfigurationOptions.Parse(Required("Redis:Connection"));
            options.AbortOnConnectFail = false;
            return ConnectionMultiplexer.Connect(options);
        });
        services.AddSingleton<SupportRedis>();
        services.AddScoped<SupportTicketQueue>();
        services.AddScoped<ISupportIntake, SupportIntake>();
        services.AddScoped<SupportTelegramGrants>();
        services.AddScoped<ISupportTelegramGrants>(provider => provider.GetRequiredService<SupportTelegramGrants>());
        services.AddScoped<ISupportTicketStore, PostgresSupportTicketStore>();
        services.AddSingleton<ISupportBoardSignals, RedisBoardSignals>();
        services.Configure<MassTransitHostOptions>(host =>
        {
            host.WaitUntilStarted = true;
            host.StartTimeout = TimeSpan.FromSeconds(30);
            host.StopTimeout = TimeSpan.FromSeconds(30);
        });
        services.AddMassTransit(bus =>
        {
            if (runWorkers)
            {
                bus.AddConsumer<DeleteSupportAudioConsumer>()
                    .Endpoint(endpoint => endpoint.Name = DeleteSupportAudioConsumer.QueueName);
                bus.AddConsumer<CreateSupportTicketConsumer>()
                    .Endpoint(endpoint => endpoint.Name = SupportTicketQueue.Name);
                bus.AddConsumer<SupportBoardChangedConsumer>()
                    .Endpoint(endpoint => endpoint.Name = SupportTicketQueue.BoardName);
            }

            bus.AddEntityFrameworkOutbox<SupportDbContext>(outbox =>
            {
                outbox.UsePostgres(enableSchemaCaching: false);
                outbox.UseBusOutbox();
                outbox.QueryDelay = TimeSpan.FromMilliseconds(500);
                outbox.DuplicateDetectionWindow = TimeSpan.FromDays(7);
            });
            bus.AddConfigureEndpointsCallback((context, name, endpoint) =>
            {
                endpoint.ConfigureConsumeTopology = false;

                if (name == SupportTicketQueue.Name)
                {
                    endpoint.UseMessageRetry(retry =>
                    {
                        retry.Handle<NpgsqlException>(exception => exception.IsTransient);
                        retry.Handle<DbUpdateException>(exception =>
                            exception.InnerException is NpgsqlException { IsTransient: true } or PostgresException
                            {
                                SqlState: PostgresErrorCodes.UniqueViolation,
                                ConstraintName: "AK_InboxState_MessageId_ConsumerId"
                            });
                        retry.Intervals(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(500),
                            TimeSpan.FromSeconds(1));
                    });
                    endpoint.UseEntityFrameworkOutbox<SupportDbContext>(context);
                }
                else if (name == SupportTicketQueue.BoardName)
                {
                    endpoint.UseMessageRetry(retry =>
                    {
                        retry.Handle<RedisException>();
                        retry.Interval(3, TimeSpan.FromSeconds(1));
                    });
                }
                else
                {
                    endpoint.UseMessageRetry(retry => retry.Intervals(
                        TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30)));
                }
            });
            bus.UsingRabbitMq((context, transport) =>
            {
                transport.Host(rabbitAddress, host =>
                {
                    host.Username(rabbitUsername);
                    host.Password(rabbitPassword);
                });

                transport.ConfigureEndpoints(context);
            });
        });
        if (runWorkers)
        {
            var eventAddress = new UriBuilder(rabbitAddress)
            {
                Scheme = rabbitAddress.Scheme is "amqps" or "rabbitmqs" ? "amqps" : "amqp"
            }.Uri;
            services.AddSingleton<IConnectionFactory>(_ => new ConnectionFactory
            {
                Uri = eventAddress,
                UserName = rabbitUsername,
                Password = rabbitPassword,
                RequestedConnectionTimeout = TimeSpan.FromSeconds(10),
                AutomaticRecoveryEnabled = false
            });
            services.AddRabbitMqEventConsumers().AddRabbitMqOutboxTransport();
            services.AddScoped<ApplySupportUserDeletion>();
            services.AddHostedService<SupportIdentityDeletionWorker>();
            services.AddHostedService<SupportDomainOutboxWorker>();
            var whisperUri = new Uri(Required("Whisper:BaseAddress"));
            services.AddHttpClient<WhisperClient>(client =>
            {
                client.BaseAddress = whisperUri;
                client.Timeout = TimeSpan.FromSeconds(150);
                client.MaxResponseContentBufferSize = 64 * 1024;
            }).ConfigurePrimaryHttpMessageHandler(NoRedirects).RemoveAllLoggers();
            services.AddHttpClient<SupportTelegramClient>(client =>
            {
                client.BaseAddress = new Uri(settings["Telegram:BaseAddress"] ?? "https://api.telegram.org/");
                client.Timeout = TimeSpan.FromSeconds(35);
                client.MaxResponseContentBufferSize = 1024 * 1024;
            }).ConfigurePrimaryHttpMessageHandler(NoRedirects).RemoveAllLoggers();
            services.AddScoped<TranscribeSupportVoice>();
            services.AddScoped<SupportTelegramNotifications>();
            services.AddHostedService<SupportVoiceWorker>();
            services.AddHostedService<SupportTelegramPollingWorker>();
            services.AddHostedService<SupportTelegramNotificationWorker>();
        }

        string Required(string name) => ReadSetting(settings, name);
    }

    /// <summary>
    /// Применяет миграции Support явной командой.
    /// </summary>
    public static Task MigrateSupportAsync(this IServiceProvider services,
        CancellationToken cancellationToken = default)
    {
        return services.GetRequiredService<SupportDbContext>().Database.MigrateAsync(cancellationToken);
    }

    /// <summary>
    /// Проверяет схему перед запуском и обслуживанием.
    /// </summary>
    public static async Task VerifySupportSchemaAsync(this IServiceProvider services,
        CancellationToken cancellationToken = default)
    {
        var database = services.GetRequiredService<SupportDbContext>();
        if ((await database.Database.GetPendingMigrationsAsync(cancellationToken)).Any())
        {
            throw new InvalidOperationException("Apply Support migrations with --migrate.");
        }
    }

    /// <summary>
    /// Создаёт приватный бакет и правило хранения оригиналов.
    /// </summary>
    public static Task PrepareSupportAudioAsync(this IServiceProvider services,
        CancellationToken cancellationToken = default)
    {
        return services.GetRequiredService<SupportAudioStore>().PrepareAsync(cancellationToken);
    }

    /// <summary>
    /// Читает снимок Python Support и переносит отсутствующие обращения.
    /// </summary>
    public static async Task<int> ImportSupportHistoryAsync(this IServiceProvider services, string sourceConnection,
        CancellationToken cancellationToken = default)
    {
        var readOnly = new NpgsqlConnectionStringBuilder(sourceConnection)
            { Options = "-c default_transaction_read_only=on" };
        var options = new DbContextOptionsBuilder<LegacySupportDbContext>().UseNpgsql(readOnly.ConnectionString)
            .Options;
        await using var source = new LegacySupportDbContext(options);
        return await new ImportSupportHistory(source, services.GetRequiredService<SupportDbContext>())
            .RunAsync(cancellationToken);
    }

    /// <summary>
    /// Подключает локальный верификатор JWT Keycloak, Standard Token Exchange и HTTP-клиент профиля Identity
    /// (либо переходный legacy-режим при <c>Support:AllowLegacyIdentityTokens=true</c>).
    /// </summary>
    /// <param name="services">Регистрации хоста Support.</param>
    /// <param name="settings">Параметры проверки токена и клиента Keycloak.</param>
    /// <param name="identityUri">Доверенный адрес Identity.</param>
    /// <param name="allowLoopbackHttp">Разрешает HTTP на loopback только для локальных и тестовых запусков.</param>
    public static void AddSupportIdentity(
        this IServiceCollection services,
        IConfiguration settings,
        Uri identityUri,
        bool allowLoopbackHttp = false)
    {
        if (settings.GetValue("Support:AllowLegacyIdentityTokens", false))
        {
            services.AddIdentityTokenVerification(options =>
            {
                settings.GetSection("Identity:Token").Bind(options);
                options.BaseAddress = identityUri;
            });
        }
        else
        {
            if (identityUri.Scheme != Uri.UriSchemeHttps
                && !(allowLoopbackHttp && identityUri.IsLoopback && identityUri.Scheme == Uri.UriSchemeHttp))
            {
                throw new InvalidOperationException("The Identity profile endpoint requires HTTPS in Keycloak mode.");
            }

            var authority = settings["Keycloak:Authority"] ?? "";
            var supportAudience = settings["Keycloak:SupportAudience"] ?? "support-api";
            var identityAudience = settings["Keycloak:IdentityAudience"] ?? "identity-api";
            var profileAudience = settings["Keycloak:ProfileAudience"] ?? "identity-profile";
            var profileScope = settings["Keycloak:ProfileScope"] ?? "identity-profile";
            if (string.IsNullOrWhiteSpace(supportAudience) || string.IsNullOrWhiteSpace(profileAudience)
                                                           || string.Equals(supportAudience, identityAudience,
                                                               StringComparison.Ordinal)
                                                           || string.Equals(profileAudience, identityAudience,
                                                               StringComparison.Ordinal)
                                                           || string.Equals(supportAudience, profileAudience,
                                                               StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "Support, Identity API and Identity profile require distinct OIDC audiences.");
            }

            services.AddKeycloakTokenVerification(authority, supportAudience, allowLoopbackHttp);
            services.AddOptions<SupportKeycloakExchangeOptions>()
                .Configure(options =>
                {
                    options.Authority = Uri.TryCreate(authority, UriKind.Absolute, out var realm) ? realm : null;
                    options.ClientId = supportAudience;
                    options.ClientSecret = settings["Keycloak:SupportClientSecret"] ?? "";
                    options.Audience = profileAudience;
                    options.Scope = profileScope;
                })
                .Validate(options => options.Authority is { IsAbsoluteUri: true } uri && uri.UserInfo.Length == 0
                        && uri.Query.Length == 0 && uri.Fragment.Length == 0 && !uri.AbsolutePath.EndsWith('/')
                        && (uri.Scheme == Uri.UriSchemeHttps ||
                            (allowLoopbackHttp && uri.IsLoopback && uri.Scheme == Uri.UriSchemeHttp))
                        && !string.IsNullOrWhiteSpace(options.ClientId) &&
                        !string.IsNullOrWhiteSpace(options.ClientSecret)
                        && !string.IsNullOrWhiteSpace(options.Audience) && !string.IsNullOrWhiteSpace(options.Scope)
                        && !string.Equals(options.Audience, options.ClientId, StringComparison.Ordinal),
                    "Keycloak token exchange requires the realm, Support client credentials and a separate profile audience.")
                .ValidateOnStart();

            var exchangeCircuitBreaker = new ProductsFlowCircuitBreaker("support-keycloak-exchange");
            services.AddHttpClient<SupportKeycloakTokenExchange>(client =>
            {
                client.Timeout = TimeSpan.FromSeconds(3);
                client.MaxResponseContentBufferSize = 64 * 1024;
                client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            }).ConfigurePrimaryHttpMessageHandler(NoRedirectsSockets)
            .AddHttpMessageHandler(() => new ProductsFlowHttpResilienceHandler(
                exchangeCircuitBreaker,
                new ProductsFlowHttpResilienceOptions { MaxRetries = 0 }))
            .RemoveAllLoggers();
        }

        services.AddSingleton<SupportIdentityResolutionCache>();
        var identityCircuitBreaker = new ProductsFlowCircuitBreaker("support-identity");
        services.AddHttpClient<ISupportIdentity, SupportIdentityGateway>(client =>
        {
            client.BaseAddress = identityUri;
            client.Timeout = TimeSpan.FromSeconds(5);
            client.MaxResponseContentBufferSize = 64 * 1024;
        }).ConfigurePrimaryHttpMessageHandler(NoRedirectsSockets)
        .AddHttpMessageHandler(() => new ProductsFlowHttpResilienceHandler(
            identityCircuitBreaker,
            new ProductsFlowHttpResilienceOptions { MaxRetries = 2, RetryOnlyIdempotentMethods = true }))
        .RemoveAllLoggers();
    }

    private static string ReadSetting(IConfiguration settings, string name)
    {
        return settings[name] is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"Configure {name}.");
    }

    private static HttpClientHandler NoRedirects()
    {
        return new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
    }

    private static SocketsHttpHandler NoRedirectsSockets()
    {
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };
    }
}
