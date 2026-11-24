using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProductsFlow.Catalog.Persistence.SqlServer.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CatalogOutboxLease : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "lease_id",
                schema: "dbo",
                table: "outbox_messages",
                type: "uniqueidentifier",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "lease_id",
                schema: "dbo",
                table: "outbox_messages");
        }
    }
}
