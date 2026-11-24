namespace ProductsFlow.Kernel.Platform.Cqrs;

/// <summary>
/// Маркер прикладного запроса чтения CQRS с возвращаемым значением <typeparamref name="TResponse"/>.
/// </summary>
/// <typeparam name="TResponse">Тип результата успешного чтения.</typeparam>
public interface IQuery<TResponse>;
