namespace ProductsFlow.Catalog.Application.Images;

/// <summary>
/// Транспортно-независимый ответ запроса изображения товара со временной подписанной ссылкой.
/// </summary>
/// <param name="ImageUrl">Временный подписанный URL объекта в S3/MinIO.</param>
/// <param name="UpdatedAtUtc">Время последнего обновления метаданных изображения в UTC.</param>
public sealed record ProductImageView(string ImageUrl, DateTimeOffset UpdatedAtUtc);
