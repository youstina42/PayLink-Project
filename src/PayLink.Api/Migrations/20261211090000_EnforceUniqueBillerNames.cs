using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PayLink.Api.Data;

#nullable disable

namespace PayLink.Api.Migrations;

[DbContext(typeof(PayLinkDbContext))]
[Migration("20261211090000_EnforceUniqueBillerNames")]
public sealed class EnforceUniqueBillerNames : Migration
{
    private const string DuplicatePreflightSql = """
        IF EXISTS
        (
            SELECT 1
            FROM dbo.BILLERS AS a WITH (TABLOCKX, HOLDLOCK)
            JOIN dbo.BILLERS AS b WITH (TABLOCKX, HOLDLOCK)
              ON a.Id < b.Id
             AND LTRIM(RTRIM(a.Name)) COLLATE Latin1_General_100_CI_AS_SC
               = LTRIM(RTRIM(b.Name)) COLLATE Latin1_General_100_CI_AS_SC
        )
            THROW 51002, 'Cannot enable biller-name uniqueness: duplicate names exist.', 1;
        """;

    private const string CreateTriggerSql = """
        CREATE TRIGGER dbo.TR_BILLERS_Name_Unique
        ON dbo.BILLERS
        AFTER INSERT, UPDATE
        AS
        BEGIN
            SET NOCOUNT ON;

            DECLARE @lockResult int;

            EXEC @lockResult = sys.sp_getapplock
                @Resource = N'PayLink:BILLERS:NameUniqueness',
                @LockMode = 'Exclusive',
                @LockOwner = 'Transaction',
                @LockTimeout = 10000,
                @DbPrincipal = N'public';

            IF @lockResult < 0
                THROW 51010, 'Could not acquire the biller-name uniqueness lock.', 1;

            IF EXISTS
            (
                SELECT 1
                FROM inserted AS i
                JOIN dbo.BILLERS AS b WITH (READUNCOMMITTED)
                  ON b.Id <> i.Id
                 AND LTRIM(RTRIM(b.Name)) COLLATE Latin1_General_100_CI_AS_SC
                   = LTRIM(RTRIM(i.Name)) COLLATE Latin1_General_100_CI_AS_SC
            )
                THROW 51000, 'Biller name already exists.', 1;
        END;
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // SQL Server holds these locks until this migration transaction completes.
        migrationBuilder.Sql(DuplicatePreflightSql);
        migrationBuilder.Sql($"""
            EXEC(N'{CreateTriggerSql.Replace("'", "''")}');
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP TRIGGER IF EXISTS dbo.TR_BILLERS_Name_Unique;");
    }
}
