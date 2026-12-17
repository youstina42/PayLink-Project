using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;

// Safe, idempotent local demonstration setup utility for PayLink.
// Provisions Demo Admin, Support, Agent (+ wallet), ElectroCo, AquaCo, TopUpNet,
// their services, required fields, and initial fee rules WITHOUT overwriting existing records.
// Customers register through the frontend registration form (/register).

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

if (!await db.Database.CanConnectAsync())
{
    Console.Error.WriteLine("ERROR: Unable to connect to SQL Server using the configured connection string.");
    return 1;
}

var pendingMigrations = (await db.Database.GetPendingMigrationsAsync()).ToList();
if (pendingMigrations.Count > 0)
{
    Console.Error.WriteLine(
        $"ERROR: Database has {pendingMigrations.Count} pending migration(s). Apply EF Core migrations first.");
    return 1;
}

var passwordHasher = new PasswordHasher<User>();
var now = DateTime.UtcNow;

var adminId = Guid.Parse("11111111-1111-4111-8111-111111111111");
var supportId = Guid.Parse("22222222-2222-4222-8222-222222222222");
var agentId = Guid.Parse("33333333-3333-4333-8333-333333333333");

Console.WriteLine("PayLink Local Demo Setup (idempotent — existing records will NOT be overwritten)");
Console.WriteLine("-------------------------------------------------------------------------------");

// 1. Staff & Agent Users
var adminUserId = await EnsureUserAsync(
    db,
    passwordHasher,
    adminId,
    "Demo Admin",
    "Admin",
    "PAYLINK_DEMO_ADMIN_PASSWORD",
    now);

var supportUserId = await EnsureUserAsync(
    db,
    passwordHasher,
    supportId,
    "Demo Support",
    "Support",
    "PAYLINK_DEMO_SUPPORT_PASSWORD",
    now);

var agentUserId = await EnsureUserAsync(
    db,
    passwordHasher,
    agentId,
    "Demo Agent",
    "Agent",
    "PAYLINK_DEMO_AGENT_PASSWORD",
    now);

// 2. Agent Profile & Wallet
var agentRow = await db.Agents.SingleOrDefaultAsync(x => x.UserId == agentUserId);
if (agentRow is null)
{
    db.Agents.Add(new Agent
    {
        UserId = agentUserId,
        ShopName = "PayLink Demo Shop"
    });
    await db.SaveChangesAsync();
    Console.WriteLine($"[CREATED] Agent profile for {agentUserId}");
}
else
{
    Console.WriteLine($"[EXISTS]  Agent profile for {agentUserId}");
}

var agentWallet = await db.Wallets.SingleOrDefaultAsync(x => x.OwnerUserId == agentUserId);
if (agentWallet is null)
{
    db.Wallets.Add(new Wallet
    {
        Id = Guid.NewGuid(),
        OwnerUserId = agentUserId,
        OwnerType = "AGENT",
        Currency = "EGP"
    });
    await db.SaveChangesAsync();
    Console.WriteLine($"[CREATED] Agent wallet (EGP) for {agentUserId}");
}
else
{
    Console.WriteLine($"[EXISTS]  Agent wallet {agentWallet.Id}");
}

// 3. Default Payment Limits (if missing)
await EnsureLimitRuleAsync(db, "Basic", 5m, 10000m, 5000m);
await EnsureLimitRuleAsync(db, "Verified", 5m, 10000m, 30000m);

// 4. Demo Billers, Services, Required Fields & Initial Fee Rules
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

Console.WriteLine();
Console.WriteLine("Demo Login User IDs (sign in via User ID + your supplied password):");
Console.WriteLine($"  Admin:   {adminUserId}");
Console.WriteLine($"  Support: {supportUserId}");
Console.WriteLine($"  Agent:   {agentUserId}");
Console.WriteLine("  Customers: register via the frontend at http://localhost:5173/register");

return 0;

static async Task<Guid> EnsureUserAsync(
    PayLinkDbContext db,
    PasswordHasher<User> hasher,
    Guid defaultId,
    string name,
    string role,
    string passwordEnvVar,
    DateTime now)
{
    var existing = await db.Users.SingleOrDefaultAsync(u => u.Id == defaultId) ??
                   await db.Users.FirstOrDefaultAsync(u => u.Role == role && u.Name == name);
    if (existing is not null)
    {
        Console.WriteLine($"[EXISTS]  {role} user '{existing.Name}' ({existing.Id})");
        return existing.Id;
    }

    var password = ResolvePassword(role, passwordEnvVar);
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

static string ResolvePassword(string role, string envVar)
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
        s => s.BillerId == biller.Id && s.Name == serviceName);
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
