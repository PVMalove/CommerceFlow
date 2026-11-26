using Amazon.Runtime;
using Amazon.S3;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.Images;

namespace ProductsFlow.Catalog.Storage;

/// <summary>
/// Регистрирует S3/MinIO адаптер изображений Catalog (<see cref="MinioProductImageStorage"/>) с двумя
/// долгоживущими <c>Singleton</c>-клиентами <see cref="IAmazonS3"/> (<c>Endpoint</c> + <c>PublicEndpoint</c>)
/// и синхронизирует настройки <see cref="CatalogStorageOptions"/> с прикладными <see cref="ProductImageStorageOptions"/>.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует и валидирует на старте S3/MinIO-хранилище изображений для доступа через <see cref="IOptionsMonitor{TOptions}"/>.
    /// </summary>
    /// <param name="services">Коллекция сервисов DI.</param>
    /// <param name="sectionName">Секция конфигурации объектного хранилища.</param>
    /// <param name="configureOptions">Опциональное программное переопределение параметров.</param>
    /// <returns>Та же коллекция сервисов для цепочки регистраций.</returns>
    public static IServiceCollection AddCatalogStorage(
        this IServiceCollection services,
        string sectionName = CatalogStorageOptions.SectionName,
        Action<CatalogStorageOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);

        var optionsBuilder = services.AddOptions<CatalogStorageOptions>()
            .BindConfiguration(sectionName)
            .ValidateDataAnnotations()
            .Validate(
                options => options.Endpoint is { IsAbsoluteUri: true }
                           && options.PublicEndpoint is { IsAbsoluteUri: true },
                "Storage Endpoint and PublicEndpoint must be absolute URIs.")
            .ValidateOnStart();
        if (configureOptions is not null)
        {
            optionsBuilder.Configure(configureOptions);
        }

        // Синхронизируем прикладные ProductImageStorageOptions с единой секцией CatalogStorage без дублирования конфига.
        services.AddOptions<ProductImageStorageOptions>()
            .Configure<IOptionsMonitor<CatalogStorageOptions>>((appOptions, storageMonitor) =>
            {
                var storage = storageMonitor.CurrentValue;
                appOptions.BucketName = storage.BucketName;
                appOptions.PresignedUrlExpiry = TimeSpan.FromSeconds(storage.PresignedUrlTtlSeconds);
                appOptions.SeedKeyPrefix = storage.SeedKeyPrefix;
            });

        services.AddSingleton(provider =>
        {
            var monitor = provider.GetRequiredService<IOptionsMonitor<CatalogStorageOptions>>();
            var options = monitor.CurrentValue;
            var internalClient = CreateClient(options.Endpoint!, options);
            var publicClient = CreateClient(options.PublicEndpoint!, options);
            return new MinioProductImageStorage(internalClient, publicClient, monitor, ownsClients: true);
        });

        services.AddSingleton<IProductImageStorage>(provider =>
            provider.GetRequiredService<MinioProductImageStorage>());
        services.AddSingleton<IProductImageUrlBuilder>(provider =>
            provider.GetRequiredService<MinioProductImageStorage>());

        return services;
    }

    private static AmazonS3Client CreateClient(Uri endpoint, CatalogStorageOptions options)
    {
        var credentials = new BasicAWSCredentials(options.AccessKey, options.SecretKey);
        var config = new AmazonS3Config
        {
            ServiceURL = endpoint.ToString(),
            ForcePathStyle = options.ForcePathStyle,
            AuthenticationRegion = "us-east-1",
            UseHttp = endpoint.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase)
        };
        return new AmazonS3Client(credentials, config);
    }
}
