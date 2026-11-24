using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Kernel.Platform.Cqrs;

/// <summary>
/// Обработчик команды CQRS без возвращаемого значения (без MediatR, декораторы подключаются через Scrutor).
/// </summary>
/// <typeparam name="TCommand">Тип команды.</typeparam>
public interface ICommandHandler<in TCommand>
    where TCommand : ICommand
{
    /// <summary>
    /// Выполняет команду; <paramref name="cancellationToken"/> обязателен для сквозной отмены I/O и транзакций.
    /// </summary>
    /// <param name="command">Входные данные команды.</param>
    /// <param name="cancellationToken">Обязательный токен отмены операции.</param>
    /// <returns>Результат выполнения команды либо доменная/прикладная ошибка.</returns>
    Task<UnitResult<DomainError>> Handle(TCommand command, CancellationToken cancellationToken);
}


/// <summary>
/// Обработчик команды CQRS с возвращаемым значением <typeparamref name="TResponse"/>
/// </summary>
/// <typeparam name="TCommand">Тип команды.</typeparam>
/// <typeparam name="TResponse">Тип результата успешного выполнения.</typeparam>
public interface ICommandHandler<in TCommand, TResponse>
    where TCommand : ICommand<TResponse>
{
    /// <summary>
    /// Выполняет команду и возвращает результат; <paramref name="cancellationToken"/> обязателен.
    /// </summary>
    /// <param name="command">Входные данные команды.</param>
    /// <param name="cancellationToken">Обязательный токен отмены операции.</param>
    /// <returns>Успешное значение <typeparamref name="TResponse"/> либо доменная/прикладная ошибка.</returns>
    Task<Result<TResponse, DomainError>> Handle(TCommand command, CancellationToken cancellationToken);
}

