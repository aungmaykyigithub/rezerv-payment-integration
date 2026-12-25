using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RezervPayment.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ClaimInvoiceCard : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "card_claimed",
                table: "transaction",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            // Older successful invoices have no reliable token-to-invoice link.
            migrationBuilder.Sql("UPDATE `transaction` SET card_claimed = 1 WHERE status = 'Succeeded'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "card_claimed",
                table: "transaction");
        }
    }
}
