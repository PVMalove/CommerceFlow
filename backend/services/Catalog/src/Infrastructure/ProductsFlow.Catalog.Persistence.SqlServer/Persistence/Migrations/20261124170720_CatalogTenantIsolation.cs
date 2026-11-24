using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProductsFlow.Catalog.Persistence.SqlServer.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CatalogTenantIsolation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "tenant_id",
                schema: "dbo",
                table: "products",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "tenant_id",
                schema: "dbo",
                table: "product_images",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "tenant_id",
                schema: "dbo",
                table: "product_audit",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "catalog_tenant_memberships",
                schema: "dbo",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    user_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_catalog_tenant_memberships", x => new { x.tenant_id, x.user_id });
                });

            migrationBuilder.CreateIndex(
                name: "ix_catalog_products_tenant_created",
                schema: "dbo",
                table: "products",
                columns: new[] { "tenant_id", "is_active", "created_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_catalog_products_tenant_price",
                schema: "dbo",
                table: "products",
                columns: new[] { "tenant_id", "is_active", "price", "id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "catalog_tenant_memberships",
                schema: "dbo");

            migrationBuilder.DropIndex(
                name: "ix_catalog_products_tenant_created",
                schema: "dbo",
                table: "products");

            migrationBuilder.DropIndex(
                name: "ix_catalog_products_tenant_price",
                schema: "dbo",
                table: "products");

            migrationBuilder.DropColumn(
                name: "tenant_id",
                schema: "dbo",
                table: "products");

            migrationBuilder.DropColumn(
                name: "tenant_id",
                schema: "dbo",
                table: "product_images");

            migrationBuilder.DropColumn(
                name: "tenant_id",
                schema: "dbo",
                table: "product_audit");
        }
    }
}
