using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace PayLink.Api.Data;

public class PayLinkDbContext : DbContext
{
    private static long _inMemoryHistorySequence;

    public PayLinkDbContext(DbContextOptions<PayLinkDbContext> options)
        : base(options)
    {
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        AssignInMemoryHistorySequences();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default)
    {
        AssignInMemoryHistorySequences();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void AssignInMemoryHistorySequences()
    {
        if (Database.IsRelational())
        {
            return;
        }

        foreach (var entry in ChangeTracker.Entries<PaymentHistoryEvent>())
        {
            if (entry.State == EntityState.Added && entry.Entity.SequenceNumber is null)
            {
                entry.Entity.SequenceNumber = Interlocked.Increment(ref _inMemoryHistorySequence);
            }
        }
    }

    // Tables
    public DbSet<User> Users => Set<User>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Agent> Agents => Set<Agent>();
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<AccountBlock> AccountBlocks => Set<AccountBlock>();
    public DbSet<Wallet> Wallets => Set<Wallet>();
    public DbSet<LedgerEntry> LedgerEntries => Set<LedgerEntry>();
    public DbSet<FundsHold> FundsHolds => Set<FundsHold>();
    public DbSet<TopUp> TopUps => Set<TopUp>();
    public DbSet<Biller> Billers => Set<Biller>();
    public DbSet<BillerService> BillerServices => Set<BillerService>();
    public DbSet<RequiredField> RequiredFields => Set<RequiredField>();
    public DbSet<BillInquiry> BillInquiries => Set<BillInquiry>();
    public DbSet<BatchFile> BatchFiles => Set<BatchFile>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<AgentCommission> AgentCommissions => Set<AgentCommission>();
    public DbSet<IdempotencyKey> IdempotencyKeys => Set<IdempotencyKey>();
    public DbSet<PaymentHistoryEvent> PaymentHistoryEvents => Set<PaymentHistoryEvent>();
    public DbSet<RetryAttempt> RetryAttempts => Set<RetryAttempt>();
    public DbSet<Callback> Callbacks => Set<Callback>();
    public DbSet<RefundRequest> RefundRequests => Set<RefundRequest>();
    public DbSet<FeeRule> FeeRules => Set<FeeRule>();
    public DbSet<Promotion> Promotions => Set<Promotion>();
    public DbSet<LimitRule> LimitRules => Set<LimitRule>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<AuditLogEntry> AuditLogEntries => Set<AuditLogEntry>();
    public DbSet<SettlementFile> SettlementFiles => Set<SettlementFile>();
    public DbSet<SettlementRow> SettlementRows => Set<SettlementRow>();
    public DbSet<ReconciliationReport> ReconciliationReports => Set<ReconciliationReport>();
    public DbSet<ReconciliationDifference> ReconciliationDifferences => Set<ReconciliationDifference>();
    public DbSet<ReconciliationJobRun> ReconciliationJobRuns => Set<ReconciliationJobRun>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Table names
        modelBuilder.Entity<User>().ToTable("USERS");
        modelBuilder.Entity<Customer>().ToTable("CUSTOMERS");
        modelBuilder.Entity<Agent>().ToTable("AGENTS");
        modelBuilder.Entity<Account>().ToTable("ACCOUNTS");
        modelBuilder.Entity<AccountBlock>().ToTable("ACCOUNT_BLOCKS");
        modelBuilder.Entity<Wallet>().ToTable("WALLETS");
        modelBuilder.Entity<LedgerEntry>().ToTable("LEDGER_ENTRIES");
        modelBuilder.Entity<FundsHold>().ToTable("FUNDS_HOLDS");
        modelBuilder.Entity<TopUp>().ToTable("TOP_UPS");
        modelBuilder.Entity<Biller>().ToTable("BILLERS", table => table.UseSqlOutputClause(false));
        modelBuilder.Entity<BillerService>().ToTable("BILLER_SERVICES");
        modelBuilder.Entity<RequiredField>().ToTable("REQUIRED_FIELDS");
        modelBuilder.Entity<BillInquiry>().ToTable("BILL_INQUIRIES");
        modelBuilder.Entity<BatchFile>().ToTable("BATCH_FILES");
        modelBuilder.Entity<Payment>().ToTable("PAYMENTS");
        modelBuilder.Entity<AgentCommission>().ToTable("AGENT_COMMISSIONS");
        modelBuilder.Entity<IdempotencyKey>().ToTable("IDEMPOTENCY_KEYS");
        modelBuilder.Entity<PaymentHistoryEvent>().ToTable("PAYMENT_HISTORY_EVENTS");
        modelBuilder.Entity<RetryAttempt>().ToTable("RETRY_ATTEMPTS");
        modelBuilder.Entity<Callback>().ToTable("CALLBACKS");
        modelBuilder.Entity<RefundRequest>().ToTable("REFUND_REQUESTS");
        modelBuilder.Entity<FeeRule>().ToTable("FEE_RULES");
        modelBuilder.Entity<Promotion>().ToTable("PROMOTIONS");
        modelBuilder.Entity<LimitRule>().ToTable("LIMIT_RULES");
        modelBuilder.Entity<Notification>().ToTable("NOTIFICATIONS");
        modelBuilder.Entity<AuditLogEntry>().ToTable("AUDIT_LOG_ENTRIES");
        modelBuilder.Entity<SettlementFile>().ToTable("SETTLEMENT_FILES");
        modelBuilder.Entity<SettlementRow>().ToTable("SETTLEMENT_ROWS");
        modelBuilder.Entity<ReconciliationReport>().ToTable("RECONCILIATION_REPORTS");
        modelBuilder.Entity<ReconciliationDifference>().ToTable("RECONCILIATION_DIFFERENCES");
        modelBuilder.Entity<ReconciliationJobRun>().ToTable("RECONCILIATION_JOB_RUNS");

        // Primary keys
        modelBuilder.Entity<Customer>().HasKey(x => x.UserId);
        modelBuilder.Entity<Customer>()
            .Property(x => x.MobileNumber)
            .HasMaxLength(32);
        modelBuilder.Entity<Customer>()
            .Property(x => x.EmailAddress)
            .HasMaxLength(320);
        modelBuilder.Entity<Customer>()
            .HasIndex(x => x.MobileNumber)
            .IsUnique()
            .HasFilter("[MobileNumber] IS NOT NULL");
        modelBuilder.Entity<Customer>()
            .HasIndex(x => x.EmailAddress)
            .IsUnique()
            .HasFilter("[EmailAddress] IS NOT NULL");
        modelBuilder.Entity<Customer>()
            .HasIndex(x => x.RegistrationOperationId)
            .IsUnique()
            .HasFilter("[RegistrationOperationId] IS NOT NULL");
        modelBuilder.Entity<Agent>().HasKey(x => x.UserId);
        modelBuilder.Entity<IdempotencyKey>().HasKey(x => x.Key);

        // Shared primary key relationships
        modelBuilder.Entity<Customer>()
            .HasOne<User>()
            .WithOne()
            .HasForeignKey<Customer>(x => x.UserId);

        modelBuilder.Entity<Agent>()
            .HasOne<User>()
            .WithOne()
            .HasForeignKey<Agent>(x => x.UserId);

        // Account relationships
        modelBuilder.Entity<Account>()
            .HasIndex(x => x.CustomerId)
            .IsUnique();

        modelBuilder.Entity<Account>()
            .HasOne<Customer>()
            .WithOne()
            .HasForeignKey<Account>(x => x.CustomerId);

        modelBuilder.Entity<AccountBlock>()
            .HasOne<Account>()
            .WithMany()
            .HasForeignKey(x => x.AccountId);

        // Wallet relationships
        modelBuilder.Entity<Wallet>()
            .HasIndex(x => x.OwnerUserId)
            .IsUnique();

        modelBuilder.Entity<Wallet>()
            .Property(x => x.RowVersion)
            .IsRowVersion();

        modelBuilder.Entity<Wallet>()
            .HasOne<User>()
            .WithOne()
            .HasForeignKey<Wallet>(x => x.OwnerUserId);

        // Ledger and funds holds
        modelBuilder.Entity<LedgerEntry>()
            .HasOne<Wallet>()
            .WithMany()
            .HasForeignKey(x => x.WalletId)
            .IsRequired(false);

        modelBuilder.Entity<FundsHold>()
            .HasOne<Wallet>()
            .WithMany()
            .HasForeignKey(x => x.WalletId);

        modelBuilder.Entity<FundsHold>()
            .HasIndex(x => x.PaymentId)
            .IsUnique();

        modelBuilder.Entity<FundsHold>()
            .HasOne<Payment>()
            .WithOne()
            .HasForeignKey<FundsHold>(x => x.PaymentId);

        modelBuilder.Entity<LedgerEntry>()
            .HasOne<FundsHold>()
            .WithMany()
            .HasForeignKey(x => x.HoldId)
            .IsRequired(false);

        // Top-ups
        modelBuilder.Entity<TopUp>()
            .HasOne<Wallet>()
            .WithMany()
            .HasForeignKey(x => x.WalletId);

        modelBuilder.Entity<TopUp>()
            .HasIndex(x => x.LedgerEntryId)
            .IsUnique();

        modelBuilder.Entity<TopUp>()
            .HasOne<LedgerEntry>()
            .WithOne()
            .HasForeignKey<TopUp>(x => x.LedgerEntryId);

        modelBuilder.Entity<TopUp>()
            .HasOne<Agent>()
            .WithMany()
            .HasForeignKey(x => x.AgentId)
            .IsRequired(false);

        // Biller catalog
        modelBuilder.Entity<Biller>()
            .HasIndex(x => x.Code)
            .IsUnique();

        modelBuilder.Entity<BillerService>()
            .HasOne<Biller>()
            .WithMany()
            .HasForeignKey(x => x.BillerId);

        modelBuilder.Entity<RequiredField>()
            .HasOne<BillerService>()
            .WithMany()
            .HasForeignKey(x => x.ServiceId);

        modelBuilder.Entity<FeeRule>()
            .HasOne<BillerService>()
            .WithMany()
            .HasForeignKey(x => x.ServiceId);

        modelBuilder.Entity<Promotion>()
            .HasOne<Biller>()
            .WithMany()
            .HasForeignKey(x => x.BillerId);

        modelBuilder.Entity<BatchFile>()
            .HasOne<Biller>()
            .WithMany()
            .HasForeignKey(x => x.BillerId);

        // Bill inquiries
        modelBuilder.Entity<BillInquiry>()
            .HasOne<BillerService>()
            .WithMany()
            .HasForeignKey(x => x.ServiceId);

        modelBuilder.Entity<BillInquiry>()
            .HasOne<Customer>()
            .WithMany()
            .HasForeignKey(x => x.CustomerId);
        modelBuilder.Entity<BillInquiry>()
            .Property(x => x.ProviderReference)
            .HasMaxLength(128);

        // Payments
        modelBuilder.Entity<Payment>()
            .HasIndex(x => x.Reference)
            .IsUnique();

        modelBuilder.Entity<Payment>()
            .Property(x => x.ProviderReference)
            .HasMaxLength(128);

        modelBuilder.Entity<Payment>()
            .HasOne<Customer>()
            .WithMany()
            .HasForeignKey(x => x.CustomerId);

        modelBuilder.Entity<Payment>()
            .HasOne<Agent>()
            .WithMany()
            .HasForeignKey(x => x.AgentId)
            .IsRequired(false);

        modelBuilder.Entity<Payment>()
            .HasOne<BillerService>()
            .WithMany()
            .HasForeignKey(x => x.ServiceId);

        modelBuilder.Entity<Payment>()
            .HasOne<BillInquiry>()
            .WithMany()
            .HasForeignKey(x => x.InquiryId)
            .IsRequired(false);

        modelBuilder.Entity<Payment>()
            .HasOne<BatchFile>()
            .WithMany()
            .HasForeignKey(x => x.BatchFileId)
            .IsRequired(false);

        modelBuilder.Entity<AgentCommission>()
            .HasKey(x => x.PaymentId);

        modelBuilder.Entity<AgentCommission>()
            .HasIndex(x => x.LedgerEntryId)
            .IsUnique()
            .HasFilter("[LedgerEntryId] IS NOT NULL");

        modelBuilder.Entity<AgentCommission>()
            .HasOne<Payment>()
            .WithOne()
            .HasForeignKey<AgentCommission>(x => x.PaymentId);

        modelBuilder.Entity<AgentCommission>()
            .HasOne<Agent>()
            .WithMany()
            .HasForeignKey(x => x.AgentId);

        modelBuilder.Entity<AgentCommission>()
            .HasOne<LedgerEntry>()
            .WithOne()
            .HasForeignKey<AgentCommission>(x => x.LedgerEntryId)
            .IsRequired(false);

        modelBuilder.Entity<FeeRule>()
            .HasIndex(x => x.ServiceId)
            .IsUnique();

        // Idempotency
        modelBuilder.Entity<IdempotencyKey>()
            .HasIndex(x => x.PaymentId)
            .IsUnique();

        modelBuilder.Entity<IdempotencyKey>()
            .HasOne<Customer>()
            .WithMany()
            .HasForeignKey(x => x.CustomerId);

        modelBuilder.Entity<IdempotencyKey>()
            .HasOne<Payment>()
            .WithOne()
            .HasForeignKey<IdempotencyKey>(x => x.PaymentId);

        // Payment history and retries
        modelBuilder.HasSequence<long>("PaymentHistorySequence")
            .StartsAt(1L)
            .IncrementsBy(1);

        modelBuilder.Entity<PaymentHistoryEvent>()
            .HasOne<Payment>()
            .WithMany()
            .HasForeignKey(x => x.PaymentId);

        modelBuilder.Entity<PaymentHistoryEvent>()
            .Property(x => x.SequenceNumber)
            .ValueGeneratedOnAdd()
            .HasDefaultValueSql("NEXT VALUE FOR [PaymentHistorySequence]")
            .Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Ignore);

        modelBuilder.Entity<PaymentHistoryEvent>()
            .HasIndex(x => new { x.PaymentId, x.SequenceNumber });

        modelBuilder.Entity<RetryAttempt>()
            .HasOne<Payment>()
            .WithMany()
            .HasForeignKey(x => x.PaymentId);

        // Callbacks
        modelBuilder.Entity<Callback>()
            .HasOne<Payment>()
            .WithMany()
            .HasForeignKey(x => x.PaymentId)
            .IsRequired(false);

        modelBuilder.Entity<Callback>()
            .HasIndex(x => x.ProviderEventId)
            .IsUnique()
            .HasFilter("[ProviderEventId] IS NOT NULL");

        // Refund requests
        modelBuilder.Entity<RefundRequest>()
            .HasOne<Payment>()
            .WithMany()
            .HasForeignKey(x => x.PaymentId);

        modelBuilder.Entity<RefundRequest>()
            .HasIndex(x => x.PaymentId)
            .IsUnique()
            .HasFilter("[Status] IN ('PENDING', 'APPROVED')");

        modelBuilder.Entity<RefundRequest>()
            .HasOne<Customer>()
            .WithMany()
            .HasForeignKey(x => x.RequestedBy);

        modelBuilder.Entity<RefundRequest>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.ApprovedBy)
            .IsRequired(false);
        modelBuilder.Entity<RefundRequest>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.DecidedBy)
            .IsRequired(false);

        // Limits
        modelBuilder.Entity<LimitRule>()
            .HasIndex(x => x.VerificationLevel)
            .IsUnique();

        // Notifications
        modelBuilder.Entity<Notification>()
            .HasOne<Payment>()
            .WithMany()
            .HasForeignKey(x => x.PaymentId);

        modelBuilder.Entity<Notification>()
            .HasOne<Customer>()
            .WithMany()
            .HasForeignKey(x => x.CustomerId);

        modelBuilder.Entity<Notification>()
            .HasOne<PaymentHistoryEvent>()
            .WithMany()
            .HasForeignKey(x => x.PaymentHistoryEventId)
            .IsRequired(false);

        modelBuilder.Entity<Notification>()
            .Property(x => x.ClaimOwner)
            .HasMaxLength(128);

        modelBuilder.Entity<Notification>()
            .HasIndex(x => new { x.PaymentHistoryEventId, x.ChannelCode })
            .IsUnique()
            .HasFilter("[PaymentHistoryEventId] IS NOT NULL");

        modelBuilder.Entity<Notification>()
            .HasIndex(x => new { x.Status, x.NextAttemptAt, x.ClaimedUntil });

        // Audit log
        modelBuilder.Entity<AuditLogEntry>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.ActorUserId);

        // Settlement and reconciliation
        modelBuilder.Entity<SettlementFile>()
            .Property(x => x.ContentHash)
            .HasMaxLength(64);

        modelBuilder.Entity<SettlementFile>()
            .Property(x => x.Currency)
            .HasMaxLength(16)
            .HasDefaultValue("EGP");

        modelBuilder.Entity<SettlementFile>()
            .Property(x => x.RevisionNumber)
            .HasDefaultValue(1);

        modelBuilder.Entity<SettlementFile>()
            .HasOne<Biller>()
            .WithMany()
            .HasForeignKey(x => x.BillerId);

        modelBuilder.Entity<SettlementFile>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.ImportedByUserId)
            .IsRequired(false);

        modelBuilder.Entity<SettlementFile>()
            .HasIndex(x => new { x.BillerId, x.FileDate, x.ContentHash })
            .IsUnique()
            .HasFilter("[ContentHash] IS NOT NULL");

        modelBuilder.Entity<SettlementRow>()
            .Property(x => x.ProviderReference)
            .HasMaxLength(128);

        modelBuilder.Entity<SettlementRow>()
            .Property(x => x.Currency)
            .HasMaxLength(16)
            .HasDefaultValue("EGP");

        modelBuilder.Entity<SettlementRow>()
            .HasOne<SettlementFile>()
            .WithMany()
            .HasForeignKey(x => x.SettlementFileId);

        modelBuilder.Entity<ReconciliationReport>()
            .HasOne<SettlementFile>()
            .WithMany()
            .HasForeignKey(x => x.SettlementFileId);

        modelBuilder.Entity<ReconciliationDifference>()
            .Property(x => x.ResolutionDecision)
            .HasMaxLength(64);

        modelBuilder.Entity<ReconciliationDifference>()
            .Property(x => x.ResolutionReason)
            .HasMaxLength(1000);

        modelBuilder.Entity<ReconciliationDifference>()
            .Property(x => x.RowVersion)
            .IsRowVersion();

        modelBuilder.Entity<ReconciliationDifference>()
            .HasOne<ReconciliationReport>()
            .WithMany()
            .HasForeignKey(x => x.ReportId);

        modelBuilder.Entity<ReconciliationDifference>()
            .HasOne<Payment>()
            .WithMany()
            .HasForeignKey(x => x.PaymentId)
            .IsRequired(false);

        modelBuilder.Entity<ReconciliationDifference>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.ResolvedByUserId)
            .IsRequired(false);

        modelBuilder.Entity<ReconciliationJobRun>()
            .Property(x => x.Status)
            .HasMaxLength(32);

        modelBuilder.Entity<ReconciliationJobRun>()
            .Property(x => x.ClaimOwner)
            .HasMaxLength(128);

        modelBuilder.Entity<ReconciliationJobRun>()
            .Property(x => x.LastError)
            .HasMaxLength(1000);

        modelBuilder.Entity<ReconciliationJobRun>()
            .HasOne<Biller>()
            .WithMany()
            .HasForeignKey(x => x.BillerId);

        modelBuilder.Entity<ReconciliationJobRun>()
            .HasOne<SettlementFile>()
            .WithMany()
            .HasForeignKey(x => x.SettlementFileId)
            .IsRequired(false);

        modelBuilder.Entity<ReconciliationJobRun>()
            .HasOne<ReconciliationReport>()
            .WithMany()
            .HasForeignKey(x => x.ReportId)
            .IsRequired(false);

        modelBuilder.Entity<ReconciliationJobRun>()
            .HasIndex(x => new { x.BillerId, x.ReportDate })
            .IsUnique();

        modelBuilder.Entity<ReconciliationJobRun>()
            .HasIndex(x => new { x.Status, x.NextAttemptAt, x.ClaimedUntil });

        // Decimal precision for all monetary/decimal values
        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entity.GetProperties())
            {
                var propertyType =
                    Nullable.GetUnderlyingType(property.ClrType) ??
                    property.ClrType;

                if (propertyType == typeof(decimal))
                {
                    property.SetPrecision(18);
                    property.SetScale(2);
                }
            }
        }

        // Avoid multiple cascade path problems in SQL Server
        foreach (var foreignKey in modelBuilder.Model.GetEntityTypes()
                     .SelectMany(x => x.GetForeignKeys()))
        {
            foreignKey.DeleteBehavior = DeleteBehavior.NoAction;
        }
    }
}
