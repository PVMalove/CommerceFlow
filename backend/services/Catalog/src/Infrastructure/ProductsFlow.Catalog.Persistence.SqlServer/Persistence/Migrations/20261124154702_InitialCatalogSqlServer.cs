using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProductsFlow.Catalog.Persistence.SqlServer.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCatalogSqlServer : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "dbo");

            migrationBuilder.CreateTable(
                name: "command_inbox",
                schema: "dbo",
                columns: table => new
                {
                    message_id = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    consumer = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    processed_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_command_inbox", x => new { x.message_id, x.consumer });
                });

            migrationBuilder.CreateTable(
                name: "event_streams",
                schema: "dbo",
                columns: table => new
                {
                    aggregate_type = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    aggregate_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_event_streams", x => new { x.aggregate_type, x.aggregate_id });
                });

            migrationBuilder.CreateTable(
                name: "outbox_messages",
                schema: "dbo",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    aggregate_type = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    aggregate_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    event_type = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    payload = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    published_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    attempts = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                    next_attempt_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    trace_context = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_outbox_messages", x => x.id);
                    table.CheckConstraint("CK_outbox_messages_payload_json", "ISJSON([payload]) = 1");
                });

            migrationBuilder.CreateTable(
                name: "owner_read_model",
                schema: "dbo",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    role = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    is_active = table.Column<bool>(type: "bit", nullable: false),
                    last_applied_outbox_id = table.Column<long>(type: "bigint", nullable: false),
                    role_version = table.Column<long>(type: "bigint", nullable: true),
                    activity_version = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_owner_read_model", x => x.user_id);
                });

            migrationBuilder.CreateTable(
                name: "processed_messages",
                schema: "dbo",
                columns: table => new
                {
                    message_id = table.Column<long>(type: "bigint", nullable: false),
                    event_type = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    processed_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    trace_context = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_processed_messages", x => x.message_id);
                });

            migrationBuilder.CreateTable(
                name: "product_audit",
                schema: "dbo",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    product_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    actor_user_id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    action = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    description = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_product_audit", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "products",
                schema: "dbo",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    description = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    price = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    category = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    user_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    is_active = table.Column<bool>(type: "bit", nullable: false),
                    search_revision = table.Column<int>(type: "int", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_products", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "search_owner_state",
                schema: "dbo",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    is_active = table.Column<bool>(type: "bit", nullable: false),
                    last_applied_outbox_id = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_search_owner_state", x => x.user_id);
                });

            migrationBuilder.CreateTable(
                name: "event_store_events",
                schema: "dbo",
                columns: table => new
                {
                    aggregate_type = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    aggregate_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    event_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    event_type = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    data = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    actor_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    trace_context = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_event_store_events", x => new { x.aggregate_type, x.aggregate_id, x.version });
                    table.CheckConstraint("CK_event_store_events_data_json", "ISJSON([data]) = 1");
                    table.ForeignKey(
                        name: "FK_event_store_events_event_streams_aggregate_type_aggregate_id",
                        columns: x => new { x.aggregate_type, x.aggregate_id },
                        principalSchema: "dbo",
                        principalTable: "event_streams",
                        principalColumns: new[] { "aggregate_type", "aggregate_id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "product_images",
                schema: "dbo",
                columns: table => new
                {
                    product_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    s3_key = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: false),
                    content_type = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    size_bytes = table.Column<int>(type: "int", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_product_images", x => x.product_id);
                    table.ForeignKey(
                        name: "FK_product_images_products_product_id",
                        column: x => x.product_id,
                        principalSchema: "dbo",
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "UX_event_store_events_event_id",
                schema: "dbo",
                table: "event_store_events",
                column: "event_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_outbox_messages_unpublished",
                schema: "dbo",
                table: "outbox_messages",
                columns: new[] { "next_attempt_at", "id" },
                filter: "[published_at] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_owner_read_model_user_active",
                schema: "dbo",
                table: "owner_read_model",
                columns: new[] { "user_id", "is_active" });

            migrationBuilder.CreateIndex(
                name: "IX_product_audit_product_created_id",
                schema: "dbo",
                table: "product_audit",
                columns: new[] { "product_id", "created_at", "id" });

            migrationBuilder.CreateIndex(
                name: "IX_products_active_created_id",
                schema: "dbo",
                table: "products",
                columns: new[] { "is_active", "created_at", "id" },
                filter: "[is_active] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_products_active_price_id",
                schema: "dbo",
                table: "products",
                columns: new[] { "is_active", "price", "id" },
                filter: "[is_active] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_products_category_price_id",
                schema: "dbo",
                table: "products",
                columns: new[] { "category", "price", "id" },
                filter: "[is_active] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_products_user_id",
                schema: "dbo",
                table: "products",
                column: "user_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "command_inbox",
                schema: "dbo");

            migrationBuilder.DropTable(
                name: "event_store_events",
                schema: "dbo");

            migrationBuilder.DropTable(
                name: "outbox_messages",
                schema: "dbo");

            migrationBuilder.DropTable(
                name: "owner_read_model",
                schema: "dbo");

            migrationBuilder.DropTable(
                name: "processed_messages",
                schema: "dbo");

            migrationBuilder.DropTable(
                name: "product_audit",
                schema: "dbo");

            migrationBuilder.DropTable(
                name: "product_images",
                schema: "dbo");

            migrationBuilder.DropTable(
                name: "search_owner_state",
                schema: "dbo");

            migrationBuilder.DropTable(
                name: "event_streams",
                schema: "dbo");

            migrationBuilder.DropTable(
                name: "products",
                schema: "dbo");
        }
    }
}
