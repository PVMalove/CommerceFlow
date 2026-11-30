using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProductsFlow.Catalog.Persistence.SqlServer.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CatalogOutboxRetentionIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_outbox_messages_published_retention",
                schema: "dbo",
                table: "outbox_messages",
                columns: new[] { "published_at", "id" },
                filter: "[published_at] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_outbox_messages_unpublished_age",
                schema: "dbo",
                table: "outbox_messages",
                column: "occurred_at",
                filter: "[published_at] IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_outbox_messages_published_retention",
                schema: "dbo",
                table: "outbox_messages");

            migrationBuilder.DropIndex(
                name: "IX_outbox_messages_unpublished_age",
                schema: "dbo",
                table: "outbox_messages");
        }
    }
}
