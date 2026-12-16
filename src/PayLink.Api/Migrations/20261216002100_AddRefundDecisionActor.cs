using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PayLink.Api.Data;

#nullable disable

namespace PayLink.Api.Migrations;

[DbContext(typeof(PayLinkDbContext))]
[Migration("20261216002100_AddRefundDecisionActor")]
public sealed class AddRefundDecisionActor : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "DecidedBy",
            table: "REFUND_REQUESTS",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_REFUND_REQUESTS_DecidedBy",
            table: "REFUND_REQUESTS",
            column: "DecidedBy");

        migrationBuilder.AddForeignKey(
            name: "FK_REFUND_REQUESTS_USERS_DecidedBy",
            table: "REFUND_REQUESTS",
            column: "DecidedBy",
            principalTable: "USERS",
            principalColumn: "Id");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_REFUND_REQUESTS_USERS_DecidedBy",
            table: "REFUND_REQUESTS");

        migrationBuilder.DropIndex(
            name: "IX_REFUND_REQUESTS_DecidedBy",
            table: "REFUND_REQUESTS");

        migrationBuilder.DropColumn(
            name: "DecidedBy",
            table: "REFUND_REQUESTS");
    }
}
