using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PayLink.Api.Data;

#nullable disable

namespace PayLink.Api.Migrations;

[DbContext(typeof(PayLinkDbContext))]
[Migration("20261208213040_AccountsAndWalletRegistrationAndLimits")]
public partial class AccountsAndWalletRegistrationAndLimits : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "RegistrationOperationId",
            table: "CUSTOMERS",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_CUSTOMERS_RegistrationOperationId",
            table: "CUSTOMERS",
            column: "RegistrationOperationId",
            unique: true,
            filter: "[RegistrationOperationId] IS NOT NULL");

        migrationBuilder.Sql(@"
IF NOT EXISTS (SELECT 1 FROM [LIMIT_RULES] WHERE [VerificationLevel] = N'Basic')
BEGIN
    INSERT INTO [LIMIT_RULES] ([Id], [VerificationLevel], [MinPayment], [MaxPayment], [DailyLimit])
    VALUES ('a6a34536-8a8b-41fd-a109-e53c44ca8001', N'Basic', 5.00, 10000.00, 5000.00);
END;
IF NOT EXISTS (SELECT 1 FROM [LIMIT_RULES] WHERE [VerificationLevel] = N'Verified')
BEGIN
    INSERT INTO [LIMIT_RULES] ([Id], [VerificationLevel], [MinPayment], [MaxPayment], [DailyLimit])
    VALUES ('a6a34536-8a8b-41fd-a109-e53c44ca8002', N'Verified', 5.00, 10000.00, 30000.00);
END;");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DeleteData(
            table: "LIMIT_RULES",
            keyColumn: "Id",
            keyValue: new Guid("a6a34536-8a8b-41fd-a109-e53c44ca8001"));

        migrationBuilder.DeleteData(
            table: "LIMIT_RULES",
            keyColumn: "Id",
            keyValue: new Guid("a6a34536-8a8b-41fd-a109-e53c44ca8002"));

        migrationBuilder.DropIndex(
            name: "IX_CUSTOMERS_RegistrationOperationId",
            table: "CUSTOMERS");

        migrationBuilder.DropColumn(
            name: "RegistrationOperationId",
            table: "CUSTOMERS");
    }
}
