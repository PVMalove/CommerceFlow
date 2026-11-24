using ProductsFlow.Kernel.Domain.Pagination;

namespace ProductsFlow.Kernel.Platform.Pagination;

/// <summary>
/// Страница элементов с курсорами навигации.
/// </summary>
/// <param name="Items">Элементы страницы; пустая коллекция означает отсутствие совпадений.</param>
/// <param name="PageInfo">Навигация и сведения о странице.</param>
/// <typeparam name="T">Тип элементов страницы.</typeparam>
public sealed record Page<T>(IReadOnlyList<T> Items, PageInfo PageInfo)
{
    /// <summary>
    /// Преобразует элементы страницы, сохраняя сведения о навигации.
    /// </summary>
    /// <param name="map">Преобразование каждого элемента страницы; сведения о навигации сохраняются.</param>
    /// <typeparam name="U">Тип элементов после преобразования.</typeparam>
    /// <returns>Новая страница с преобразованными элементами и прежними сведениями о навигации.</returns>
    public Page<U> Map<U>(Func<T, U> map) => new(Items.Select(map).ToArray(), PageInfo);
}
