namespace ProductsFlow.Kernel.Platform.Cqrs;

/// <summary>
/// Маркер прикладной команды CQRS без возвращаемого значения (возвращает <see cref="CSharpFunctionalExtensions.UnitResult{E}"/>).
/// </summary>
public interface ICommand;
