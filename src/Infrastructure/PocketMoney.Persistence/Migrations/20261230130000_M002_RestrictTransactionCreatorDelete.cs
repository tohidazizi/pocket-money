using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PocketMoney.Persistence.Migrations
{
    /// <summary>
    /// Forward-only migration M002 (code review v01.1.0 L5): changes
    /// <c>fk_transactions_parents_creator_id</c> from <c>ON DELETE CASCADE</c>
    /// to <c>ON DELETE RESTRICT</c> so removing a parent row individually can
    /// never wipe append-only ledger history (whole-household deletion in C4
    /// deletes transactions explicitly inside a transaction).
    /// </summary>
    public partial class M002_RestrictTransactionCreatorDelete : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_transactions_parents_creator_id",
                table: "transactions");

            migrationBuilder.AddForeignKey(
                name: "fk_transactions_parents_creator_id",
                table: "transactions",
                column: "creator_id",
                principalTable: "parents",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_transactions_parents_creator_id",
                table: "transactions");

            migrationBuilder.AddForeignKey(
                name: "fk_transactions_parents_creator_id",
                table: "transactions",
                column: "creator_id",
                principalTable: "parents",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
