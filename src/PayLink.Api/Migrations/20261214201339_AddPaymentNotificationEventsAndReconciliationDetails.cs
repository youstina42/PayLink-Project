using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PayLink.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddPaymentNotificationEventsAndReconciliationDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Details",
                table: "RECONCILIATION_DIFFERENCES",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "DifferenceType",
                table: "RECONCILIATION_DIFFERENCES",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<decimal>(
                name: "PayLinkAmount",
                table: "RECONCILIATION_DIFFERENCES",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "SettlementAmount",
                table: "RECONCILIATION_DIFFERENCES",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ChannelCode",
                table: "NOTIFICATIONS",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "PaymentHistoryEventId",
                table: "NOTIFICATIONS",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_NOTIFICATIONS_PaymentHistoryEventId_ChannelCode",
                table: "NOTIFICATIONS",
                columns: new[] { "PaymentHistoryEventId", "ChannelCode" },
                unique: true,
                filter: "[PaymentHistoryEventId] IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_NOTIFICATIONS_PAYMENT_HISTORY_EVENTS_PaymentHistoryEventId",
                table: "NOTIFICATIONS",
                column: "PaymentHistoryEventId",
                principalTable: "PAYMENT_HISTORY_EVENTS",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_NOTIFICATIONS_PAYMENT_HISTORY_EVENTS_PaymentHistoryEventId",
                table: "NOTIFICATIONS");

            migrationBuilder.DropIndex(
                name: "IX_NOTIFICATIONS_PaymentHistoryEventId_ChannelCode",
                table: "NOTIFICATIONS");

            migrationBuilder.DropColumn(
                name: "Details",
                table: "RECONCILIATION_DIFFERENCES");

            migrationBuilder.DropColumn(
                name: "DifferenceType",
                table: "RECONCILIATION_DIFFERENCES");

            migrationBuilder.DropColumn(
                name: "PayLinkAmount",
                table: "RECONCILIATION_DIFFERENCES");

            migrationBuilder.DropColumn(
                name: "SettlementAmount",
                table: "RECONCILIATION_DIFFERENCES");

            migrationBuilder.DropColumn(
                name: "ChannelCode",
                table: "NOTIFICATIONS");

            migrationBuilder.DropColumn(
                name: "PaymentHistoryEventId",
                table: "NOTIFICATIONS");
        }
    }
}
