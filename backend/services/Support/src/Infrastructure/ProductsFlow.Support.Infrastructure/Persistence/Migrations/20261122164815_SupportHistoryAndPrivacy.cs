using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace ProductsFlow.Support.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SupportHistoryAndPrivacy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "deleted_users",
                schema: "support",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_deleted_users", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "event_streams",
                schema: "support",
                columns: table => new
                {
                    aggregate_type = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    aggregate_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("event_streams_pkey", x => new { x.aggregate_type, x.aggregate_id });
                });

            migrationBuilder.CreateTable(
                name: "inbox_messages",
                schema: "support",
                columns: table => new
                {
                    command_id = table.Column<Guid>(type: "uuid", nullable: false),
                    command_type = table.Column<string>(type: "text", nullable: false),
                    causation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    correlation_id = table.Column<string>(type: "text", nullable: false),
                    trace_context = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("inbox_messages_pkey", x => x.command_id);
                });

            migrationBuilder.CreateTable(
                name: "outbox_messages",
                schema: "support",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    aggregate_type = table.Column<string>(type: "text", nullable: false),
                    aggregate_id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_type = table.Column<string>(type: "text", nullable: false),
                    payload = table.Column<string>(type: "jsonb", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    published_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    next_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    trace_context = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("outbox_messages_pkey", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "event_store_events",
                schema: "support",
                columns: table => new
                {
                    aggregate_type = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    aggregate_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_type = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    data = table.Column<string>(type: "jsonb", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    actor_id = table.Column<Guid>(type: "uuid", nullable: true),
                    trace_context = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("event_store_events_pkey", x => new { x.aggregate_type, x.aggregate_id, x.version });
                    table.ForeignKey(
                        name: "FK_event_store_events_event_streams_aggregate_type_aggregate_id",
                        columns: x => new { x.aggregate_type, x.aggregate_id },
                        principalSchema: "support",
                        principalTable: "event_streams",
                        principalColumns: new[] { "aggregate_type", "aggregate_id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_tickets_CreatedAt_Id",
                schema: "support",
                table: "tickets",
                columns: new[] { "CreatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_tickets_State",
                schema: "support",
                table: "tickets",
                column: "State")
                .Annotation("Npgsql:IndexMethod", "gin");

            migrationBuilder.CreateIndex(
                name: "event_store_events_event_id_key",
                schema: "support",
                table: "event_store_events",
                column: "event_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "deleted_users",
                schema: "support");

            migrationBuilder.DropTable(
                name: "event_store_events",
                schema: "support");

            migrationBuilder.DropTable(
                name: "inbox_messages",
                schema: "support");

            migrationBuilder.DropTable(
                name: "outbox_messages",
                schema: "support");

            migrationBuilder.DropTable(
                name: "event_streams",
                schema: "support");

            migrationBuilder.DropIndex(
                name: "IX_tickets_CreatedAt_Id",
                schema: "support",
                table: "tickets");

            migrationBuilder.DropIndex(
                name: "IX_tickets_State",
                schema: "support",
                table: "tickets");
        }
    }
}
