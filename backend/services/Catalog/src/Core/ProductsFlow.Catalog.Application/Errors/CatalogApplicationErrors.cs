using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Catalog.Application.Errors;

/// <summary>
/// Ожидаемые отказы прикладных сценариев Catalog с устойчивыми кодами Python-контрактов.
/// </summary>
public static class CatalogApplicationErrors
{
    /// <summary>
    /// Возвращает отказ: товар не найден.
    /// </summary>
    /// <returns>Ошибка с кодом <c>PRODUCT_NOT_FOUND</c>.</returns>
    public static DomainError ProductNotFound()
    {
        return DomainError.NotFound("PRODUCT_NOT_FOUND", "Товар не найден");
    }

    /// <summary>
    /// Возвращает отказ: нет прав на этот товар.
    /// </summary>
    /// <returns>Ошибка с кодом <c>PRODUCT_ACCESS_DENIED</c>.</returns>
    public static DomainError ProductAccessDenied()
    {
        return DomainError.Forbidden("PRODUCT_ACCESS_DENIED", "Нет прав на этот товар");
    }

    /// <summary>
    /// Возвращает отказ: у товара отсутствует изображение.
    /// </summary>
    /// <returns>Ошибка с кодом <c>PRODUCT_IMAGE_NOT_FOUND</c>.</returns>
    public static DomainError ProductImageNotFound()
    {
        return DomainError.NotFound("PRODUCT_IMAGE_NOT_FOUND", "У товара нет картинки!");
    }

    /// <summary>
    /// Возвращает отказ: неподдерживаемый MIME-тип загружаемого изображения.
    /// </summary>
    /// <returns>Ошибка с кодом <c>PRODUCT_IMAGE_UNSUPPORTED_MEDIA_TYPE</c>.</returns>
    public static DomainError UnsupportedImageMediaType()
    {
        return DomainError.Validation(
            "PRODUCT_IMAGE_UNSUPPORTED_MEDIA_TYPE",
            "Допустимы только JPEG, PNG, WEBP форматы",
            "content_type");
    }

    /// <summary>
    /// Возвращает отказ: файл изображения превышает допустимый лимит размера (5 МБ).
    /// </summary>
    /// <returns>Ошибка с кодом <c>PRODUCT_IMAGE_TOO_LARGE</c>.</returns>
    public static DomainError ImageTooLarge()
    {
        return DomainError.Validation("PRODUCT_IMAGE_TOO_LARGE", "Файл больше 5 МБ", "file");
    }

    /// <summary>
    /// Возвращает отказ: поток содержимого изображения отсутствует или недоступен для чтения.
    /// </summary>
    /// <returns>Ошибка с кодом <c>PRODUCT_IMAGE_INVALID_CONTENT</c>.</returns>
    public static DomainError InvalidImageStream()
    {
        return DomainError.Validation(
            "PRODUCT_IMAGE_INVALID_CONTENT",
            "Содержимое изображения должно быть доступным непустым потоком",
            "file");
    }

    /// <summary>
    /// Возвращает отказ: identity-service недоступен.
    /// </summary>
    /// <returns>Ошибка с кодом <c>IDENTITY_UNAVAILABLE</c>.</returns>
    public static DomainError IdentityUnavailable()
    {
        return DomainError.Failure("IDENTITY_UNAVAILABLE", "identity-service недоступен");
    }

    /// <summary>
    /// Возвращает отказ: товар не найден для checkout quote.
    /// </summary>
    /// <returns>Ошибка с кодом <c>CHECKOUT_QUOTE_PRODUCT_NOT_FOUND</c>.</returns>
    public static DomainError CheckoutProductNotFound()
    {
        return DomainError.NotFound("CHECKOUT_QUOTE_PRODUCT_NOT_FOUND", "Товар не найден");
    }

    /// <summary>
    /// Возвращает отказ: товар недоступен для оформления (владелец неактивен).
    /// </summary>
    /// <returns>Ошибка с кодом <c>CHECKOUT_QUOTE_PRODUCT_HIDDEN</c>.</returns>
    public static DomainError CheckoutProductHidden()
    {
        return DomainError.NotFound("CHECKOUT_QUOTE_PRODUCT_HIDDEN", "Товар недоступен для оформления");
    }

    /// <summary>
    /// Возвращает отказ: товар деактивирован.
    /// </summary>
    /// <returns>Ошибка с кодом <c>CHECKOUT_QUOTE_PRODUCT_INACTIVE</c>.</returns>
    public static DomainError CheckoutProductInactive()
    {
        return DomainError.Conflict("CHECKOUT_QUOTE_PRODUCT_INACTIVE", "Товар деактивирован");
    }

    /// <summary>
    /// Возвращает отказ: цена не может быть представлена целым числом копеек.
    /// </summary>
    /// <returns>Ошибка с кодом <c>INVALID_CHECKOUT_PRICE</c>.</returns>
    public static DomainError InvalidCheckoutPrice()
    {
        return DomainError.Validation(
            "INVALID_CHECKOUT_PRICE",
            "Цена не может быть представлена целым числом копеек");
    }

    /// <summary>
    /// Возвращает отказ при одновременной передаче обоих направлений курсорной навигации.
    /// </summary>
    /// <returns>Ошибка запроса с кодом <c>PRODUCT_LIST_CURSOR_CONFLICT</c>.</returns>
    public static DomainError ListCursorConflict()
    {
        return DomainError.Problem(
            "PRODUCT_LIST_CURSOR_CONFLICT",
            "Нельзя одновременно указать after и before");
    }

    /// <summary>
    /// Возвращает отказ для повреждённого курсора или несовместимой сортировки списка.
    /// </summary>
    /// <returns>Ошибка запроса с кодом <c>PRODUCT_LIST_INVALID_CURSOR</c>.</returns>
    public static DomainError InvalidListCursor()
    {
        return DomainError.Problem("PRODUCT_LIST_INVALID_CURSOR", "Некорректный курсор пагинации");
    }

    /// <summary>
    /// Возвращает отказ для повреждённого курсора поиска или несовместимой сортировки.
    /// </summary>
    /// <returns>Ошибка запроса с кодом <c>PRODUCT_SEARCH_INVALID_CURSOR</c>.</returns>
    public static DomainError InvalidSearchCursor()
    {
        return DomainError.Problem("PRODUCT_SEARCH_INVALID_CURSOR", "Некорректный курсор поиска");
    }

    /// <summary>
    /// Возвращает отказ при недопустимом режиме сортировки списка или поиска.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>PRODUCT_LIST_INVALID_SORT</c>.</returns>
    public static DomainError InvalidSort()
    {
        return DomainError.Validation(
            "PRODUCT_LIST_INVALID_SORT",
            "Недопустимый режим сортировки",
            "sort");
    }

    /// <summary>
    /// Возвращает отказ при размере страницы вне допустимого диапазона от 1 до 100.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>PRODUCT_LIST_INVALID_LIMIT</c>.</returns>
    public static DomainError InvalidLimit()
    {
        return DomainError.Validation(
            "PRODUCT_LIST_INVALID_LIMIT",
            "Размер страницы должен быть от 1 до 100",
            "limit");
    }

    /// <summary>
    /// Возвращает отказ при некорректном диапазоне цен (<c>min_price &gt; max_price</c> или отрицательной границе).
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>PRODUCT_LIST_INVALID_PRICE_RANGE</c>.</returns>
    public static DomainError InvalidPriceRange()
    {
        return DomainError.Validation(
            "PRODUCT_LIST_INVALID_PRICE_RANGE",
            "Диапазон цен задан некорректно",
            "min_price");
    }
}
