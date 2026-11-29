using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PayLink.Api.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BILLERS",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ServiceType = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Protocol = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    AdapterKey = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BILLERS", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "LIMIT_RULES",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VerificationLevel = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    MinPayment = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    MaxPayment = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    DailyLimit = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LIMIT_RULES", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "USERS",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Role = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    PasswordHash = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_USERS", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "BATCH_FILES",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BillerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FileName = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    TotalPayments = table.Column<int>(type: "int", nullable: false),
                    ResultFile = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BATCH_FILES", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BATCH_FILES_BILLERS_BillerId",
                        column: x => x.BillerId,
                        principalTable: "BILLERS",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "BILLER_SERVICES",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BillerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    MinAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    MaxAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BILLER_SERVICES", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BILLER_SERVICES_BILLERS_BillerId",
                        column: x => x.BillerId,
                        principalTable: "BILLERS",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "PROMOTIONS",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BillerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StartDate = table.Column<DateOnly>(type: "date", nullable: false),
                    EndDate = table.Column<DateOnly>(type: "date", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PROMOTIONS", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PROMOTIONS_BILLERS_BillerId",
                        column: x => x.BillerId,
                        principalTable: "BILLERS",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "SETTLEMENT_FILES",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BillerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FileDate = table.Column<DateOnly>(type: "date", nullable: false),
                    ImportedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SETTLEMENT_FILES", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SETTLEMENT_FILES_BILLERS_BillerId",
                        column: x => x.BillerId,
                        principalTable: "BILLERS",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "AGENTS",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ShopName = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AGENTS", x => x.UserId);
                    table.ForeignKey(
                        name: "FK_AGENTS_USERS_UserId",
                        column: x => x.UserId,
                        principalTable: "USERS",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "AUDIT_LOG_ENTRIES",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ActorType = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Action = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    EntityType = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    EntityId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Why = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    OldValue = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    NewValue = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    At = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AUDIT_LOG_ENTRIES", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AUDIT_LOG_ENTRIES_USERS_ActorUserId",
                        column: x => x.ActorUserId,
                        principalTable: "USERS",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "CUSTOMERS",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VerificationLevel = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    RegisteredAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CUSTOMERS", x => x.UserId);
                    table.ForeignKey(
                        name: "FK_CUSTOMERS_USERS_UserId",
                        column: x => x.UserId,
                        principalTable: "USERS",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "WALLETS",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OwnerUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OwnerType = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Currency = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WALLETS", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WALLETS_USERS_OwnerUserId",
                        column: x => x.OwnerUserId,
                        principalTable: "USERS",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "FEE_RULES",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ServiceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Type = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Value = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    MinFee = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Tiers = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FEE_RULES", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FEE_RULES_BILLER_SERVICES_ServiceId",
                        column: x => x.ServiceId,
                        principalTable: "BILLER_SERVICES",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "REQUIRED_FIELDS",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ServiceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Label = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Type = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ValidationRule = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_REQUIRED_FIELDS", x => x.Id);
                    table.ForeignKey(
                        name: "FK_REQUIRED_FIELDS_BILLER_SERVICES_ServiceId",
                        column: x => x.ServiceId,
                        principalTable: "BILLER_SERVICES",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "RECONCILIATION_REPORTS",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SettlementFileId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReportDate = table.Column<DateOnly>(type: "date", nullable: false),
                    NoDifferences = table.Column<bool>(type: "bit", nullable: false),
                    GeneratedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RECONCILIATION_REPORTS", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RECONCILIATION_REPORTS_SETTLEMENT_FILES_SettlementFileId",
                        column: x => x.SettlementFileId,
                        principalTable: "SETTLEMENT_FILES",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "SETTLEMENT_ROWS",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SettlementFileId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Reference = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SETTLEMENT_ROWS", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SETTLEMENT_ROWS_SETTLEMENT_FILES_SettlementFileId",
                        column: x => x.SettlementFileId,
                        principalTable: "SETTLEMENT_FILES",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "ACCOUNTS",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ACCOUNTS", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ACCOUNTS_CUSTOMERS_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "CUSTOMERS",
                        principalColumn: "UserId");
                });

            migrationBuilder.CreateTable(
                name: "BILL_INQUIRIES",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ServiceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FieldValues = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    AmountDue = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Fee = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Total = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BILL_INQUIRIES", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BILL_INQUIRIES_BILLER_SERVICES_ServiceId",
                        column: x => x.ServiceId,
                        principalTable: "BILLER_SERVICES",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_BILL_INQUIRIES_CUSTOMERS_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "CUSTOMERS",
                        principalColumn: "UserId");
                });

            migrationBuilder.CreateTable(
                name: "ACCOUNT_BLOCKS",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Source = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    StartsAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ACCOUNT_BLOCKS", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ACCOUNT_BLOCKS_ACCOUNTS_AccountId",
                        column: x => x.AccountId,
                        principalTable: "ACCOUNTS",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "PAYMENTS",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Reference = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ServiceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InquiryId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    BatchFileId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Fee = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Total = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    CommissionAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    State = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    RejectionReason = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    AwaitingReconciliation = table.Column<bool>(type: "bit", nullable: false),
                    MinAmountSnapshot = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    MaxAmountSnapshot = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PAYMENTS", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PAYMENTS_AGENTS_AgentId",
                        column: x => x.AgentId,
                        principalTable: "AGENTS",
                        principalColumn: "UserId");
                    table.ForeignKey(
                        name: "FK_PAYMENTS_BATCH_FILES_BatchFileId",
                        column: x => x.BatchFileId,
                        principalTable: "BATCH_FILES",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_PAYMENTS_BILLER_SERVICES_ServiceId",
                        column: x => x.ServiceId,
                        principalTable: "BILLER_SERVICES",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_PAYMENTS_BILL_INQUIRIES_InquiryId",
                        column: x => x.InquiryId,
                        principalTable: "BILL_INQUIRIES",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_PAYMENTS_CUSTOMERS_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "CUSTOMERS",
                        principalColumn: "UserId");
                });

            migrationBuilder.CreateTable(
                name: "CALLBACKS",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ProviderEventId = table.Column<string>(type: "nvarchar(450)", nullable: true),
                    Reference = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Outcome = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ReceivedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CALLBACKS", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CALLBACKS_PAYMENTS_PaymentId",
                        column: x => x.PaymentId,
                        principalTable: "PAYMENTS",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "FUNDS_HOLDS",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WalletId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FUNDS_HOLDS", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FUNDS_HOLDS_PAYMENTS_PaymentId",
                        column: x => x.PaymentId,
                        principalTable: "PAYMENTS",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_FUNDS_HOLDS_WALLETS_WalletId",
                        column: x => x.WalletId,
                        principalTable: "WALLETS",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "IDEMPOTENCY_KEYS",
                columns: table => new
                {
                    Key = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestHash = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IDEMPOTENCY_KEYS", x => x.Key);
                    table.ForeignKey(
                        name: "FK_IDEMPOTENCY_KEYS_CUSTOMERS_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "CUSTOMERS",
                        principalColumn: "UserId");
                    table.ForeignKey(
                        name: "FK_IDEMPOTENCY_KEYS_PAYMENTS_PaymentId",
                        column: x => x.PaymentId,
                        principalTable: "PAYMENTS",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "NOTIFICATIONS",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Channel = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    TemplateKey = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Message = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    RetryCount = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NOTIFICATIONS", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NOTIFICATIONS_CUSTOMERS_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "CUSTOMERS",
                        principalColumn: "UserId");
                    table.ForeignKey(
                        name: "FK_NOTIFICATIONS_PAYMENTS_PaymentId",
                        column: x => x.PaymentId,
                        principalTable: "PAYMENTS",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "PAYMENT_HISTORY_EVENTS",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FromState = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ToState = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    At = table.Column<DateTime>(type: "datetime2", nullable: false),
                    BillerResponse = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ErrorCode = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PAYMENT_HISTORY_EVENTS", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PAYMENT_HISTORY_EVENTS_PAYMENTS_PaymentId",
                        column: x => x.PaymentId,
                        principalTable: "PAYMENTS",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "RECONCILIATION_DIFFERENCES",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReportId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Reference = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    SettlementStatus = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    PaylinkStatus = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Resolved = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RECONCILIATION_DIFFERENCES", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RECONCILIATION_DIFFERENCES_PAYMENTS_PaymentId",
                        column: x => x.PaymentId,
                        principalTable: "PAYMENTS",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_RECONCILIATION_DIFFERENCES_RECONCILIATION_REPORTS_ReportId",
                        column: x => x.ReportId,
                        principalTable: "RECONCILIATION_REPORTS",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "REFUND_REQUESTS",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ApprovedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Status = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    DecidedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_REFUND_REQUESTS", x => x.Id);
                    table.ForeignKey(
                        name: "FK_REFUND_REQUESTS_CUSTOMERS_RequestedBy",
                        column: x => x.RequestedBy,
                        principalTable: "CUSTOMERS",
                        principalColumn: "UserId");
                    table.ForeignKey(
                        name: "FK_REFUND_REQUESTS_PAYMENTS_PaymentId",
                        column: x => x.PaymentId,
                        principalTable: "PAYMENTS",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_REFUND_REQUESTS_USERS_ApprovedBy",
                        column: x => x.ApprovedBy,
                        principalTable: "USERS",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "RETRY_ATTEMPTS",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AttemptNo = table.Column<int>(type: "int", nullable: false),
                    ScheduledAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ExecutedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Result = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RETRY_ATTEMPTS", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RETRY_ATTEMPTS_PAYMENTS_PaymentId",
                        column: x => x.PaymentId,
                        principalTable: "PAYMENTS",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "LEDGER_ENTRIES",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WalletId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    HoldId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Type = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Currency = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LEDGER_ENTRIES", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LEDGER_ENTRIES_FUNDS_HOLDS_HoldId",
                        column: x => x.HoldId,
                        principalTable: "FUNDS_HOLDS",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_LEDGER_ENTRIES_WALLETS_WalletId",
                        column: x => x.WalletId,
                        principalTable: "WALLETS",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "TOP_UPS",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WalletId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LedgerEntryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AgentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Method = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TOP_UPS", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TOP_UPS_AGENTS_AgentId",
                        column: x => x.AgentId,
                        principalTable: "AGENTS",
                        principalColumn: "UserId");
                    table.ForeignKey(
                        name: "FK_TOP_UPS_LEDGER_ENTRIES_LedgerEntryId",
                        column: x => x.LedgerEntryId,
                        principalTable: "LEDGER_ENTRIES",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_TOP_UPS_WALLETS_WalletId",
                        column: x => x.WalletId,
                        principalTable: "WALLETS",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_ACCOUNT_BLOCKS_AccountId",
                table: "ACCOUNT_BLOCKS",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_ACCOUNTS_CustomerId",
                table: "ACCOUNTS",
                column: "CustomerId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AUDIT_LOG_ENTRIES_ActorUserId",
                table: "AUDIT_LOG_ENTRIES",
                column: "ActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_BATCH_FILES_BillerId",
                table: "BATCH_FILES",
                column: "BillerId");

            migrationBuilder.CreateIndex(
                name: "IX_BILL_INQUIRIES_CustomerId",
                table: "BILL_INQUIRIES",
                column: "CustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_BILL_INQUIRIES_ServiceId",
                table: "BILL_INQUIRIES",
                column: "ServiceId");

            migrationBuilder.CreateIndex(
                name: "IX_BILLER_SERVICES_BillerId",
                table: "BILLER_SERVICES",
                column: "BillerId");

            migrationBuilder.CreateIndex(
                name: "IX_BILLERS_Code",
                table: "BILLERS",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CALLBACKS_PaymentId",
                table: "CALLBACKS",
                column: "PaymentId");

            migrationBuilder.CreateIndex(
                name: "IX_CALLBACKS_ProviderEventId",
                table: "CALLBACKS",
                column: "ProviderEventId",
                unique: true,
                filter: "[ProviderEventId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FEE_RULES_ServiceId",
                table: "FEE_RULES",
                column: "ServiceId");

            migrationBuilder.CreateIndex(
                name: "IX_FUNDS_HOLDS_PaymentId",
                table: "FUNDS_HOLDS",
                column: "PaymentId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FUNDS_HOLDS_WalletId",
                table: "FUNDS_HOLDS",
                column: "WalletId");

            migrationBuilder.CreateIndex(
                name: "IX_IDEMPOTENCY_KEYS_CustomerId",
                table: "IDEMPOTENCY_KEYS",
                column: "CustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_IDEMPOTENCY_KEYS_PaymentId",
                table: "IDEMPOTENCY_KEYS",
                column: "PaymentId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LEDGER_ENTRIES_HoldId",
                table: "LEDGER_ENTRIES",
                column: "HoldId");

            migrationBuilder.CreateIndex(
                name: "IX_LEDGER_ENTRIES_WalletId",
                table: "LEDGER_ENTRIES",
                column: "WalletId");

            migrationBuilder.CreateIndex(
                name: "IX_LIMIT_RULES_VerificationLevel",
                table: "LIMIT_RULES",
                column: "VerificationLevel",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NOTIFICATIONS_CustomerId",
                table: "NOTIFICATIONS",
                column: "CustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_NOTIFICATIONS_PaymentId",
                table: "NOTIFICATIONS",
                column: "PaymentId");

            migrationBuilder.CreateIndex(
                name: "IX_PAYMENT_HISTORY_EVENTS_PaymentId",
                table: "PAYMENT_HISTORY_EVENTS",
                column: "PaymentId");

            migrationBuilder.CreateIndex(
                name: "IX_PAYMENTS_AgentId",
                table: "PAYMENTS",
                column: "AgentId");

            migrationBuilder.CreateIndex(
                name: "IX_PAYMENTS_BatchFileId",
                table: "PAYMENTS",
                column: "BatchFileId");

            migrationBuilder.CreateIndex(
                name: "IX_PAYMENTS_CustomerId",
                table: "PAYMENTS",
                column: "CustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_PAYMENTS_InquiryId",
                table: "PAYMENTS",
                column: "InquiryId");

            migrationBuilder.CreateIndex(
                name: "IX_PAYMENTS_Reference",
                table: "PAYMENTS",
                column: "Reference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PAYMENTS_ServiceId",
                table: "PAYMENTS",
                column: "ServiceId");

            migrationBuilder.CreateIndex(
                name: "IX_PROMOTIONS_BillerId",
                table: "PROMOTIONS",
                column: "BillerId");

            migrationBuilder.CreateIndex(
                name: "IX_RECONCILIATION_DIFFERENCES_PaymentId",
                table: "RECONCILIATION_DIFFERENCES",
                column: "PaymentId");

            migrationBuilder.CreateIndex(
                name: "IX_RECONCILIATION_DIFFERENCES_ReportId",
                table: "RECONCILIATION_DIFFERENCES",
                column: "ReportId");

            migrationBuilder.CreateIndex(
                name: "IX_RECONCILIATION_REPORTS_SettlementFileId",
                table: "RECONCILIATION_REPORTS",
                column: "SettlementFileId");

            migrationBuilder.CreateIndex(
                name: "IX_REFUND_REQUESTS_ApprovedBy",
                table: "REFUND_REQUESTS",
                column: "ApprovedBy");

            migrationBuilder.CreateIndex(
                name: "IX_REFUND_REQUESTS_PaymentId",
                table: "REFUND_REQUESTS",
                column: "PaymentId");

            migrationBuilder.CreateIndex(
                name: "IX_REFUND_REQUESTS_RequestedBy",
                table: "REFUND_REQUESTS",
                column: "RequestedBy");

            migrationBuilder.CreateIndex(
                name: "IX_REQUIRED_FIELDS_ServiceId",
                table: "REQUIRED_FIELDS",
                column: "ServiceId");

            migrationBuilder.CreateIndex(
                name: "IX_RETRY_ATTEMPTS_PaymentId",
                table: "RETRY_ATTEMPTS",
                column: "PaymentId");

            migrationBuilder.CreateIndex(
                name: "IX_SETTLEMENT_FILES_BillerId",
                table: "SETTLEMENT_FILES",
                column: "BillerId");

            migrationBuilder.CreateIndex(
                name: "IX_SETTLEMENT_ROWS_SettlementFileId",
                table: "SETTLEMENT_ROWS",
                column: "SettlementFileId");

            migrationBuilder.CreateIndex(
                name: "IX_TOP_UPS_AgentId",
                table: "TOP_UPS",
                column: "AgentId");

            migrationBuilder.CreateIndex(
                name: "IX_TOP_UPS_LedgerEntryId",
                table: "TOP_UPS",
                column: "LedgerEntryId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TOP_UPS_WalletId",
                table: "TOP_UPS",
                column: "WalletId");

            migrationBuilder.CreateIndex(
                name: "IX_WALLETS_OwnerUserId",
                table: "WALLETS",
                column: "OwnerUserId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ACCOUNT_BLOCKS");

            migrationBuilder.DropTable(
                name: "AUDIT_LOG_ENTRIES");

            migrationBuilder.DropTable(
                name: "CALLBACKS");

            migrationBuilder.DropTable(
                name: "FEE_RULES");

            migrationBuilder.DropTable(
                name: "IDEMPOTENCY_KEYS");

            migrationBuilder.DropTable(
                name: "LIMIT_RULES");

            migrationBuilder.DropTable(
                name: "NOTIFICATIONS");

            migrationBuilder.DropTable(
                name: "PAYMENT_HISTORY_EVENTS");

            migrationBuilder.DropTable(
                name: "PROMOTIONS");

            migrationBuilder.DropTable(
                name: "RECONCILIATION_DIFFERENCES");

            migrationBuilder.DropTable(
                name: "REFUND_REQUESTS");

            migrationBuilder.DropTable(
                name: "REQUIRED_FIELDS");

            migrationBuilder.DropTable(
                name: "RETRY_ATTEMPTS");

            migrationBuilder.DropTable(
                name: "SETTLEMENT_ROWS");

            migrationBuilder.DropTable(
                name: "TOP_UPS");

            migrationBuilder.DropTable(
                name: "ACCOUNTS");

            migrationBuilder.DropTable(
                name: "RECONCILIATION_REPORTS");

            migrationBuilder.DropTable(
                name: "LEDGER_ENTRIES");

            migrationBuilder.DropTable(
                name: "SETTLEMENT_FILES");

            migrationBuilder.DropTable(
                name: "FUNDS_HOLDS");

            migrationBuilder.DropTable(
                name: "PAYMENTS");

            migrationBuilder.DropTable(
                name: "WALLETS");

            migrationBuilder.DropTable(
                name: "AGENTS");

            migrationBuilder.DropTable(
                name: "BATCH_FILES");

            migrationBuilder.DropTable(
                name: "BILL_INQUIRIES");

            migrationBuilder.DropTable(
                name: "BILLER_SERVICES");

            migrationBuilder.DropTable(
                name: "CUSTOMERS");

            migrationBuilder.DropTable(
                name: "BILLERS");

            migrationBuilder.DropTable(
                name: "USERS");
        }
    }
}
