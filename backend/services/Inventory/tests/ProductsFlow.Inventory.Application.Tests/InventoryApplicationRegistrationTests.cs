using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ProductsFlow.Inventory.Application;
using ProductsFlow.Inventory.Application.Reservations;

namespace ProductsFlow.Inventory.Application.Tests;

/// <summary>
/// Базовые модульные проверки DI-регистрации и валидации параметров прикладного слоя <c>ProductsFlow.Inventory.Application</c>.
/// </summary>
public sealed class InventoryApplicationRegistrationTests
{
    /// <summary>
    /// Проверяет, что <see cref="Inject.AddInventoryUseCases"/> валидирует положительный TTL резерва.
    /// </summary>
    [Fact]
    public void AddInventoryUseCasesValidatesPositiveReservationTtl()
    {
        var services = new ServiceCollection();
        services.AddInventoryUseCases(options => options.TimeToLiveMinutes = 0);

        using var provider = services.BuildServiceProvider();
        Assert.Throws<OptionsValidationException>(() =>
            provider.GetRequiredService<IOptions<InventoryReservationOptions>>().Value);
    }

    /// <summary>
    /// Проверяет дефолтное значение TTL резерва (15 минут) при регистрации через <see cref="Inject.AddInventoryUseCases"/>.
    /// </summary>
    [Fact]
    public void AddInventoryUseCasesDefaultsToFifteenMinutesTtl()
    {
        var services = new ServiceCollection();
        services.AddInventoryUseCases();

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<InventoryReservationOptions>>().Value;
        Assert.Equal(15, options.TimeToLiveMinutes);
    }
}
