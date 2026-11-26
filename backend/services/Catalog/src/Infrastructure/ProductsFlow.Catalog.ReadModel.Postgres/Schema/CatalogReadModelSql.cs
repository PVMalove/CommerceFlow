using System.Text;
using ProductsFlow.Catalog.Application.ReadModels;

namespace ProductsFlow.Catalog.ReadModel.Postgres.Schema;

/// <summary>
/// Централизованный генератор параметризованных SQL-запросов для выделенной PostgreSQL Read-Model БД
/// (атомарные <c>INSERT ... ON CONFLICT ... WHERE watermark &lt; EXCLUDED</c> и keyset-выборки).
/// Вынесен в чистый статический класс для прямой верификации SQL-шаблонов в unit-тестах.
/// </summary>
public static class CatalogReadModelSql
{
    private const string SelectColumns = """
                                             product_id AS ProductId,
                                             name AS Name,
                                             description AS Description,
                                             price AS Price,
                                             category AS Category,
                                             status AS Status,
                                             created_at_utc AS CreatedAtUtc,
                                             image_s3_key AS ImageS3Key,
                                             image_updated_at_utc AS ImageUpdatedAtUtc,
                                             owner_id AS OwnerId,
                                             COALESCE(identity_role, owner_role) AS OwnerRole,
                                             COALESCE(identity_is_active, owner_is_active) AS OwnerIsActive,
                                             available_stock AS AvailableStock,
                                             reserved_stock AS ReservedStock,
                                             total_sold_count AS TotalSoldCount,
                                             last_sold_at_utc AS LastSoldAtUtc,
                                             catalog_search_revision AS CatalogSearchRevision,
                                             GREATEST(owner_projection_version, role_version, activity_version) AS OwnerProjectionVersion,
                                             inventory_projection_version AS InventoryProjectionVersion,
                                             order_projection_version AS OrderProjectionVersion
                                         """;

    private const string SelectByIdSql = $"""
                                          SELECT
                                          {SelectColumns}
                                          FROM catalog_product_cards
                                          LEFT JOIN catalog_card_owners ON identity_id = owner_id
                                          WHERE product_id = @product_id
                                            AND status <> 'pending'
                                          """;

    /// <summary>Чтение сборной карточки по идентификатору для доверенных служебных операций.</summary>
    public const string GetByIdSql = SelectByIdSql + ";";

    /// <summary>Чтение карточки по tenant и идентификатору.</summary>
    public const string GetByTenantAndIdSql = SelectByIdSql + " AND tenant_id = @tenant_id;";

    /// <summary>
    /// Атомарный UPSERT снимка из <c>Catalog</c> с проверкой watermark <c>catalog_search_revision</c>.
    /// Если ранее уже был создан черновик (<c>pending</c>) событием <c>Inventory</c> или <c>Order</c>,
    /// сохраняет его остатки и продажи, дописывая карточку товара.
    /// </summary>
    public const string UpsertCatalogSnapshotSql = """
                                                   INSERT INTO catalog_product_cards (
                                                       product_id, tenant_id, name, description, price, category, status, created_at_utc,
                                                       owner_id, owner_role, owner_is_active, catalog_search_revision
                                                   )
                                                   VALUES (
                                                       @product_id, @tenant_id, @name, @description, @price, @category, @status, @created_at_utc,
                                                       @owner_id, 'user', false, @search_revision
                                                   )
                                                   ON CONFLICT (product_id) DO UPDATE SET
                                                       tenant_id = EXCLUDED.tenant_id,
                                                       available_stock = CASE WHEN catalog_product_cards.tenant_id IS DISTINCT FROM EXCLUDED.tenant_id
                                                                              THEN 0 ELSE catalog_product_cards.available_stock END,
                                                       reserved_stock = CASE WHEN catalog_product_cards.tenant_id IS DISTINCT FROM EXCLUDED.tenant_id
                                                                             THEN 0 ELSE catalog_product_cards.reserved_stock END,
                                                       inventory_projection_version = CASE WHEN catalog_product_cards.tenant_id IS DISTINCT FROM EXCLUDED.tenant_id
                                                                                           THEN 0 ELSE catalog_product_cards.inventory_projection_version END,
                                                       total_sold_count = CASE WHEN catalog_product_cards.tenant_id IS DISTINCT FROM EXCLUDED.tenant_id
                                                                               THEN 0 ELSE catalog_product_cards.total_sold_count END,
                                                       last_sold_at_utc = CASE WHEN catalog_product_cards.tenant_id IS DISTINCT FROM EXCLUDED.tenant_id
                                                                               THEN NULL ELSE catalog_product_cards.last_sold_at_utc END,
                                                       order_projection_version = CASE WHEN catalog_product_cards.tenant_id IS DISTINCT FROM EXCLUDED.tenant_id
                                                                                       THEN 0 ELSE catalog_product_cards.order_projection_version END,
                                                       name = EXCLUDED.name,
                                                       description = EXCLUDED.description,
                                                       price = EXCLUDED.price,
                                                       category = EXCLUDED.category,
                                                       status = EXCLUDED.status,
                                                       created_at_utc = EXCLUDED.created_at_utc,
                                                       owner_id = EXCLUDED.owner_id,
                                                       catalog_search_revision = EXCLUDED.catalog_search_revision
                                                   WHERE (catalog_product_cards.tenant_id IS NOT DISTINCT FROM EXCLUDED.tenant_id
                                                            OR (catalog_product_cards.tenant_id IS NULL AND catalog_product_cards.status = 'pending'))
                                                     AND catalog_product_cards.catalog_search_revision < EXCLUDED.catalog_search_revision;
                                                   """;

    /// <summary>
    /// Атомарная пометка карточки удалённой по tombstone-событию <c>Catalog</c> с проверкой ревизии.
    /// </summary>
    public const string MarkDeletedSql = """
                                         INSERT INTO catalog_product_cards (
                                             product_id, tenant_id, name, description, price, category, status, created_at_utc,
                                             owner_id, owner_role, owner_is_active, catalog_search_revision
                                         )
                                         VALUES (
                                             @product_id, @tenant_id, '', '', 0, '', 'deleted', NOW(),
                                             '00000000-0000-0000-0000-000000000000', 'user', false, @search_revision
                                         )
                                         ON CONFLICT (product_id) DO UPDATE SET
                                             tenant_id = EXCLUDED.tenant_id,
                                             status = 'deleted',
                                             catalog_search_revision = EXCLUDED.catalog_search_revision
                                         WHERE (catalog_product_cards.tenant_id IS NOT DISTINCT FROM EXCLUDED.tenant_id
                                                  OR (catalog_product_cards.tenant_id IS NULL AND catalog_product_cards.status = 'pending'))
                                           AND catalog_product_cards.catalog_search_revision < EXCLUDED.catalog_search_revision;
                                         """;

    /// <summary>
    /// Обновляет метаданные изображения (<c>S3Key</c>) в существующей карточке товара.
    /// </summary>
    public const string ApplyImageMetadataSql = """
                                                UPDATE catalog_product_cards
                                                SET image_s3_key = @image_s3_key,
                                                    image_updated_at_utc = @image_updated_at_utc
                                                WHERE product_id = @product_id AND tenant_id IS NOT DISTINCT FROM @tenant_id;
                                                """;

    /// <summary>Сохраняет роль и активность независимо от наличия карточек и порядка доставки.</summary>
    public const string ApplyOwnerStateSql = """
                                             INSERT INTO catalog_card_owners (identity_id, identity_role, identity_is_active, role_version, activity_version)
                                             VALUES (@owner_id, @owner_role, @owner_is_active,
                                                     CASE WHEN @owner_role IS NULL THEN 0 ELSE @outbox_version END,
                                                     CASE WHEN @owner_is_active IS NULL THEN 0 ELSE @outbox_version END)
                                             ON CONFLICT (identity_id) DO UPDATE SET
                                                 identity_role = CASE WHEN catalog_card_owners.role_version < EXCLUDED.role_version
                                                                      THEN EXCLUDED.identity_role ELSE catalog_card_owners.identity_role END,
                                                 identity_is_active = CASE WHEN catalog_card_owners.activity_version < EXCLUDED.activity_version
                                                                           THEN EXCLUDED.identity_is_active ELSE catalog_card_owners.identity_is_active END,
                                                 role_version = GREATEST(catalog_card_owners.role_version, EXCLUDED.role_version),
                                                 activity_version = GREATEST(catalog_card_owners.activity_version, EXCLUDED.activity_version)
                                             WHERE catalog_card_owners.role_version < EXCLUDED.role_version
                                                OR catalog_card_owners.activity_version < EXCLUDED.activity_version;
                                             """;

    /// <summary>
    /// Атомарный UPSERT остатков склада из <c>Inventory</c> с защитой по <c>inventory_projection_version</c>.
    /// Поддерживает out-of-order доставку: если событие <c>Inventory</c> пришло раньше <c>Catalog</c>,
    /// создаётся скрытый черновик (<c>status = 'pending'</c>) с уже сохранёнными остатками.
    /// </summary>
    public const string ApplyInventoryStockSql = """
                                                 INSERT INTO catalog_product_cards (
                                                     product_id, name, description, price, category, status, created_at_utc,
                                                     owner_id, owner_role, owner_is_active,
                                                     available_stock, reserved_stock, inventory_projection_version
                                                 )
                                                 VALUES (
                                                     @product_id, '', '', 0, '', 'pending', NOW(),
                                                     '00000000-0000-0000-0000-000000000000', 'user', false,
                                                     @available_stock, @reserved_stock, @inventory_version
                                                 )
                                                 ON CONFLICT (product_id) DO UPDATE SET
                                                     available_stock = EXCLUDED.available_stock,
                                                     reserved_stock = EXCLUDED.reserved_stock,
                                                     inventory_projection_version = EXCLUDED.inventory_projection_version
                                                 WHERE catalog_product_cards.tenant_id IS NULL
                                                   AND catalog_product_cards.inventory_projection_version < EXCLUDED.inventory_projection_version;
                                                 """;

    /// <summary>
    /// Атомарное начисление продаж из <c>Order</c> с дедупликацией по событию и товару.
    /// </summary>
    public const string ApplyOrderCompletedSql = """
                                                 WITH claimed AS (
                                                     INSERT INTO catalog_card_sales_events (product_id, order_event_id)
                                                     SELECT @product_id, @order_version
                                                     WHERE NOT EXISTS (
                                                         SELECT 1 FROM catalog_product_cards WHERE product_id = @product_id AND tenant_id IS NOT NULL
                                                     ) AND NOT EXISTS (
                                                         SELECT 1 FROM catalog_product_cards
                                                         WHERE product_id = @product_id AND legacy_order_cutoff >= @order_version
                                                     )
                                                     ON CONFLICT DO NOTHING
                                                     RETURNING product_id
                                                 )
                                                 INSERT INTO catalog_product_cards (
                                                     product_id, name, description, price, category, status, created_at_utc,
                                                     owner_id, owner_role, owner_is_active,
                                                     total_sold_count, last_sold_at_utc, order_projection_version
                                                 )
                                                 SELECT product_id, '', '', 0, '', 'pending', NOW(),
                                                        '00000000-0000-0000-0000-000000000000', 'user', false,
                                                        @sold_delta, @sold_at_utc, @order_version
                                                 FROM claimed
                                                 ON CONFLICT (product_id) DO UPDATE SET
                                                     total_sold_count = catalog_product_cards.total_sold_count + EXCLUDED.total_sold_count,
                                                     last_sold_at_utc = GREATEST(
                                                         COALESCE(catalog_product_cards.last_sold_at_utc, EXCLUDED.last_sold_at_utc),
                                                         EXCLUDED.last_sold_at_utc),
                                                     order_projection_version = GREATEST(
                                                         catalog_product_cards.order_projection_version, EXCLUDED.order_projection_version)
                                                 WHERE catalog_product_cards.tenant_id IS NULL;
                                                 """;

    /// <summary>
    /// Строит параметризованный SQL-запрос для публичной витрины сборных карточек с фильтрами
    /// и keyset-курсором (использует частичные индексы PostgreSQL).
    /// </summary>
    /// <param name="criteria">Критерии фильтрации и сортировки.</param>
    /// <param name="hasCursor">Признак наличия декодированного курсора следующей страницы.</param>
    /// <returns>Параметризованный SQL-текст запроса.</returns>
    public static string BuildListSql(ProductCardListCriteria criteria, bool hasCursor)
    {
        ArgumentNullException.ThrowIfNull(criteria);

        var sql = new StringBuilder(1024);
        sql.Append(
            $"""
             SELECT
             {SelectColumns}
             FROM catalog_product_cards
             LEFT JOIN catalog_card_owners ON identity_id = owner_id
             WHERE status = 'active'
               AND COALESCE(identity_is_active, owner_is_active) = true
             """);

        if (criteria.TenantId.HasValue)
        {
            sql.Append("\n  AND tenant_id = @tenant_id");
        }

        if (criteria.Category is not null)
        {
            sql.Append("\n  AND category = @category");
        }

        if (criteria.MinPrice.HasValue)
        {
            sql.Append("\n  AND price >= @min_price");
        }

        if (criteria.MaxPrice.HasValue)
        {
            sql.Append("\n  AND price <= @max_price");
        }

        if (criteria.OnlyInStock)
        {
            sql.Append("\n  AND available_stock > 0");
        }

        if (hasCursor)
        {
            sql.Append(criteria.Sort switch
            {
                CatalogProductCardSortOption.Newest =>
                    "\n  AND (created_at_utc, product_id) < (@cursor_created_at, @cursor_id)",
                CatalogProductCardSortOption.PriceAsc => "\n  AND (price, product_id) > (@cursor_price, @cursor_id)",
                CatalogProductCardSortOption.PriceDesc => "\n  AND (price, product_id) < (@cursor_price, @cursor_id)",
                CatalogProductCardSortOption.Popular =>
                    "\n  AND (total_sold_count, product_id) < (@cursor_sold_count, @cursor_id)",
                _ => throw new ArgumentOutOfRangeException(nameof(criteria))
            });
        }

        sql.Append(criteria.Sort switch
        {
            CatalogProductCardSortOption.Newest => "\nORDER BY created_at_utc DESC, product_id DESC",
            CatalogProductCardSortOption.PriceAsc => "\nORDER BY price ASC, product_id ASC",
            CatalogProductCardSortOption.PriceDesc => "\nORDER BY price DESC, product_id DESC",
            CatalogProductCardSortOption.Popular => "\nORDER BY total_sold_count DESC, product_id DESC",
            _ => throw new ArgumentOutOfRangeException(nameof(criteria))
        });

        sql.Append("\nLIMIT @limit;");
        return sql.ToString();
    }
}
