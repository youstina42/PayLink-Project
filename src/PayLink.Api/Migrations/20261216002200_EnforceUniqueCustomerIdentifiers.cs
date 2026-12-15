using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PayLink.Api.Data;

#nullable disable

namespace PayLink.Api.Migrations;

[DbContext(typeof(PayLinkDbContext))]
[Migration("20261216002200_EnforceUniqueCustomerIdentifiers")]
public sealed class EnforceUniqueCustomerIdentifiers : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            IF EXISTS (
                SELECT [MobileNumber]
                FROM [CUSTOMERS]
                WHERE [MobileNumber] IS NOT NULL
                GROUP BY [MobileNumber]
                HAVING COUNT(*) > 1
            )
                THROW 51010, 'Resolve duplicate customer mobile numbers before applying this migration.', 1;

            IF EXISTS (
                SELECT [EmailAddress]
                FROM [CUSTOMERS]
                WHERE [EmailAddress] IS NOT NULL
                GROUP BY [EmailAddress]
                HAVING COUNT(*) > 1
            )
                THROW 51011, 'Resolve duplicate customer email addresses before applying this migration.', 1;
            """);

        migrationBuilder.CreateIndex(
            name: "IX_CUSTOMERS_MobileNumber",
            table: "CUSTOMERS",
            column: "MobileNumber",
            unique: true,
            filter: "[MobileNumber] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_CUSTOMERS_EmailAddress",
            table: "CUSTOMERS",
            column: "EmailAddress",
            unique: true,
            filter: "[EmailAddress] IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_CUSTOMERS_MobileNumber",
            table: "CUSTOMERS");

        migrationBuilder.DropIndex(
            name: "IX_CUSTOMERS_EmailAddress",
            table: "CUSTOMERS");
    }
}
