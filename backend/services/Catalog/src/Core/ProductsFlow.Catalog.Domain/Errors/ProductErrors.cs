using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Catalog.Domain.Errors;

/// <summary>
/// Именованные фабрики доменных ошибок каталога с устойчивыми <c>snake_case</c>-кодами контракта.
/// </summary>
public static class ProductErrors
{
    /// <summary>
    /// Возвращает ошибку длины названия товара.
    /// </summary>
    /// <returns>Ошибка валидации поля <c>name</c>.</returns>
    public static DomainError InvalidName()
    {
        return DomainError.Validation("invalid_name", "Название должно быть от 3 до 100 символов", "name");
    }

    /// <summary>
    /// Возвращает ошибку длины категории товара.
    /// </summary>
    /// <returns>Ошибка валидации поля <c>category</c>.</returns>
    public static DomainError InvalidCategory()
    {
        return DomainError.Validation("invalid_category", "Категория должна быть от 3 до 100 символов", "category");
    }

    /// <summary>
    /// Возвращает ошибку отрицательной или непредставимой цены товара.
    /// </summary>
    /// <returns>Ошибка валидации поля <c>price</c>.</returns>
    public static DomainError InvalidPrice()
    {
        return DomainError.Validation("invalid_price", "Цена не может быть отрицательной", "price");
    }

    /// <summary>
    /// Возвращает ошибку повторной активации уже активного товара.
    /// </summary>
    /// <returns>Ошибка конфликта состояния товара.</returns>
    public static DomainError AlreadyActive()
    {
        return DomainError.Conflict("already_active", "Товар уже активен");
    }

    /// <summary>
    /// Возвращает ошибку повторной деактивации уже неактивного товара.
    /// </summary>
    /// <returns>Ошибка конфликта состояния товара.</returns>
    public static DomainError AlreadyDeactivated()
    {
        return DomainError.Conflict("already_deactivated", "Товар уже деактивирован");
    }

    /// <summary>
    /// Возвращает ошибку скрытого для оформления товара (владелец неактивен или неизвестен).
    /// </summary>
    /// <returns>Ошибка отсутствия доступного товара для checkout.</returns>
    public static DomainError CheckoutQuoteHidden()
    {
        return DomainError.NotFound("checkout_quote_hidden", "Товар недоступен для оформления");
    }

    /// <summary>
    /// Возвращает ошибку попытки оформить деактивированный товар.
    /// </summary>
    /// <returns>Ошибка конфликта доступности товара для checkout.</returns>
    public static DomainError CheckoutQuoteInactive()
    {
        return DomainError.Conflict("checkout_quote_inactive", "Товар деактивирован");
    }

    /// <summary>
    /// Возвращает ошибку неположительного количества при запросе checkout quote.
    /// </summary>
    /// <returns>Ошибка валидации поля <c>quantity</c>.</returns>
    public static DomainError InvalidQuantity()
    {
        return DomainError.Validation(
            "invalid_quantity",
            "Количество должно быть положительным целым числом",
            "quantity");
    }

    /// <summary>
    /// Возвращает ошибку пустых идентификаторов или отсутствующего описания товара.
    /// </summary>
    /// <returns>Ошибка валидации исходных данных товара.</returns>
    public static DomainError InvalidProduct()
    {
        return DomainError.Validation(
            "invalid_product",
            "Идентификаторы товара и владельца и описание обязательны");
    }

    /// <summary>
    /// Возвращает ошибку пустого идентификатора товара.
    /// </summary>
    /// <returns>Ошибка валидации поля <c>product_id</c>.</returns>
    public static DomainError InvalidProductId()
    {
        return DomainError.Validation("invalid_product_id", "Идентификатор товара не может быть пустым", "product_id");
    }

    /// <summary>
    /// Возвращает ошибку пустого идентификатора владельца товара.
    /// </summary>
    /// <returns>Ошибка валидации поля <c>user_id</c>.</returns>
    public static DomainError InvalidOwnerId()
    {
        return DomainError.Validation("invalid_owner_id", "Идентификатор владельца не может быть пустым", "user_id");
    }

    /// <summary>
    /// Возвращает отказ операции над терминально удалённым товаром.
    /// </summary>
    /// <returns>Ошибка отсутствующего товара; история событий сохраняется.</returns>
    public static DomainError Deleted()
    {
        return DomainError.NotFound("product_deleted", "Товар удалён");
    }

    /// <summary>
    /// Возвращает ошибку некорректной поисковой ревизии товара (меньше 1).
    /// </summary>
    /// <returns>Ошибка валидации поля <c>search_revision</c>.</returns>
    public static DomainError InvalidSearchRevision()
    {
        return DomainError.Validation(
            "invalid_search_revision",
            "Поисковая ревизия должна быть положительным целым числом",
            "search_revision");
    }

    /// <summary>
    /// Возвращает ошибку переполнения поисковой ревизии при достижении <see cref="int.MaxValue"/>.
    /// </summary>
    /// <returns>Ошибка конфликта ревизии.</returns>
    public static DomainError SearchRevisionOverflow()
    {
        return DomainError.Conflict(
            "search_revision_overflow",
            "Поисковая ревизия товара достигла максимально допустимого значения");
    }

    /// <summary>
    /// Возвращает ошибку пустого ключа объекта изображения в хранилище S3/MinIO.
    /// </summary>
    /// <returns>Ошибка валидации поля <c>s3_key</c>.</returns>
    public static DomainError InvalidImageKey()
    {
        return DomainError.Validation("invalid_image_key", "Ключ изображения в хранилище обязателен", "s3_key");
    }

    /// <summary>
    /// Возвращает ошибку неподдерживаемого MIME-типа изображения товара.
    /// </summary>
    /// <returns>Ошибка валидации поля <c>content_type</c>.</returns>
    public static DomainError UnsupportedImageContentType()
    {
        return DomainError.Validation(
            "unsupported_image_content_type",
            "Поддерживаются только изображения форматов image/jpeg, image/png и image/webp",
            "content_type");
    }

    /// <summary>
    /// Возвращает ошибку размера файла изображения за пределами допустимого диапазона.
    /// </summary>
    /// <param name="maxBytes">Максимально допустимый размер изображения в байтах.</param>
    /// <returns>Ошибка валидации поля <c>size_bytes</c>.</returns>
    public static DomainError InvalidImageSize(int maxBytes)
    {
        return DomainError.Validation(
            "invalid_image_size",
            $"Размер изображения должен быть от 1 до {maxBytes} байт",
            "size_bytes");
    }

    /// <summary>
    /// Возвращает ошибку неинициализированной метки времени доменного события.
    /// </summary>
    /// <returns>Ошибка валидации поля <c>occurred_at</c>.</returns>
    public static DomainError InvalidTimestamp()
    {
        return DomainError.Validation(
            "invalid_timestamp",
            "Время операции должно быть явно задано",
            "occurred_at");
    }
}
