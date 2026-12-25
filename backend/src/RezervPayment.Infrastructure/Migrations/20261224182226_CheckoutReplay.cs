using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RezervPayment.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CheckoutReplay : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "checkout_status",
                table: "transaction",
                type: "varchar(16)",
                maxLength: 16,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<int>(
                name: "customer_card_id",
                table: "transaction",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "payment_token",
                table: "transaction",
                type: "text",
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "redirect_url",
                table: "transaction",
                type: "text",
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "checkout_status",
                table: "transaction");

            migrationBuilder.DropColumn(
                name: "customer_card_id",
                table: "transaction");

            migrationBuilder.DropColumn(
                name: "payment_token",
                table: "transaction");

            migrationBuilder.DropColumn(
                name: "redirect_url",
                table: "transaction");
        }
    }
}
