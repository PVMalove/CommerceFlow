using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ProductsFlow.Order.Sagas.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCompensationVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CompensationVersion",
                schema: "order_saga",
                table: "order_saga_states",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CompensationVersion",
                schema: "order_saga",
                table: "order_saga_states");
        }
    }
}
