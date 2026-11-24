using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProductsFlow.Catalog.ReadModel.Postgres.Schema.Migrations
{
    /// <inheritdoc />
    public partial class CatalogTenantIsolation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "tenant_id",
                table: "catalog_product_cards",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_catalog_cards_tenant_newest",
                table: "catalog_product_cards",
                columns: new[] { "tenant_id", "created_at_utc", "product_id" },
                descending: new[] { false, true, true },
                filter: "status = 'active' AND tenant_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_catalog_cards_tenant_price",
                table: "catalog_product_cards",
                columns: new[] { "tenant_id", "price", "product_id" },
                filter: "status = 'active' AND tenant_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_catalog_cards_tenant_newest",
                table: "catalog_product_cards");

            migrationBuilder.DropIndex(
                name: "ix_catalog_cards_tenant_price",
                table: "catalog_product_cards");

            migrationBuilder.DropColumn(
                name: "tenant_id",
                table: "catalog_product_cards");
        }
    }
}
