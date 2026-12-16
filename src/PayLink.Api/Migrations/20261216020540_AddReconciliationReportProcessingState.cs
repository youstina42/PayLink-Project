using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PayLink.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddReconciliationReportProcessingState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsProcessed",
                table: "RECONCILIATION_REPORTS",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.Sql(
                """
                UPDATE [RECONCILIATION_REPORTS]
                SET [IsProcessed] = CASE
                    WHEN [NoDifferences] = 1
                         OR [MatchedCount] > 0
                         OR [ResolvedUnknownCount] > 0
                         OR EXISTS (
                             SELECT 1
                             FROM [RECONCILIATION_DIFFERENCES] AS [d]
                             WHERE [d].[ReportId] = [RECONCILIATION_REPORTS].[Id])
                    THEN 1
                    ELSE 0
                END
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsProcessed",
                table: "RECONCILIATION_REPORTS");
        }
    }
}
