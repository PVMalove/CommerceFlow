using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProductsFlow.Catalog.ReadModel.Postgres.Schema.Migrations
{
    /// <inheritdoc />
    public partial class InitialCatalogReadModel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "catalog_product_cards",
                columns: table => new
                {
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    description = table.Column<string>(type: "text", nullable: false),
                    price = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    category = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    image_s3_key = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    image_updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_role = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    owner_is_active = table.Column<bool>(type: "boolean", nullable: false),
                    available_stock = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    reserved_stock = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    total_sold_count = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L),
                    last_sold_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    catalog_search_revision = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    owner_projection_version = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L),
                    inventory_projection_version = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L),
                    order_projection_version = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L)
                },
                constraints: table =>
                {
                    table.PrimaryKey("catalog_product_cards_pkey", x => x.product_id);
                });

            migrationBuilder.CreateTable(
                name: "processed_read_model_events",
                columns: table => new
                {
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    processed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("processed_read_model_events_pkey", x => x.event_id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_catalog_cards_owner_id",
                table: "catalog_product_cards",
                column: "owner_id");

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

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "catalog_product_cards");

            migrationBuilder.DropTable(
                name: "processed_read_model_events");
        }
    }
}
