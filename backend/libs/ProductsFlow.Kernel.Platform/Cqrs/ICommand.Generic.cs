namespace ProductsFlow.Kernel.Platform.Cqrs;

/// <summary>
/// Маркер прикладной команды CQRS с возвращаемым значением <typeparamref name="TResponse"/>.
/// </summary>
/// <typeparam name="TResponse">Тип результата успешного выполнения команды.</typeparam>
public interface ICommand<TResponse>;
