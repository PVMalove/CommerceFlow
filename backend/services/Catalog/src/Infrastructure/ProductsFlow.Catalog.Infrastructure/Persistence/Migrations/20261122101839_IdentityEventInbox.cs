using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProductsFlow.Catalog.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class IdentityEventInbox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "activity_version",
                table: "owner_read_model",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "role_version",
                table: "owner_read_model",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "processed_messages",
                columns: table => new
                {
                    message_id = table.Column<long>(type: "bigint", nullable: false),
                    event_type = table.Column<string>(type: "text", nullable: false),
                    processed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    trace_context = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("processed_messages_pkey", x => x.message_id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "processed_messages");

            migrationBuilder.DropColumn(
                name: "activity_version",
                table: "owner_read_model");

            migrationBuilder.DropColumn(
                name: "role_version",
                table: "owner_read_model");
        }
    }
}
