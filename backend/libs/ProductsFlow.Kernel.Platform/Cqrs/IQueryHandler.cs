using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Kernel.Platform.Cqrs;

/// <summary>
/// Обработчик запроса чтения CQRS (без MediatR, декораторы подключаются через Scrutor).
/// </summary>
/// <typeparam name="TQuery">Тип запроса.</typeparam>
/// <typeparam name="TResponse">Тип возвращаемой модели чтения.</typeparam>
public interface IQueryHandler<in TQuery, TResponse>
    where TQuery : IQuery<TResponse>
{
    /// <summary>
    /// Выполняет чтение и возвращает результат; <paramref name="cancellationToken"/> обязателен.
    /// </summary>
    /// <param name="query">Параметры запроса.</param>
    /// <param name="cancellationToken">Обязательный токен отмены операции.</param>
    /// <returns>Успешная модель чтения либо ожидаемая ошибка.</returns>
    Task<Result<TResponse, DomainError>> Handle(TQuery query, CancellationToken cancellationToken);
}
