using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PayLink.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddBatch3ReconciliationAndNotificationReliability : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SETTLEMENT_FILES_BillerId",
                table: "SETTLEMENT_FILES");

            migrationBuilder.AddColumn<string>(
                name: "Currency",
                table: "SETTLEMENT_ROWS",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "EGP");

            migrationBuilder.AddColumn<string>(
                name: "ProviderReference",
                table: "SETTLEMENT_ROWS",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ContentHash",
                table: "SETTLEMENT_FILES",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Currency",
                table: "SETTLEMENT_FILES",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "EGP");

            migrationBuilder.AddColumn<Guid>(
                name: "ImportedByUserId",
                table: "SETTLEMENT_FILES",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsAuthoritativeFinal",
                table: "SETTLEMENT_FILES",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "RevisionNumber",
                table: "SETTLEMENT_FILES",
                type: "int",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<int>(
                name: "MatchedCount",
                table: "RECONCILIATION_REPORTS",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "ResolvedUnknownCount",
                table: "RECONCILIATION_REPORTS",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "TotalSettlementRows",
                table: "RECONCILIATION_REPORTS",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "EvidenceJson",
                table: "RECONCILIATION_DIFFERENCES",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResolutionDecision",
                table: "RECONCILIATION_DIFFERENCES",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResolutionReason",
                table: "RECONCILIATION_DIFFERENCES",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ResolvedAt",
                table: "RECONCILIATION_DIFFERENCES",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ResolvedByUserId",
                table: "RECONCILIATION_DIFFERENCES",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "RECONCILIATION_DIFFERENCES",
                type: "rowversion",
                rowVersion: true,
                nullable: false,
                defaultValue: new byte[0]);

            migrationBuilder.AlterColumn<string>(
                name: "Status",
                table: "NOTIFICATIONS",
                type: "nvarchar(450)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");

            migrationBuilder.AddColumn<int>(
                name: "AttemptCount",
                table: "NOTIFICATIONS",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "ClaimOwner",
                table: "NOTIFICATIONS",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ClaimedUntil",
                table: "NOTIFICATIONS",
                type: "datetime2",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "RECONCILIATION_JOB_RUNS",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BillerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReportDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    AttemptCount = table.Column<int>(type: "int", nullable: false),
                    ClaimOwner = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    ClaimedUntil = table.Column<DateTime>(type: "datetime2", nullable: true),
                    NextAttemptAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    SettlementFileId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ReportId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LastError = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    StartedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CompletedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RECONCILIATION_JOB_RUNS", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RECONCILIATION_JOB_RUNS_BILLERS_BillerId",
                        column: x => x.BillerId,
                        principalTable: "BILLERS",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_RECONCILIATION_JOB_RUNS_RECONCILIATION_REPORTS_ReportId",
                        column: x => x.ReportId,
                        principalTable: "RECONCILIATION_REPORTS",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_RECONCILIATION_JOB_RUNS_SETTLEMENT_FILES_SettlementFileId",
                        column: x => x.SettlementFileId,
                        principalTable: "SETTLEMENT_FILES",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_SETTLEMENT_FILES_BillerId_FileDate_ContentHash",
                table: "SETTLEMENT_FILES",
                columns: new[] { "BillerId", "FileDate", "ContentHash" },
                unique: true,
                filter: "[ContentHash] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SETTLEMENT_FILES_ImportedByUserId",
                table: "SETTLEMENT_FILES",
                column: "ImportedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_RECONCILIATION_DIFFERENCES_ResolvedByUserId",
                table: "RECONCILIATION_DIFFERENCES",
                column: "ResolvedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_NOTIFICATIONS_Status_NextAttemptAt_ClaimedUntil",
                table: "NOTIFICATIONS",
                columns: new[] { "Status", "NextAttemptAt", "ClaimedUntil" });

            migrationBuilder.CreateIndex(
                name: "IX_RECONCILIATION_JOB_RUNS_BillerId_ReportDate",
                table: "RECONCILIATION_JOB_RUNS",
                columns: new[] { "BillerId", "ReportDate" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RECONCILIATION_JOB_RUNS_ReportId",
                table: "RECONCILIATION_JOB_RUNS",
                column: "ReportId");

            migrationBuilder.CreateIndex(
                name: "IX_RECONCILIATION_JOB_RUNS_SettlementFileId",
                table: "RECONCILIATION_JOB_RUNS",
                column: "SettlementFileId");

            migrationBuilder.CreateIndex(
                name: "IX_RECONCILIATION_JOB_RUNS_Status_NextAttemptAt_ClaimedUntil",
                table: "RECONCILIATION_JOB_RUNS",
                columns: new[] { "Status", "NextAttemptAt", "ClaimedUntil" });

            migrationBuilder.AddForeignKey(
                name: "FK_RECONCILIATION_DIFFERENCES_USERS_ResolvedByUserId",
                table: "RECONCILIATION_DIFFERENCES",
                column: "ResolvedByUserId",
                principalTable: "USERS",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_SETTLEMENT_FILES_USERS_ImportedByUserId",
                table: "SETTLEMENT_FILES",
                column: "ImportedByUserId",
                principalTable: "USERS",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_RECONCILIATION_DIFFERENCES_USERS_ResolvedByUserId",
                table: "RECONCILIATION_DIFFERENCES");

            migrationBuilder.DropForeignKey(
                name: "FK_SETTLEMENT_FILES_USERS_ImportedByUserId",
                table: "SETTLEMENT_FILES");

            migrationBuilder.DropTable(
                name: "RECONCILIATION_JOB_RUNS");

            migrationBuilder.DropIndex(
                name: "IX_SETTLEMENT_FILES_BillerId_FileDate_ContentHash",
                table: "SETTLEMENT_FILES");

            migrationBuilder.DropIndex(
                name: "IX_SETTLEMENT_FILES_ImportedByUserId",
                table: "SETTLEMENT_FILES");

            migrationBuilder.DropIndex(
                name: "IX_RECONCILIATION_DIFFERENCES_ResolvedByUserId",
                table: "RECONCILIATION_DIFFERENCES");

            migrationBuilder.DropIndex(
                name: "IX_NOTIFICATIONS_Status_NextAttemptAt_ClaimedUntil",
                table: "NOTIFICATIONS");

            migrationBuilder.DropColumn(
                name: "Currency",
                table: "SETTLEMENT_ROWS");

            migrationBuilder.DropColumn(
                name: "ProviderReference",
                table: "SETTLEMENT_ROWS");

            migrationBuilder.DropColumn(
                name: "ContentHash",
                table: "SETTLEMENT_FILES");

            migrationBuilder.DropColumn(
                name: "Currency",
                table: "SETTLEMENT_FILES");

            migrationBuilder.DropColumn(
                name: "ImportedByUserId",
                table: "SETTLEMENT_FILES");

            migrationBuilder.DropColumn(
                name: "IsAuthoritativeFinal",
                table: "SETTLEMENT_FILES");

            migrationBuilder.DropColumn(
                name: "RevisionNumber",
                table: "SETTLEMENT_FILES");

            migrationBuilder.DropColumn(
                name: "MatchedCount",
                table: "RECONCILIATION_REPORTS");

            migrationBuilder.DropColumn(
                name: "ResolvedUnknownCount",
                table: "RECONCILIATION_REPORTS");

            migrationBuilder.DropColumn(
                name: "TotalSettlementRows",
                table: "RECONCILIATION_REPORTS");

            migrationBuilder.DropColumn(
                name: "EvidenceJson",
                table: "RECONCILIATION_DIFFERENCES");

            migrationBuilder.DropColumn(
                name: "ResolutionDecision",
                table: "RECONCILIATION_DIFFERENCES");

            migrationBuilder.DropColumn(
                name: "ResolutionReason",
                table: "RECONCILIATION_DIFFERENCES");

            migrationBuilder.DropColumn(
                name: "ResolvedAt",
                table: "RECONCILIATION_DIFFERENCES");

            migrationBuilder.DropColumn(
                name: "ResolvedByUserId",
                table: "RECONCILIATION_DIFFERENCES");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "RECONCILIATION_DIFFERENCES");

            migrationBuilder.DropColumn(
                name: "AttemptCount",
                table: "NOTIFICATIONS");

            migrationBuilder.DropColumn(
                name: "ClaimOwner",
                table: "NOTIFICATIONS");

            migrationBuilder.DropColumn(
                name: "ClaimedUntil",
                table: "NOTIFICATIONS");

            migrationBuilder.AlterColumn<string>(
                name: "Status",
                table: "NOTIFICATIONS",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(450)");

            migrationBuilder.CreateIndex(
                name: "IX_SETTLEMENT_FILES_BillerId",
                table: "SETTLEMENT_FILES",
                column: "BillerId");
        }
    }
}
