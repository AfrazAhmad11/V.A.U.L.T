using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VaultBackend.Migrations
{
    /// <inheritdoc />
    public partial class AddTransactionUnit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Unit",
                table: "Transactions",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            // Existing purchases were recorded in VP; other transaction amounts used PKR.
            migrationBuilder.Sql("UPDATE Transactions SET Unit = 1 WHERE Type = 5");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // SQLite cannot drop a column directly; rebuild Transactions without Unit.
            migrationBuilder.Sql("""
                CREATE TABLE "Transactions_without_Unit" (
                    "TransactionId" INTEGER NOT NULL CONSTRAINT "PK_Transactions" PRIMARY KEY AUTOINCREMENT,
                    "WalletId" INTEGER NOT NULL,
                    "Amount" decimal(18,2) NOT NULL,
                    "Type" INTEGER NOT NULL,
                    "Description" TEXT NOT NULL,
                    "CreatedAt" TEXT NOT NULL,
                    CONSTRAINT "FK_Transactions_Wallets_WalletId" FOREIGN KEY ("WalletId")
                        REFERENCES "Wallets" ("WalletId") ON DELETE CASCADE
                );
                INSERT INTO "Transactions_without_Unit"
                    ("TransactionId", "WalletId", "Amount", "Type", "Description", "CreatedAt")
                SELECT "TransactionId", "WalletId", "Amount", "Type", "Description", "CreatedAt"
                FROM "Transactions";
                DROP TABLE "Transactions";
                ALTER TABLE "Transactions_without_Unit" RENAME TO "Transactions";
                CREATE INDEX "IX_Transactions_WalletId" ON "Transactions" ("WalletId");
                """);
        }
    }
}
