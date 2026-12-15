using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PayLink.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddPaymentInputsHistoryOrderingAndRefundConstraints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Preflight compatibility check: report duplicate active refund requests
            // instead of silently deleting or modifying historical records.
            migrationBuilder.Sql(
                """
                IF EXISTS (
                    SELECT [PaymentId]
                    FROM [REFUND_REQUESTS]
                    WHERE [Status] IN ('PENDING', 'APPROVED')
                    GROUP BY [PaymentId]
                    HAVING COUNT(*) > 1
                )
                BEGIN
                    THROW 51002, 'Duplicate active (PENDING or APPROVED) refund requests exist for the same payment. Resolve them manually before applying this migration.', 1;
                END;
                """);

            migrationBuilder.DropIndex(
                name: "IX_REFUND_REQUESTS_PaymentId",
                table: "REFUND_REQUESTS");

            migrationBuilder.DropIndex(
                name: "IX_PAYMENT_HISTORY_EVENTS_PaymentId",
                table: "PAYMENT_HISTORY_EVENTS");

            migrationBuilder.CreateSequence(
                name: "PaymentHistorySequence");

            migrationBuilder.AddColumn<string>(
                name: "BillerInputsJson",
                table: "PAYMENTS",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProviderReference",
                table: "PAYMENTS",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "SequenceNumber",
                table: "PAYMENT_HISTORY_EVENTS",
                type: "bigint",
                nullable: true,
                defaultValueSql: "NEXT VALUE FOR [PaymentHistorySequence]");

            migrationBuilder.CreateIndex(
                name: "IX_REFUND_REQUESTS_PaymentId",
                table: "REFUND_REQUESTS",
                column: "PaymentId",
                unique: true,
                filter: "[Status] IN ('PENDING', 'APPROVED')");

            migrationBuilder.CreateIndex(
                name: "IX_PAYMENT_HISTORY_EVENTS_PaymentId_SequenceNumber",
                table: "PAYMENT_HISTORY_EVENTS",
                columns: new[] { "PaymentId", "SequenceNumber" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_REFUND_REQUESTS_PaymentId",
                table: "REFUND_REQUESTS");

            migrationBuilder.DropIndex(
                name: "IX_PAYMENT_HISTORY_EVENTS_PaymentId_SequenceNumber",
                table: "PAYMENT_HISTORY_EVENTS");

            migrationBuilder.DropColumn(
                name: "BillerInputsJson",
                table: "PAYMENTS");

            migrationBuilder.DropColumn(
                name: "ProviderReference",
                table: "PAYMENTS");

            migrationBuilder.DropColumn(
                name: "SequenceNumber",
                table: "PAYMENT_HISTORY_EVENTS");

            migrationBuilder.DropSequence(
                name: "PaymentHistorySequence");

            migrationBuilder.CreateIndex(
                name: "IX_REFUND_REQUESTS_PaymentId",
                table: "REFUND_REQUESTS",
                column: "PaymentId");

            migrationBuilder.CreateIndex(
                name: "IX_PAYMENT_HISTORY_EVENTS_PaymentId",
                table: "PAYMENT_HISTORY_EVENTS",
                column: "PaymentId");
        }
    }
}
