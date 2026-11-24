namespace ProductsFlow.Catalog.Application.Images;

/// <summary>
/// Результат загрузки или замены изображения товара.
/// </summary>
/// <param name="Replaced"><c>true</c>, если существующее изображение было заменено; <c>false</c> при первичной загрузке.</param>
public sealed record ProductImageMutationView(bool Replaced);
