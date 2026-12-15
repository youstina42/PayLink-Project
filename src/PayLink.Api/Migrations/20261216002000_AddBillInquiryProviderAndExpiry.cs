using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PayLink.Api.Data;

#nullable disable

namespace PayLink.Api.Migrations;

[DbContext(typeof(PayLinkDbContext))]
[Migration("20261216002000_AddBillInquiryProviderAndExpiry")]
public sealed class AddBillInquiryProviderAndExpiry : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ProviderReference",
            table: "BILL_INQUIRIES",
            type: "nvarchar(128)",
            maxLength: 128,
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "ExpiresAtUtc",
            table: "BILL_INQUIRIES",
            type: "datetime2",
            nullable: true);

        migrationBuilder.Sql(
            "UPDATE [BILL_INQUIRIES] SET [ExpiresAtUtc] = DATEADD(minute, 10, [CreatedAt])");

        migrationBuilder.AlterColumn<DateTime>(
            name: "ExpiresAtUtc",
            table: "BILL_INQUIRIES",
            type: "datetime2",
            nullable: false,
            oldClrType: typeof(DateTime),
            oldType: "datetime2",
            oldNullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ProviderReference",
            table: "BILL_INQUIRIES");

        migrationBuilder.DropColumn(
            name: "ExpiresAtUtc",
            table: "BILL_INQUIRIES");
    }
}
