using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProductsFlow.Catalog.ReadModel.Postgres.Schema.Migrations
{
    /// <inheritdoc />
    public partial class CatalogReadModelProjectionState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_catalog_cards_public_in_stock",
                table: "catalog_product_cards");

            migrationBuilder.DropIndex(
                name: "ix_catalog_cards_public_newest",
                table: "catalog_product_cards");

            migrationBuilder.DropIndex(
                name: "ix_catalog_cards_public_popular",
                table: "catalog_product_cards");

            migrationBuilder.DropIndex(
                name: "ix_catalog_cards_public_price",
                table: "catalog_product_cards");

            migrationBuilder.CreateTable(
                name: "catalog_card_owners",
                columns: table => new
                {
                    identity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    identity_role = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    identity_is_active = table.Column<bool>(type: "boolean", nullable: true),
                    role_version = table.Column<long>(type: "bigint", nullable: false),
                    activity_version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_catalog_card_owners", x => x.identity_id);
                });

            migrationBuilder.CreateTable(
                name: "catalog_card_sales_events",
                columns: table => new
                {
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    order_event_id = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_catalog_card_sales_events", x => new { x.product_id, x.order_event_id });
                });

            migrationBuilder.CreateIndex(
                name: "ix_catalog_cards_public_in_stock",
                table: "catalog_product_cards",
                columns: new[] { "category", "total_sold_count", "product_id" },
                filter: "status = 'active' AND available_stock > 0");

            migrationBuilder.CreateIndex(
                name: "ix_catalog_cards_public_newest",
                table: "catalog_product_cards",
                columns: new[] { "created_at_utc", "product_id" },
                descending: new bool[0],
                filter: "status = 'active'");

            migrationBuilder.CreateIndex(
                name: "ix_catalog_cards_public_popular",
                table: "catalog_product_cards",
                columns: new[] { "total_sold_count", "product_id" },
                descending: new bool[0],
                filter: "status = 'active'");

            migrationBuilder.CreateIndex(
                name: "ix_catalog_cards_public_price",
                table: "catalog_product_cards",
                columns: new[] { "price", "product_id" },
                filter: "status = 'active'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "catalog_card_owners");

            migrationBuilder.DropTable(
                name: "catalog_card_sales_events");

            migrationBuilder.DropIndex(
                name: "ix_catalog_cards_public_in_stock",
                table: "catalog_product_cards");

            migrationBuilder.DropIndex(
                name: "ix_catalog_cards_public_newest",
                table: "catalog_product_cards");

            migrationBuilder.DropIndex(
                name: "ix_catalog_cards_public_popular",
                table: "catalog_product_cards");

            migrationBuilder.DropIndex(
                name: "ix_catalog_cards_public_price",
                table: "catalog_product_cards");

            migrationBuilder.CreateIndex(
                name: "ix_catalog_cards_public_in_stock",
                table: "catalog_product_cards",
                columns: new[] { "category", "total_sold_count", "product_id" },
                filter: "status = 'active' AND owner_is_active = true AND available_stock > 0");

            migrationBuilder.CreateIndex(
                name: "ix_catalog_cards_public_newest",
                table: "catalog_product_cards",
                columns: new[] { "created_at_utc", "product_id" },
                descending: new bool[0],
                filter: "status = 'active' AND owner_is_active = true");

            migrationBuilder.CreateIndex(
                name: "ix_catalog_cards_public_popular",
                table: "catalog_product_cards",
                columns: new[] { "total_sold_count", "product_id" },
                descending: new bool[0],
                filter: "status = 'active' AND owner_is_active = true");

            migrationBuilder.CreateIndex(
                name: "ix_catalog_cards_public_price",
                table: "catalog_product_cards",
                columns: new[] { "price", "product_id" },
                filter: "status = 'active' AND owner_is_active = true");
        }
    }
}
