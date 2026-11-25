using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Order.Application.Abstractions;

/// <summary>
/// Получает авторитетную цену от каталога от имени покупателя.
/// </summary>
public interface ICheckoutQuoteProvider
{
    /// <summary>
    /// Возвращает цену единицы доступного для оформления товара; не доверяет цене из клиентского запроса.
    /// </summary>
    /// <param name="productId">Идентификатор товара серверной корзины.</param>
    /// <param name="quantity">Положительное количество единиц товара.</param>
    /// <param name="bearerToken">Токен покупателя, передаваемый в каталог; не журналируется.</param>
    /// <param name="cancellationToken">Токен отмены запроса к каталогу.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой содержит цену единицы в копейках либо ошибку недоступности или отказа каталога.</returns>
    Task<Result<long, DomainError>> GetUnitPriceKopecksAsync(Guid productId, int quantity, string bearerToken,
        CancellationToken cancellationToken = default);
}
