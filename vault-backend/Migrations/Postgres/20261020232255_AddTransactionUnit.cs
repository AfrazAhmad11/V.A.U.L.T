using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VaultBackend.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddTransactionUnit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Unit",
                schema: "vault_app",
                table: "Transactions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // Existing purchases were recorded in VP; other transaction amounts used PKR.
            migrationBuilder.Sql("UPDATE vault_app.\"Transactions\" SET \"Unit\" = 1 WHERE \"Type\" = 5");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Unit",
                schema: "vault_app",
                table: "Transactions");
        }
    }
}
