using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace ProductsFlow.Order.Infrastructure.Tests;

/// <summary>
/// Поднимает локальный HTTP Catalog без подмены сетевого транспорта клиента.
/// </summary>
internal sealed class CatalogHttpTestHost : IAsyncDisposable
{
    private readonly WebApplication application;

    private CatalogHttpTestHost(WebApplication application) => this.application = application;

    internal Uri Address => new(this.application.Urls.Single());

    internal static async Task<CatalogHttpTestHost> StartAsync(RequestDelegate handler)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var application = builder.Build();
        application.Run(handler);
        try
        {
            await application.StartAsync();
            return new CatalogHttpTestHost(application);
        }
        catch
        {
            await application.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Останавливает HTTP-сервер и освобождает занятый TCP-порт.
    /// </summary>
    /// <returns>Задача <see cref="ValueTask"/>, которая завершается после остановки хоста.</returns>
    public async ValueTask DisposeAsync()
    {
        await this.application.StopAsync();
        await this.application.DisposeAsync();
    }
}
