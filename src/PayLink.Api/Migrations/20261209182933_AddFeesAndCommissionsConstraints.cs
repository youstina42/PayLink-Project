using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PayLink.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddFeesAndCommissionsConstraints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
IF EXISTS (
    SELECT [ServiceId]
    FROM [FEE_RULES]
    GROUP BY [ServiceId]
    HAVING COUNT(*) > 1
)
    THROW 51000, 'Resolve duplicate fee rules per service before applying the FeesAndCommissions migration.', 1;

IF EXISTS (
    SELECT [PaymentId]
    FROM [LEDGER_ENTRIES]
    WHERE [Type] = N'COMMISSION' AND [PaymentId] IS NOT NULL
    GROUP BY [PaymentId]
    HAVING COUNT(*) > 1
)
    THROW 51001, 'Resolve duplicate commission ledger entries per payment before applying the FeesAndCommissions migration.', 1;

IF EXISTS (
    SELECT [p].[Id]
    FROM [PAYMENTS] AS [p]
    WHERE [p].[Fee] < 0 OR [p].[CommissionAmount] < 0
)
    THROW 51004, 'Resolve negative persisted payment fee or commission amounts before applying the FeesAndCommissions migration.', 1;

IF EXISTS (
    SELECT [l].[Id]
    FROM [LEDGER_ENTRIES] AS [l]
    WHERE [l].[Type] = N'COMMISSION' AND [l].[Amount] < 0
)
    THROW 51005, 'Resolve negative commission ledger amounts before applying the FeesAndCommissions migration.', 1;

IF EXISTS (
    SELECT [p].[Id]
    FROM [PAYMENTS] AS [p]
    LEFT JOIN [LEDGER_ENTRIES] AS [l]
        ON [l].[PaymentId] = [p].[Id] AND [l].[Type] = N'COMMISSION'
    GROUP BY [p].[Id], [p].[AgentId], [p].[CommissionAmount], [p].[Fee]
    HAVING ([p].[CommissionAmount] > 0 AND
            (COUNT([l].[Id]) <> 1 OR MAX([l].[Amount]) <> [p].[CommissionAmount] OR
             [p].[AgentId] IS NULL OR MAX([l].[Amount]) <> ROUND([p].[Fee] * 0.40, 2)))
        OR (COUNT([l].[Id]) = 1 AND
            ([p].[AgentId] IS NULL OR MAX([l].[Amount]) <> [p].[CommissionAmount] OR
             MAX([l].[Amount]) <> ROUND([p].[Fee] * 0.40, 2)))
)
    THROW 51002, 'Reconcile persisted commission amounts and ledger entries before applying the FeesAndCommissions migration.', 1;

IF EXISTS (
    SELECT [l].[Id]
    FROM [LEDGER_ENTRIES] AS [l]
    LEFT JOIN [PAYMENTS] AS [p] ON [p].[Id] = [l].[PaymentId]
    LEFT JOIN [WALLETS] AS [w] ON [w].[Id] = [l].[WalletId]
    WHERE [l].[Type] = N'COMMISSION'
      AND ([l].[PaymentId] IS NULL OR [p].[Id] IS NULL OR [p].[AgentId] IS NULL OR
           UPPER([p].[State]) <> N'COMPLETED' OR [w].[Id] IS NULL OR
           UPPER([w].[OwnerType]) <> N'AGENT' OR [w].[OwnerUserId] <> [p].[AgentId] OR
           [l].[Amount] <> ROUND([p].[Fee] * 0.40, 2))
)
    THROW 51003, 'Resolve commission ledger entries without a valid associated completed agent payment, matching agent wallet, or valid 40 percent amount before applying the FeesAndCommissions migration.', 1;");

            migrationBuilder.DropIndex(
                name: "IX_FEE_RULES_ServiceId",
                table: "FEE_RULES");

            migrationBuilder.CreateTable(
                name: "AGENT_COMMISSIONS",
                columns: table => new
                {
                    PaymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LedgerEntryId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AGENT_COMMISSIONS", x => x.PaymentId);
                    table.ForeignKey(
                        name: "FK_AGENT_COMMISSIONS_AGENTS_AgentId",
                        column: x => x.AgentId,
                        principalTable: "AGENTS",
                        principalColumn: "UserId");
                    table.ForeignKey(
                        name: "FK_AGENT_COMMISSIONS_LEDGER_ENTRIES_LedgerEntryId",
                        column: x => x.LedgerEntryId,
                        principalTable: "LEDGER_ENTRIES",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_AGENT_COMMISSIONS_PAYMENTS_PaymentId",
                        column: x => x.PaymentId,
                        principalTable: "PAYMENTS",
                        principalColumn: "Id");
                });

            migrationBuilder.Sql(@"
INSERT INTO [AGENT_COMMISSIONS] ([PaymentId], [AgentId], [LedgerEntryId], [Amount], [CreatedAt])
SELECT [p].[Id], [p].[AgentId], [l].[Id], [l].[Amount], [l].[CreatedAt]
FROM [PAYMENTS] AS [p]
INNER JOIN [LEDGER_ENTRIES] AS [l]
    ON [l].[PaymentId] = [p].[Id] AND [l].[Type] = N'COMMISSION';");

            migrationBuilder.CreateIndex(
                name: "IX_FEE_RULES_ServiceId",
                table: "FEE_RULES",
                column: "ServiceId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AGENT_COMMISSIONS_AgentId",
                table: "AGENT_COMMISSIONS",
                column: "AgentId");

            migrationBuilder.CreateIndex(
                name: "IX_AGENT_COMMISSIONS_LedgerEntryId",
                table: "AGENT_COMMISSIONS",
                column: "LedgerEntryId",
                unique: true,
                filter: "[LedgerEntryId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AGENT_COMMISSIONS");

            migrationBuilder.DropIndex(
                name: "IX_FEE_RULES_ServiceId",
                table: "FEE_RULES");

            migrationBuilder.CreateIndex(
                name: "IX_FEE_RULES_ServiceId",
                table: "FEE_RULES",
                column: "ServiceId");
        }
    }
}
