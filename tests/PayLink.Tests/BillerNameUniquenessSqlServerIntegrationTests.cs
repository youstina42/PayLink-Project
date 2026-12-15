using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using PayLink.Api.Data;
using PayLink.Api.Modules.BillerCatalog.Application.DTOs;
using PayLink.Api.Modules.BillerCatalog.Application.Exceptions;
using PayLink.Api.Modules.BillerCatalog.Application.Services;
using PayLink.Api.Modules.BillerCatalog.Application.Validators;
using PayLink.Api.Modules.BillerCatalog.Infrastructure.Persistence;

namespace PayLink.Tests;

public sealed class BillerNameUniquenessSqlServerIntegrationTests
{
    [SqlServerIntegrationFact]
    public async Task Concurrent_create_requests_translate_a_real_trigger_error_after_both_prechecks_pass()
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync();
        var adminId = await SeedAdminUserAsync(database.Context);
        var connectionString = database.Context.Database.GetConnectionString()!;
        var saveChangesBarrier = new SaveChangesBarrierInterceptor(participantCount: 2);
        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseSqlServer(connectionString)
            .AddInterceptors(saveChangesBarrier)
            .Options;

        await using var firstContext = new PayLinkDbContext(options);
        await using var secondContext = new PayLinkDbContext(options);
        var adminActor = new TestAccountsAndWalletActorContext();
        adminActor.Authenticate(adminId, "Admin");
        var firstService = new BillerCatalogService(
            new BillerCatalogRepository(firstContext),
            new CustomerInputValidator(),
            adminActor);
        var secondService = new BillerCatalogService(
            new BillerCatalogRepository(secondContext),
            new CustomerInputValidator(),
            adminActor);

        async Task<BillerCatalogException?> TryCreateAsync(
            BillerCatalogService service,
            string code,
            string name)
        {
            try
            {
                await service.CreateBillerAsync(NewCreateRequest(code, name));
                return null;
            }
            catch (BillerCatalogException exception)
            {
                return exception;
            }
        }

        var outcomes = await Task.WhenAll(
            TryCreateAsync(firstService, "RACE-A", "ElectroCo"),
            TryCreateAsync(secondService, "RACE-B", " electroCO "));

        Assert.Single(outcomes, exception => exception is null);
        Assert.Single(outcomes, exception => exception?.Kind == BillerCatalogErrorKind.Conflict);

        await using var verificationContext = database.CreateContext();
        var persistedBillers = await verificationContext.Billers
            .AsNoTracking()
            .ToListAsync();
        var persistedBiller = Assert.Single(persistedBillers);
        Assert.Contains(persistedBiller.Name.Trim(' '), new[] { "ElectroCo", "electroCO" });
    }

    [SqlServerIntegrationFact]
    public async Task Concurrent_create_requests_translate_duplicate_biller_code_to_conflict()
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync();
        var adminId = await SeedAdminUserAsync(database.Context);
        var connectionString = database.Context.Database.GetConnectionString()!;
        var saveChangesBarrier = new SaveChangesBarrierInterceptor(participantCount: 2);
        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseSqlServer(connectionString)
            .AddInterceptors(saveChangesBarrier)
            .Options;

        await using var firstContext = new PayLinkDbContext(options);
        await using var secondContext = new PayLinkDbContext(options);
        var adminActor = new TestAccountsAndWalletActorContext();
        adminActor.Authenticate(adminId, "Admin");
        var firstService = new BillerCatalogService(
            new BillerCatalogRepository(firstContext),
            new CustomerInputValidator(),
            adminActor);
        var secondService = new BillerCatalogService(
            new BillerCatalogRepository(secondContext),
            new CustomerInputValidator(),
            adminActor);

        async Task<BillerCatalogException?> TryCreateAsync(
            BillerCatalogService service,
            string code,
            string name)
        {
            try
            {
                await service.CreateBillerAsync(NewCreateRequest(code, name));
                return null;
            }
            catch (BillerCatalogException exception)
            {
                return exception;
            }
        }

        var outcomes = await Task.WhenAll(
            TryCreateAsync(firstService, "DUPLICATE-CODE", "First Biller"),
            TryCreateAsync(secondService, " duplicate-code ", "Second Biller"));

        Assert.Single(outcomes, exception => exception is null);
        var conflict = Assert.Single(outcomes, exception => exception is not null);
        Assert.Equal(BillerCatalogErrorKind.Conflict, conflict!.Kind);
        Assert.Equal("Biller code already exists.", conflict.Message);

        await using var verificationContext = database.CreateContext();
        var persisted = Assert.Single(await verificationContext.Billers.AsNoTracking().ToListAsync());
        Assert.Equal("DUPLICATE-CODE", persisted.Code);
        Assert.Single(await verificationContext.AuditLogEntries.AsNoTracking().ToListAsync());
    }

    [SqlServerIntegrationFact]
    public async Task Create_biller_rolls_back_when_initial_service_persistence_fails_relationally()
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync();
        var adminId = await SeedAdminUserAsync(database.Context);

        await database.Context.Database.ExecuteSqlRawAsync("""
            ALTER TABLE dbo.BILLER_SERVICES
            ADD CONSTRAINT CK_Test_RejectInitialBillerService CHECK (1 = 0);
            """);

        var adminActor = new TestAccountsAndWalletActorContext();
        adminActor.Authenticate(adminId, "Admin");
        var service = new BillerCatalogService(
            new BillerCatalogRepository(database.Context),
            new CustomerInputValidator(),
            adminActor);

        var updateException = await Assert.ThrowsAsync<DbUpdateException>(() =>
            service.CreateBillerAsync(NewCreateRequest("ATOMIC-FAILURE", "Atomic failure biller")));
        var sqlException = FindSqlException(updateException);
        Assert.NotNull(sqlException);
        Assert.Equal(547, sqlException.Number);

        await using var verificationContext = database.CreateContext();
        Assert.Empty(await verificationContext.Billers.AsNoTracking().ToListAsync());
        Assert.Empty(await verificationContext.BillerServices.AsNoTracking().ToListAsync());
        Assert.Empty(await verificationContext.AuditLogEntries.AsNoTracking().ToListAsync());
    }

    [SqlServerIntegrationFact]
    public async Task Repository_translates_only_the_biller_name_trigger_error()
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync();
        var existing = NewBiller("ElectroCo");
        database.Context.Billers.Add(existing);
        await database.Context.SaveChangesAsync();

        var repository = new BillerCatalogRepository(database.Context);
        repository.Add(NewBiller(" electroCO "));
        var catalogException = await Assert.ThrowsAsync<BillerNameConflictException>(
            () => repository.SaveChangesAsync());
        var triggerException = FindSqlException(catalogException);

        Assert.NotNull(triggerException);
        Assert.Equal(51000, triggerException.Number);
        Assert.EndsWith(
            "TR_BILLERS_Name_Unique",
            triggerException.Procedure,
            StringComparison.OrdinalIgnoreCase);
        Assert.IsType<DbUpdateException>(catalogException.InnerException);

        var lockFailureException = await Record.ExceptionAsync(() =>
            database.Context.Database.ExecuteSqlRawAsync(
                "THROW 51010, 'Could not acquire the biller-name uniqueness lock.', 1;"));
        var lockFailure = FindSqlException(lockFailureException);
        Assert.NotNull(lockFailure);
        await AssertRepositoryDoesNotTranslateAsync(database, lockFailure);

        var unrelatedTriggerNumberException = await Record.ExceptionAsync(() =>
            database.Context.Database.ExecuteSqlRawAsync(
                "THROW 51000, 'Unrelated error using the trigger error number.', 1;"));
        var unrelatedTriggerNumber = FindSqlException(unrelatedTriggerNumberException);
        Assert.NotNull(unrelatedTriggerNumber);
        await AssertRepositoryDoesNotTranslateAsync(database, unrelatedTriggerNumber);

        var unrelatedSqlException = await Record.ExceptionAsync(() =>
            database.Context.Database.ExecuteSqlRawAsync(
                "THROW 51011, 'Unrelated database failure.', 1;"));
        var unrelated = FindSqlException(unrelatedSqlException);
        Assert.NotNull(unrelated);
        await AssertRepositoryDoesNotTranslateAsync(database, unrelated);
    }

    private static async Task AssertRepositoryDoesNotTranslateAsync(
        IsolatedSqlServerDatabase database,
        SqlException sqlException)
    {
        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseSqlServer(database.Context.Database.GetConnectionString())
            .AddInterceptors(new SaveChangesExceptionInterceptor(sqlException))
            .Options;
        await using var context = new PayLinkDbContext(options);
        var repository = new BillerCatalogRepository(context);
        repository.Add(NewBiller($"UNRELATED-{Guid.NewGuid():N}"));

        await Assert.ThrowsAsync<DbUpdateException>(() => repository.SaveChangesAsync());
    }

    [SqlServerIntegrationFact]
    public async Task Trigger_checks_the_complete_sets_of_multirow_inserts_and_updates()
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync();

        database.Context.Billers.AddRange(NewBiller("Cafe"), NewBiller("Café"));
        await database.Context.SaveChangesAsync();

        var insertException = await Record.ExceptionAsync(() => database.Context.Database
            .ExecuteSqlInterpolatedAsync($"""
                INSERT INTO dbo.BILLERS (Id, Code, Name, ServiceType, Protocol, Status, AdapterKey)
                VALUES
                    ({Guid.NewGuid()}, {"MULTI-A"}, {"Same Name"}, {"Utility"}, {"REST"}, {"Active"}, {"test"}),
                    ({Guid.NewGuid()}, {"MULTI-B"}, {" samE nAME "}, {"Utility"}, {"REST"}, {"Active"}, {"test"});
                """));
        Assert.Equal(51000, FindSqlException(insertException)?.Number);
        Assert.Equal(2, await database.Context.Billers.CountAsync());

        var first = NewBiller("First");
        var second = NewBiller("Second");
        database.Context.Billers.AddRange(first, second);
        await database.Context.SaveChangesAsync();

        var updateException = await Record.ExceptionAsync(() => database.Context.Database
            .ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.BILLERS
                SET Name = {"Shared"}
                WHERE Id IN ({first.Id}, {second.Id});
                """));
        Assert.Equal(51000, FindSqlException(updateException)?.Number);

        var persistedNames = await database.Context.Billers
            .AsNoTracking()
            .Where(biller => biller.Id == first.Id || biller.Id == second.Id)
            .OrderBy(biller => biller.Code)
            .Select(biller => biller.Name)
            .ToArrayAsync();
        Assert.Equal(["First", "Second"], persistedNames.OrderBy(name => name).ToArray());
    }

    [SqlServerIntegrationFact]
    public async Task Trigger_serializes_concurrent_duplicate_inserts()
    {
        await using var database = await IsolatedSqlServerDatabase.CreateAsync();

        async Task<Exception?> InsertAsync(string code, string name)
        {
            await using var context = database.CreateContext();
            return await Record.ExceptionAsync(() => context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO dbo.BILLERS (Id, Code, Name, ServiceType, Protocol, Status, AdapterKey)
                VALUES ({Guid.NewGuid()}, {code}, {name}, {"Utility"}, {"REST"}, {"Active"}, {"test"});
                """));
        }

        var outcomes = await Task.WhenAll(
            InsertAsync("RACE-A", "Concurrent Name"),
            InsertAsync("RACE-B", " concurrent name "));

        Assert.Single(outcomes, exception => exception is null);
        Assert.Single(outcomes, exception => FindSqlException(exception)?.Number == 51000);
        Assert.Equal(1, await database.Context.Billers.CountAsync());
    }

    private static async Task<Guid> SeedAdminUserAsync(PayLinkDbContext dbContext)
    {
        var adminId = Guid.NewGuid();
        dbContext.Users.Add(new User
        {
            Id = adminId,
            Name = "SQL Biller Catalog Admin",
            Role = "Admin",
            PasswordHash = "sql-test-only",
            CreatedAt = DateTime.UtcNow
        });
        await dbContext.SaveChangesAsync();
        return adminId;
    }

    private static Biller NewBiller(string name) => new()
    {
        Id = Guid.NewGuid(),
        Code = $"TEST-{Guid.NewGuid():N}",
        Name = name,
        ServiceType = "Utility",
        Protocol = "REST",
        Status = "Active",
        AdapterKey = "test"
    };

    private static CreateBillerRequest NewCreateRequest(string code, string name) => new()
    {
        Code = code,
        Name = name,
        ServiceType = "Utility",
        Protocol = "REST",
        Status = "Active",
        AdapterKey = "test",
        Services = [new CreateBillerServiceRequest
        {
            Name = "Electricity",
            MinAmount = 1m,
            MaxAmount = 10m
        }]
    };

    private static SqlException? FindSqlException(Exception? exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sqlException)
            {
                return sqlException;
            }
        }

        return null;
    }

    private sealed class SaveChangesExceptionInterceptor(SqlException sqlException) : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromException<InterceptionResult<int>>(
                new DbUpdateException("Simulated persistence failure.", sqlException));
    }

    private sealed class SaveChangesBarrierInterceptor(int participantCount) : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource<bool> _allParticipantsArrived = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrivedCount;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _arrivedCount) == participantCount)
            {
                _allParticipantsArrived.TrySetResult(true);
            }

            await _allParticipantsArrived.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            return result;
        }
    }
}
