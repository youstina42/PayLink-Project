using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;

// Safe, idempotent local demonstration setup utility for PayLink.
// Provisions Demo Admin, Support, Agent (+ wallet), ElectroCo, AquaCo, TopUpNet,
// their services, required fields, initial fee rules, and default payment limits
// WITHOUT overwriting existing records or resetting existing passwords (unless
// --reset-demo-passwords is explicitly passed in a Development environment).
// Customers register through the frontend registration form (/register).

var isAutoMode = args.Any(a => string.Equals(a, "--auto", StringComparison.OrdinalIgnoreCase));
var isResetPasswordsMode = args.Any(a =>
    string.Equals(a, "--reset-demo-passwords", StringComparison.OrdinalIgnoreCase));
var applyMigrations = isAutoMode || args.Any(a =>
    string.Equals(a, "--migrate", StringComparison.OrdinalIgnoreCase));

if (isAutoMode && isResetPasswordsMode)
{
    Console.Error.WriteLine(
        "ERROR: --reset-demo-passwords cannot be combined with --auto. Password resets must be run manually.");
    return 1;
}

var environmentName =
    Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ??
    Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ??
    string.Empty;

if (isAutoMode)
{
    if (!string.Equals(environmentName, "Development", StringComparison.OrdinalIgnoreCase))
    {
        var label = string.IsNullOrWhiteSpace(environmentName) ? "(unset)" : environmentName;
        Console.WriteLine(
            $"Automatic demo initialization is restricted to Development (current ASPNETCORE_ENVIRONMENT: '{label}'). Skipping.");
        return 0;
    }
}
else if (string.Equals(environmentName, "Production", StringComparison.OrdinalIgnoreCase))
{
    Console.Error.WriteLine(
        "ERROR: PayLink.DemoSetup is restricted to local Development and cannot run when ASPNETCORE_ENVIRONMENT=Production.");
    return 1;
}

var connectionString =
    Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection") ??
    Environment.GetEnvironmentVariable("PAYLINK_DB_CONNECTION");

if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine(
        "ERROR: Set ConnectionStrings__DefaultConnection (or PAYLINK_DB_CONNECTION) before running PayLink.DemoSetup.");
    return 1;
}

var options = new DbContextOptionsBuilder<PayLinkDbContext>()
    .UseSqlServer(connectionString)
    .Options;

await using var db = new PayLinkDbContext(options);

if (!await WaitForDatabaseAsync(connectionString, maxWaitSeconds: isAutoMode ? 60 : 10))
{
    Console.Error.WriteLine("ERROR: Unable to connect to SQL Server using the configured connection string.");
    return 1;
}

if (applyMigrations)
{
    Console.WriteLine("Ensuring EF Core migrations are applied...");
    await db.Database.MigrateAsync();
}
else
{
    var pendingMigrations = (await db.Database.GetPendingMigrationsAsync()).ToList();
    if (pendingMigrations.Count > 0)
    {
        Console.Error.WriteLine(
            $"ERROR: Database has {pendingMigrations.Count} pending migration(s). Apply EF Core migrations first or pass --migrate.");
        return 1;
    }
}

var passwordHasher = new PasswordHasher<User>();
var now = DateTime.UtcNow;

var adminId = Guid.Parse("11111111-1111-4111-8111-111111111111");
var supportId = Guid.Parse("22222222-2222-4222-8222-222222222222");
var agentId = Guid.Parse("33333333-3333-4333-8333-333333333333");

Console.WriteLine(isResetPasswordsMode
    ? "PayLink Local Demo Setup (development-only explicit demo password reset)"
    : "PayLink Local Demo Setup (idempotent — existing records and passwords will NOT be overwritten)");
Console.WriteLine("----------------------------------------------------------------------------------------");

// 1. Default Payment Limits (non-secret, idempotent)
await EnsureLimitRuleAsync(db, "Basic", 5m, 10000m, 5000m);
await EnsureLimitRuleAsync(db, "Verified", 5m, 10000m, 30000m);

// 2. Demo Billers, Services, Required Fields & Initial Fee Rules (non-secret, idempotent)
await EnsureBillerBundleAsync(
    db,
    code: "ELECTROCO",
    name: "ElectroCo",
    serviceType: "Electricity",
    protocol: "REST",
    adapterKey: "electroco",
    serviceName: "Electricity Bill Payment",
    minAmount: 5m,
    maxAmount: 10000m,
    fieldLabel: "meterNumber",
    fieldType: "Text",
    validationRule: "Required min length 3 max length 40",
    feeType: "Fixed",
    feeValue: 2.50m,
    minFee: 0m);

await EnsureBillerBundleAsync(
    db,
    code: "AQUACO",
    name: "AquaCo",
    serviceType: "Water",
    protocol: "SOAP",
    adapterKey: "aquaco",
    serviceName: "Water Bill Payment",
    minAmount: 5m,
    maxAmount: 10000m,
    fieldLabel: "accountNumber",
    fieldType: "Text",
    validationRule: "Required min length 3 max length 40",
    feeType: "Fixed",
    feeValue: 2.50m,
    minFee: 0m);

await EnsureBillerBundleAsync(
    db,
    code: "TOPUPNET",
    name: "TopUpNet",
    serviceType: "Mobile",
    protocol: "REST",
    adapterKey: "topupnet",
    serviceName: "Mobile Top-Up",
    minAmount: 5m,
    maxAmount: 10000m,
    fieldLabel: "phoneNumber",
    fieldType: "Text",
    validationRule: "Required min length 8 max length 20",
    feeType: "Percentage",
    feeValue: 1.50m,
    minFee: 1.00m);

// 3. Standardized Staff & Agent Demo Accounts
var missingPasswordVars = new List<string>();

var adminUserId = await EnsureUserAsync(
    db,
    passwordHasher,
    adminId,
    "Demo Admin",
    "Admin",
    "PAYLINK_DEMO_ADMIN_PASSWORD",
    now,
    isAutoMode,
    isResetPasswordsMode,
    missingPasswordVars);

var supportUserId = await EnsureUserAsync(
    db,
    passwordHasher,
    supportId,
    "Demo Support",
    "Support",
    "PAYLINK_DEMO_SUPPORT_PASSWORD",
    now,
    isAutoMode,
    isResetPasswordsMode,
    missingPasswordVars);

var agentUserId = await EnsureUserAsync(
    db,
    passwordHasher,
    agentId,
    "Demo Agent",
    "Agent",
    "PAYLINK_DEMO_AGENT_PASSWORD",
    now,
    isAutoMode,
    isResetPasswordsMode,
    missingPasswordVars);

// 4. Agent Profile & Wallet (only when Agent user exists)
if (agentUserId is { } resolvedAgentId)
{
    var agentRow = await db.Agents.SingleOrDefaultAsync(x => x.UserId == resolvedAgentId);
    if (agentRow is null)
    {
        db.Agents.Add(new Agent
        {
            UserId = resolvedAgentId,
            ShopName = "PayLink Demo Shop"
        });
        await db.SaveChangesAsync();
        Console.WriteLine($"[CREATED] Agent profile for {resolvedAgentId}");
    }
    else
    {
        Console.WriteLine($"[EXISTS]  Agent profile for {resolvedAgentId}");
    }

    var agentWallet = await db.Wallets.SingleOrDefaultAsync(x => x.OwnerUserId == resolvedAgentId);
    if (agentWallet is null)
    {
        db.Wallets.Add(new Wallet
        {
            Id = Guid.NewGuid(),
            OwnerUserId = resolvedAgentId,
            OwnerType = "AGENT",
            Currency = "EGP"
        });
        await db.SaveChangesAsync();
        Console.WriteLine($"[CREATED] Agent wallet (EGP) for {resolvedAgentId}");
    }
    else
    {
        Console.WriteLine($"[EXISTS]  Agent wallet {agentWallet.Id}");
    }
}

Console.WriteLine();
if (missingPasswordVars.Count > 0)
{
    Console.WriteLine(
        "NOTICE: One or more demo staff/agent accounts were NOT created because their password environment variables are unset:");
    foreach (var envVar in missingPasswordVars)
    {
        Console.WriteLine($"  - {envVar}");
    }

    Console.WriteLine(
        "Set these variables in your local .env file and re-run 'docker compose up -d --wait' (no default passwords are invented).");
    Console.WriteLine(
        "All non-secret demo data (billers, services, required fields, fee rules, and payment limits) was initialized.");
    Console.WriteLine();
}

Console.WriteLine("Demo Login User IDs (sign in via User ID + your configured password):");
Console.WriteLine($"  Admin:   {(adminUserId?.ToString() ?? "(not provisioned — set PAYLINK_DEMO_ADMIN_PASSWORD)")}");
Console.WriteLine($"  Support: {(supportUserId?.ToString() ?? "(not provisioned — set PAYLINK_DEMO_SUPPORT_PASSWORD)")}");
Console.WriteLine($"  Agent:   {(agentUserId?.ToString() ?? "(not provisioned — set PAYLINK_DEMO_AGENT_PASSWORD)")}");
Console.WriteLine("  Customers: register via the frontend at http://localhost:5173/register");

return 0;

static async Task<bool> WaitForDatabaseAsync(string connectionString, int maxWaitSeconds)
{
    var builder = new SqlConnectionStringBuilder(connectionString)
    {
        InitialCatalog = "master",
        ConnectTimeout = 5
    };
    var masterConnectionString = builder.ConnectionString;
    var deadline = DateTime.UtcNow.AddSeconds(maxWaitSeconds);
    string? lastError = null;

    while (true)
    {
        try
        {
            await using var connection = new SqlConnection(masterConnectionString);
            await connection.OpenAsync();
            return true;
        }
        catch (Exception ex)
        {
            lastError = $"{ex.GetType().Name}: {ex.Message}";
            if (DateTime.UtcNow >= deadline)
            {
                Console.Error.WriteLine($"SQL Server connectivity check timed out ({lastError}).");
                return false;
            }

            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }
}

static async Task<Guid?> EnsureUserAsync(
    PayLinkDbContext db,
    PasswordHasher<User> hasher,
    Guid defaultId,
    string name,
    string role,
    string passwordEnvVar,
    DateTime now,
    bool isAutoMode,
    bool isResetPasswordsMode,
    List<string> missingPasswordVars)
{
    var existing = await db.Users.SingleOrDefaultAsync(u => u.Id == defaultId) ??
                   await db.Users.FirstOrDefaultAsync(u => u.Role == role && u.Name == name);

    if (existing is not null)
    {
        if (isResetPasswordsMode)
        {
            var newPassword = ResolvePassword(role, passwordEnvVar, isAutoMode: false);
            if (newPassword is null)
            {
                missingPasswordVars.Add(passwordEnvVar);
                return existing.Id;
            }

            existing.PasswordHash = hasher.HashPassword(existing, newPassword);
            await db.SaveChangesAsync();
            Console.WriteLine($"[RESET]   Updated password hash for {role} user '{existing.Name}' ({existing.Id})");
            return existing.Id;
        }

        Console.WriteLine($"[EXISTS]  {role} user '{existing.Name}' ({existing.Id}) — password preserved");
        return existing.Id;
    }

    var password = ResolvePassword(role, passwordEnvVar, isAutoMode);
    if (password is null)
    {
        missingPasswordVars.Add(passwordEnvVar);
        Console.WriteLine(
            $"[SKIPPED] {role} user '{name}' ({defaultId}) — set {passwordEnvVar} in .env to provision");
        return null;
    }

    var user = new User
    {
        Id = defaultId,
        Name = name,
        Role = role,
        CreatedAt = now
    };
    user.PasswordHash = hasher.HashPassword(user, password);

    db.Users.Add(user);
    await db.SaveChangesAsync();
    Console.WriteLine($"[CREATED] {role} user '{user.Name}' ({user.Id})");
    return user.Id;
}

static string? ResolvePassword(string role, string envVar, bool isAutoMode)
{
    var fromEnv = Environment.GetEnvironmentVariable(envVar);
    if (!string.IsNullOrWhiteSpace(fromEnv))
    {
        if (fromEnv.Length < 8)
        {
            throw new InvalidOperationException($"{envVar} must be at least 8 characters.");
        }

        return fromEnv;
    }

    if (isAutoMode)
    {
        return null;
    }

    if (Console.IsInputRedirected)
    {
        throw new InvalidOperationException(
            $"Password for {role} is required. Set environment variable {envVar} (min 8 chars).");
    }

    while (true)
    {
        Console.Write($"Enter password for Demo {role} (min 8 chars): ");
        var value = ReadMaskedLine();
        if (value.Length >= 8)
        {
            return value;
        }

        Console.WriteLine("Password must be at least 8 characters. Try again.");
    }
}

static string ReadMaskedLine()
{
    var sb = new StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter)
        {
            Console.WriteLine();
            return sb.ToString();
        }

        if (key.Key == ConsoleKey.Backspace && sb.Length > 0)
        {
            sb.Length--;
            Console.Write("\b \b");
        }
        else if (!char.IsControl(key.KeyChar))
        {
            sb.Append(key.KeyChar);
            Console.Write('*');
        }
    }
}

static async Task EnsureLimitRuleAsync(
    PayLinkDbContext db,
    string level,
    decimal minPayment,
    decimal maxPayment,
    decimal dailyLimit)
{
    var existing = await db.LimitRules.SingleOrDefaultAsync(x => x.VerificationLevel == level);
    if (existing is not null)
    {
        Console.WriteLine($"[EXISTS]  LimitRule '{level}'");
        return;
    }

    db.LimitRules.Add(new LimitRule
    {
        Id = Guid.NewGuid(),
        VerificationLevel = level,
        MinPayment = minPayment,
        MaxPayment = maxPayment,
        DailyLimit = dailyLimit
    });
    await db.SaveChangesAsync();
    Console.WriteLine($"[CREATED] LimitRule '{level}' ({minPayment}-{maxPayment}, daily {dailyLimit})");
}

static async Task EnsureBillerBundleAsync(
    PayLinkDbContext db,
    string code,
    string name,
    string serviceType,
    string protocol,
    string adapterKey,
    string serviceName,
    decimal minAmount,
    decimal maxAmount,
    string fieldLabel,
    string fieldType,
    string validationRule,
    string feeType,
    decimal feeValue,
    decimal minFee)
{
    var biller = await db.Billers.FirstOrDefaultAsync(
        b => b.Code == code || b.Name == name);
    if (biller is null)
    {
        biller = new Biller
        {
            Id = Guid.NewGuid(),
            Code = code,
            Name = name,
            ServiceType = serviceType,
            Protocol = protocol,
            Status = "Active",
            AdapterKey = adapterKey
        };
        db.Billers.Add(biller);
        await db.SaveChangesAsync();
        Console.WriteLine($"[CREATED] Biller '{biller.Name}' ({biller.Code}, {biller.Id})");
    }
    else
    {
        Console.WriteLine($"[EXISTS]  Biller '{biller.Name}' ({biller.Code}, {biller.Id})");
    }

    var service = await db.BillerServices.FirstOrDefaultAsync(
                      s => s.BillerId == biller.Id && s.Name == serviceName) ??
                  await db.BillerServices.FirstOrDefaultAsync(s => s.BillerId == biller.Id);

    if (service is null)
    {
        service = new BillerService
        {
            Id = Guid.NewGuid(),
            BillerId = biller.Id,
            Name = serviceName,
            MinAmount = minAmount,
            MaxAmount = maxAmount,
            Status = "Active"
        };
        db.BillerServices.Add(service);
        await db.SaveChangesAsync();
        Console.WriteLine($"[CREATED]   Service '{service.Name}' ({service.Id})");
    }
    else
    {
        Console.WriteLine($"[EXISTS]    Service '{service.Name}' ({service.Id})");
    }

    var field = await db.RequiredFields.FirstOrDefaultAsync(
        f => f.ServiceId == service.Id && f.Label == fieldLabel);
    if (field is null)
    {
        db.RequiredFields.Add(new RequiredField
        {
            Id = Guid.NewGuid(),
            ServiceId = service.Id,
            Label = fieldLabel,
            Type = fieldType,
            ValidationRule = validationRule
        });
        await db.SaveChangesAsync();
        Console.WriteLine($"[CREATED]   RequiredField '{fieldLabel}'");
    }
    else
    {
        Console.WriteLine($"[EXISTS]    RequiredField '{fieldLabel}'");
    }

    var feeRule = await db.FeeRules.SingleOrDefaultAsync(r => r.ServiceId == service.Id);
    if (feeRule is null)
    {
        db.FeeRules.Add(new FeeRule
        {
            Id = Guid.NewGuid(),
            ServiceId = service.Id,
            Type = feeType,
            Value = feeValue,
            MinFee = minFee,
            Tiers = "[]"
        });
        await db.SaveChangesAsync();
        Console.WriteLine($"[CREATED]   FeeRule {feeType} (Value={feeValue}, MinFee={minFee})");
    }
    else
    {
        Console.WriteLine($"[EXISTS]    FeeRule {feeRule.Type} ({feeRule.Id})");
    }
}
