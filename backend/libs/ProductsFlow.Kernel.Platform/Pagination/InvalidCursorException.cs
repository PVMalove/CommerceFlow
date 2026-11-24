namespace ProductsFlow.Kernel.Platform.Pagination;

/// <summary>
/// Ошибка формата или содержимого курсора пагинации.
/// </summary>
/// <param name="inner">Исходная причина ошибки; <c>null</c> означает отсутствие вложенного исключения.</param>
public sealed class InvalidCursorException(Exception? inner = null)
    : FormatException("Некорректный курсор пагинации", inner);
