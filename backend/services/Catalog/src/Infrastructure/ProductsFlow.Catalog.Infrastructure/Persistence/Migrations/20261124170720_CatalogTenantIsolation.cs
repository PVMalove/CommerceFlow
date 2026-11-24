using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProductsFlow.Catalog.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CatalogTenantIsolation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "tenant_id",
                table: "products",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "tenant_id",
                table: "product_images",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "tenant_id",
                table: "product_audit_log",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "catalog_tenant_memberships",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_catalog_tenant_memberships", x => new { x.tenant_id, x.user_id });
                });

            migrationBuilder.CreateIndex(
                name: "ix_catalog_products_tenant_created",
                table: "products",
                columns: new[] { "tenant_id", "is_active", "created_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_catalog_products_tenant_price",
                table: "products",
                columns: new[] { "tenant_id", "is_active", "price", "id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "catalog_tenant_memberships");

            migrationBuilder.DropIndex(
                name: "ix_catalog_products_tenant_created",
                table: "products");

            migrationBuilder.DropIndex(
                name: "ix_catalog_products_tenant_price",
                table: "products");

            migrationBuilder.DropColumn(
                name: "tenant_id",
                table: "products");

            migrationBuilder.DropColumn(
                name: "tenant_id",
                table: "product_images");

            migrationBuilder.DropColumn(
                name: "tenant_id",
                table: "product_audit_log");
        }
    }
}
