using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProductsFlow.Catalog.ReadModel.Postgres.Schema.Migrations
{
    /// <inheritdoc />
    public partial class PreserveLegacyProjectionProgress : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "legacy_order_cutoff",
                table: "catalog_product_cards",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.Sql("""
                UPDATE catalog_product_cards
                SET legacy_order_cutoff = order_projection_version
                WHERE order_projection_version > 0;

                INSERT INTO catalog_card_owners
                    (identity_id, identity_role, identity_is_active, role_version, activity_version)
                SELECT DISTINCT ON (owner_id) owner_id, owner_role, owner_is_active,
                       owner_projection_version, owner_projection_version
                FROM catalog_product_cards
                WHERE owner_projection_version > 0
                ORDER BY owner_id, owner_projection_version DESC, product_id
                ON CONFLICT (identity_id) DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "legacy_order_cutoff",
                table: "catalog_product_cards");
        }
    }
}
