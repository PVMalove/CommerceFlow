namespace ProductsFlow.Kernel.Platform.Pagination;

/// <summary>
/// Страница элементов со смещением и сведениями об общем количестве.
/// </summary>
/// <param name="Items">Элементы страницы; пустая коллекция означает отсутствие совпадений.</param>
/// <param name="PageInfo">Навигация и сведения о странице.</param>
/// <typeparam name="T">Тип элементов страницы.</typeparam>
public sealed record OffsetPage<T>(IReadOnlyList<T> Items, OffsetPageInfo PageInfo)
{
    /// <summary>
    /// Преобразует элементы страницы, сохраняя сведения о навигации.
    /// </summary>
    /// <param name="map">Преобразование каждого элемента страницы; сведения о навигации сохраняются.</param>
    /// <typeparam name="U">Тип элементов после преобразования.</typeparam>
    /// <returns>Новая страница с преобразованными элементами и прежними сведениями о навигации.</returns>
    public OffsetPage<U> Map<U>(Func<T, U> map) => new(Items.Select(map).ToArray(), PageInfo);
}
