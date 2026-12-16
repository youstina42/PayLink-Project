using System.Text.Json;
using System.Text.RegularExpressions;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.DTOs;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.AccountsAndWallet.Domain;

namespace PayLink.Api.Modules.AccountsAndWallet.Application.Services;

public sealed class AccountsAndWalletService : IAccountsAndWalletService
{
    private const string CustomerRole = "Customer";
    private const string AgentRole = "Agent";
    private const string SupportedCurrency = "EGP";
    private static readonly string[] PrivilegedRoles = ["Admin", "Support", "SupportEmployee"];
    private static readonly Regex MobileNumberPattern = new(
        @"^\+[1-9][0-9]{7,14}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private readonly IAccountsAndWalletRepository _repository;
    private readonly IAccountsAndWalletActorContext _actorContext;
    private readonly TimeProvider _timeProvider;
    private readonly PasswordHasher<User> _passwordHasher = new();

    public AccountsAndWalletService(
        IAccountsAndWalletRepository repository,
        IAccountsAndWalletActorContext actorContext,
        TimeProvider? timeProvider = null)
    {
        _repository = repository;
        _actorContext = actorContext;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<CustomerRegistrationDto> RegisterCustomerAsync(
        RegisterCustomerRequest request,
        CancellationToken cancellationToken = default)
    {
        var name = RequiredText(request.Name, nameof(request.Name));
        if (string.IsNullOrWhiteSpace(request.Password) || request.Password.Length < 8)
        {
            throw new ArgumentException("A password of at least eight characters is required.", nameof(request));
        }

        var currency = NormalizeCurrency(request.Currency);
        var mobileNumber = NormalizeMobileNumber(request.MobileNumber, nameof(request.MobileNumber));
        var emailAddress = NormalizeEmailAddress(request.EmailAddress);

        if (request.RegistrationOperationId == Guid.Empty)
        {
            throw new ArgumentException("A registration operation identifier is required.", nameof(request));
        }

        try
        {
            return await _repository.ExecuteInTransactionAsync(async ct =>
            {
                if (await _repository.Query<Customer>()
                    .AnyAsync(item => item.RegistrationOperationId == request.RegistrationOperationId, ct))
                {
                    throw new InvalidOperationException("The registration operation has already been used.");
                }

                if (await _repository.Query<Customer>()
                    .AnyAsync(item => item.MobileNumber == mobileNumber, ct) ||
                    emailAddress is not null &&
                    await _repository.Query<Customer>().AnyAsync(
                        item => item.EmailAddress != null &&
                                item.EmailAddress.Trim().ToLower() == emailAddress,
                        ct))
                {
                    throw new InvalidOperationException(
                        "The email address or mobile number is already registered.");
                }

                var now = DateTime.UtcNow;
                var user = new User
                {
                    Id = Guid.NewGuid(),
                    Name = name,
                    Role = CustomerRole,
                    CreatedAt = now
                };
                user.PasswordHash = _passwordHasher.HashPassword(user, request.Password);

                var customer = new Customer
                {
                    UserId = user.Id,
                    VerificationLevel = VerificationLevel.Basic.ToString(),
                    MobileNumber = mobileNumber,
                    EmailAddress = emailAddress,
                    RegisteredAt = now,
                    RegistrationOperationId = request.RegistrationOperationId
                };
                var account = new Account
                {
                    Id = Guid.NewGuid(),
                    CustomerId = user.Id,
                    Status = "ACTIVE"
                };
                var wallet = new Wallet
                {
                    Id = Guid.NewGuid(),
                    OwnerUserId = user.Id,
                    OwnerType = "CUSTOMER",
                    Currency = currency
                };

                _repository.Add(user);
                _repository.Add(customer);
                _repository.Add(account);
                _repository.Add(wallet);
                AddAudit(user.Id, "CustomerRegistered", "Customer", user.Id, "Customer registration", null,
                    JsonSerializer.Serialize(new
                    {
                        AccountId = account.Id,
                        WalletId = wallet.Id,
                        VerificationLevel = customer.VerificationLevel
                    }));

                return new CustomerRegistrationDto(user.Id, account.Id, wallet.Id, VerificationLevel.Basic);
            }, cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
        {
            _repository.ClearTracking();
            var operationAlreadyUsed = await _repository.Query<Customer>()
                .AsNoTracking()
                .AnyAsync(item => item.RegistrationOperationId == request.RegistrationOperationId, cancellationToken);
            throw new InvalidOperationException(
                operationAlreadyUsed
                    ? "The registration operation identifier has already been used."
                    : "The email address or mobile number is already registered.",
                exception);
        }
    }

    public async Task UpdateCustomerMobileNumberAsync(
        UpdateCustomerMobileNumberRequest request,
        CancellationToken cancellationToken = default)
    {
        var mobileNumber = NormalizeMobileNumber(request.MobileNumber, nameof(request.MobileNumber));
        await EnsureActorAsync(request.CustomerId, cancellationToken, CustomerRole);

        try
        {
            await _repository.ExecuteInTransactionAsync(async ct =>
            {
                var customer = await _repository.Query<Customer>()
                    .SingleOrDefaultAsync(item => item.UserId == request.CustomerId, ct)
                    ?? throw new InvalidOperationException("The customer does not exist.");

                if (await _repository.Query<Customer>()
                    .AnyAsync(item => item.UserId != customer.UserId && item.MobileNumber == mobileNumber, ct))
                {
                    throw new InvalidOperationException("The mobile number is already registered.");
                }

                customer.MobileNumber = mobileNumber;
                AddAudit(
                    request.CustomerId,
                    "CustomerMobileNumberUpdated",
                    "Customer",
                    customer.UserId,
                    "Customer mobile number updated",
                    null,
                    null);
                return true;
            }, cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
        {
            _repository.ClearTracking();
            throw new InvalidOperationException("The mobile number is already registered.", exception);
        }
    }

    public async Task UpdateCustomerEmailAddressAsync(
        UpdateCustomerEmailAddressRequest request,
        CancellationToken cancellationToken = default)
    {
        var emailAddress = NormalizeEmailAddress(request.EmailAddress);
        await EnsureActorAsync(request.CustomerId, cancellationToken, CustomerRole);

        try
        {
            await _repository.ExecuteInTransactionAsync(async ct =>
            {
                var customer = await _repository.Query<Customer>()
                    .SingleOrDefaultAsync(item => item.UserId == request.CustomerId, ct)
                    ?? throw new InvalidOperationException("The customer does not exist.");

                if (emailAddress is not null &&
                    await _repository.Query<Customer>()
                        .AnyAsync(item => item.UserId != customer.UserId &&
                                          item.EmailAddress != null &&
                                          item.EmailAddress.Trim().ToLower() == emailAddress, ct))
                {
                    throw new InvalidOperationException("The email address is already registered.");
                }

                customer.EmailAddress = emailAddress;
                AddAudit(
                    request.CustomerId,
                    "CustomerEmailAddressUpdated",
                    "Customer",
                    customer.UserId,
                    "CustomerEmailAddressUpdated",
                    null,
                    null);
                return true;
            }, cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
        {
            _repository.ClearTracking();
            throw new InvalidOperationException("The email address is already registered.", exception);
        }
    }

    public async Task<CustomerInformationDto?> GetCustomerAsync(
        Guid customerId,
        CancellationToken cancellationToken = default)
    {
        await EnsureCustomerReadAccessAsync(customerId, cancellationToken);
        var customer = await _repository.Query<Customer>()
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.UserId == customerId, cancellationToken);
        if (customer is null)
        {
            return null;
        }

        var user = await _repository.Query<User>()
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == customerId, cancellationToken);
        var account = await _repository.Query<Account>()
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.CustomerId == customerId, cancellationToken);
        if (user is null || account is null)
        {
            throw new InvalidOperationException("The customer account data is incomplete.");
        }

        return new CustomerInformationDto(
            customer.UserId,
            user.Name,
            ParseVerificationLevel(customer.VerificationLevel),
            await IsBlockedAsync(account, cancellationToken),
            customer.RegisteredAt,
            customer.MobileNumber,
            customer.EmailAddress);
    }

    public async Task<CustomerListPageDto> GetCustomersAsync(
        Guid actorUserId,
        int page,
        int pageSize,
        string? search,
        string? verificationLevel,
        CancellationToken cancellationToken = default)
    {
        await EnsureActorAsync(actorUserId, cancellationToken, PrivilegedRoles);
        ValidatePage(page, pageSize);
        if (!string.IsNullOrWhiteSpace(verificationLevel) &&
            !Enum.TryParse<VerificationLevel>(verificationLevel, true, out _))
        {
            throw new ArgumentException("Verification level must be Basic or Verified.", nameof(verificationLevel));
        }

        var query =
            from customer in _repository.Query<Customer>().AsNoTracking()
            join user in _repository.Query<User>().AsNoTracking() on customer.UserId equals user.Id
            join account in _repository.Query<Account>().AsNoTracking() on customer.UserId equals account.CustomerId
            select new { Customer = customer, User = user, Account = account };

        if (!string.IsNullOrWhiteSpace(verificationLevel))
        {
            var level = verificationLevel.Trim();
            query = query.Where(item => item.Customer.VerificationLevel == level);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(item =>
                item.User.Name.Contains(term) ||
                item.Customer.EmailAddress != null && item.Customer.EmailAddress.Contains(term) ||
                item.Customer.MobileNumber != null && item.Customer.MobileNumber.Contains(term));
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderBy(item => item.User.Name)
            .ThenBy(item => item.Customer.UserId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);
        var items = new List<CustomerInformationDto>(rows.Count);
        foreach (var row in rows)
        {
            items.Add(new CustomerInformationDto(
                row.Customer.UserId,
                row.User.Name,
                ParseVerificationLevel(row.Customer.VerificationLevel),
                await IsBlockedAsync(row.Account, cancellationToken),
                row.Customer.RegisteredAt,
                row.Customer.MobileNumber,
                row.Customer.EmailAddress));
        }

        return new CustomerListPageDto(page, pageSize, totalCount, items);
    }

    public async Task<CustomerInformationDto> UpgradeVerificationAsync(
        UpgradeVerificationRequest request,
        CancellationToken cancellationToken = default)
    {
        var reason = RequiredText(request.Reason, nameof(request.Reason));
        await EnsureActorAsync(request.ActorUserId, cancellationToken, PrivilegedRoles);

        return await _repository.ExecuteInTransactionAsync(async ct =>
        {
            var customer = await _repository.Query<Customer>()
                .SingleOrDefaultAsync(item => item.UserId == request.CustomerId, ct)
                ?? throw new InvalidOperationException("The customer does not exist.");
            var user = await _repository.Query<User>().SingleAsync(item => item.Id == request.CustomerId, ct);
            var account = await _repository.Query<Account>().SingleAsync(item => item.CustomerId == request.CustomerId, ct);
            var oldLevel = customer.VerificationLevel;
            if (!Enum.TryParse<VerificationLevel>(oldLevel, true, out var level))
            {
                throw new InvalidOperationException("The customer has an unsupported verification level.");
            }

            if (level != VerificationLevel.Verified)
            {
                customer.VerificationLevel = VerificationLevel.Verified.ToString();
                AddAudit(request.ActorUserId, "VerificationUpgraded", "Customer", customer.UserId, reason,
                    oldLevel, customer.VerificationLevel);
            }

            return new CustomerInformationDto(
                customer.UserId,
                user.Name,
                VerificationLevel.Verified,
                await IsBlockedAsync(account, ct),
                customer.RegisteredAt,
                customer.MobileNumber,
                customer.EmailAddress);
        }, cancellationToken);
    }

    public async Task<AccountStatusDto> BlockAccountAsync(
        AccountBlockRequest request,
        CancellationToken cancellationToken = default)
    {
        var reason = RequiredText(request.Reason, nameof(request.Reason));
        await EnsureActorAsync(request.ActorUserId, cancellationToken, PrivilegedRoles);
        var nowCheck = _timeProvider.GetUtcNow().UtcDateTime;
        if (request.ExpiresAt is { } expiry && expiry <= nowCheck)
        {
            throw new ArgumentException("The block expiration must be in the future.", nameof(request));
        }

        return await _repository.ExecuteInTransactionAsync(async ct =>
        {
            var account = await _repository.Query<Account>()
                .SingleOrDefaultAsync(item => item.CustomerId == request.CustomerId, ct)
                ?? throw new InvalidOperationException("The customer account does not exist.");
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            if (await _repository.Query<AccountBlock>().AnyAsync(
                    item => item.AccountId == account.Id && item.StartsAt <= now &&
                            (item.ExpiresAt == null || item.ExpiresAt > now), ct))
            {
                throw new InvalidOperationException("The account is already blocked.");
            }

            var oldStatus = account.Status;
            account.Status = "BLOCKED";
            _repository.Add(new AccountBlock
            {
                Id = Guid.NewGuid(),
                AccountId = account.Id,
                Reason = reason,
                Source = "SUPPORT",
                StartsAt = now,
                ExpiresAt = request.ExpiresAt?.ToUniversalTime()
            });
            AddAudit(request.ActorUserId, "AccountBlocked", "Account", account.Id, reason, oldStatus, account.Status);
            return new AccountStatusDto(account.Id, account.CustomerId, true);
        }, cancellationToken);
    }

    public async Task<AccountStatusDto> UnblockAccountAsync(
        AccountBlockRequest request,
        CancellationToken cancellationToken = default)
    {
        var reason = RequiredText(request.Reason, nameof(request.Reason));
        await EnsureActorAsync(request.ActorUserId, cancellationToken, PrivilegedRoles);

        return await _repository.ExecuteInTransactionAsync(async ct =>
        {
            var account = await _repository.Query<Account>()
                .SingleOrDefaultAsync(item => item.CustomerId == request.CustomerId, ct)
                ?? throw new InvalidOperationException("The customer account does not exist.");
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var activeBlocks = await _repository.Query<AccountBlock>()
                .Where(item => item.AccountId == account.Id && item.StartsAt <= now &&
                               (item.ExpiresAt == null || item.ExpiresAt > now))
                .ToListAsync(ct);
            if (activeBlocks.Count == 0 && string.Equals(account.Status, "ACTIVE", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("The account is not blocked.");
            }

            var oldStatus = account.Status;
            foreach (var block in activeBlocks)
            {
                block.ExpiresAt = now;
            }

            account.Status = "ACTIVE";
            AddAudit(request.ActorUserId, "AccountUnblocked", "Account", account.Id, reason, oldStatus, account.Status);
            return new AccountStatusDto(account.Id, account.CustomerId, false);
        }, cancellationToken);
    }

    public async Task<WalletBalanceDto> GetWalletBalanceAsync(
        Guid customerId,
        CancellationToken cancellationToken = default)
    {
        await EnsureCustomerReadAccessAsync(customerId, cancellationToken);
        var wallet = await GetCustomerWalletAsync(customerId, cancellationToken);
        var balance = await CalculateBalancesAsync(wallet.Id, cancellationToken);
        return new WalletBalanceDto(wallet.Id, balance.Available, balance.Held, wallet.Currency);
    }

    public async Task ValidatePaymentAsync(
        PaymentLimitCheckRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateAmount(request.Amount);
        var customer = await _repository.Query<Customer>()
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.UserId == request.CustomerId, cancellationToken)
            ?? throw new InvalidOperationException("The customer does not exist.");
        await EnsureAccountCanSpendAsync(request.CustomerId, cancellationToken);
        var atUtc = request.AtUtc?.ToUniversalTime() ?? _timeProvider.GetUtcNow().UtcDateTime;
        await ValidatePaymentLimitsAsync(customer, request.Amount, atUtc, null, cancellationToken);
    }

    public async Task<IReadOnlyList<PaymentLimitRuleDto>> GetPaymentLimitRulesAsync(
        Guid actorUserId,
        CancellationToken cancellationToken = default)
    {
        await EnsureActorAsync(actorUserId, cancellationToken, "Admin");
        var rules = await _repository.Query<LimitRule>()
            .AsNoTracking()
            .Where(item => item.VerificationLevel == VerificationLevel.Basic.ToString() ||
                           item.VerificationLevel == VerificationLevel.Verified.ToString())
            .OrderBy(item => item.VerificationLevel)
            .ToListAsync(cancellationToken);

        var basicRule = rules.SingleOrDefault(item =>
            item.VerificationLevel == VerificationLevel.Basic.ToString());
        var verifiedRule = rules.SingleOrDefault(item =>
            item.VerificationLevel == VerificationLevel.Verified.ToString());
        if (basicRule is null || verifiedRule is null)
        {
            throw new InvalidOperationException("A payment limit rule is not configured for every verification level.");
        }

        return [ToPaymentLimitRuleDto(basicRule), ToPaymentLimitRuleDto(verifiedRule)];
    }

    public async Task<PaymentLimitRuleDto> UpdatePaymentLimitRuleAsync(
        UpdatePaymentLimitRuleRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var reason = RequiredText(request.Reason, nameof(request.Reason));
        if (!Enum.IsDefined(request.VerificationLevel))
        {
            throw new ArgumentException("The verification level is invalid.", nameof(request));
        }

        ValidatePaymentLimitValues(
            request.MinPayment,
            request.MaxPayment,
            request.DailyLimit);

        return await _repository.ExecuteInTransactionAsync(async ct =>
        {
            await EnsureActorAsync(request.ActorUserId, ct, "Admin");
            var rule = await _repository.Query<LimitRule>()
                .SingleOrDefaultAsync(
                    item => item.VerificationLevel == request.VerificationLevel.ToString(),
                    ct)
                ?? throw new InvalidOperationException("The payment limit rule does not exist.");

            var oldValue = JsonSerializer.Serialize(new
            {
                rule.VerificationLevel,
                rule.MinPayment,
                rule.MaxPayment,
                rule.DailyLimit
            });
            rule.MinPayment = request.MinPayment;
            rule.MaxPayment = request.MaxPayment;
            rule.DailyLimit = request.DailyLimit;
            var newValue = JsonSerializer.Serialize(new
            {
                rule.VerificationLevel,
                rule.MinPayment,
                rule.MaxPayment,
                rule.DailyLimit
            });
            AddAudit(
                request.ActorUserId,
                "PaymentLimitRuleUpdated",
                "LimitRule",
                rule.Id,
                reason,
                oldValue,
                newValue);

            return ToPaymentLimitRuleDto(rule);
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<WalletTransactionDto>> GetTransactionHistoryAsync(
        Guid customerId,
        CancellationToken cancellationToken = default)
    {
        await EnsureCustomerReadAccessAsync(customerId, cancellationToken);
        var wallet = await GetCustomerWalletAsync(customerId, cancellationToken);
        var entries = await _repository.Query<LedgerEntry>()
            .AsNoTracking()
            .Where(item => item.WalletId == wallet.Id)
            .OrderByDescending(item => item.CreatedAt)
            .ThenByDescending(item => item.Id)
            .ToListAsync(cancellationToken);
        return entries.Select(ToTransactionDto).ToArray();
    }

    public async Task<WalletTransactionDto> CreditWalletAsync(
        CreditWalletRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateOperation(request.Amount, request.Currency, request.Reason, request.OperationId);
        await EnsureActorAsync(request.ActorUserId, cancellationToken, PrivilegedRoles);
        var wallet = await GetCustomerWalletAsync(request.CustomerId, cancellationToken);
        var currency = NormalizeCurrency(request.Currency);
        if (!string.Equals(wallet.Currency, currency, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The credit currency does not match the wallet currency.");
        }

        try
        {
            return await _repository.ExecuteInTransactionAsync(async ct =>
            {
                var lockedWallet = await _repository.LockWalletAsync(wallet.Id, ct);
                if (request.PaymentId is { } paymentId)
                {
                    var payment = await _repository.Query<Payment>()
                        .SingleOrDefaultAsync(item => item.Id == paymentId, ct);
                    if (payment is null || payment.CustomerId != request.CustomerId)
                    {
                        throw new InvalidOperationException("The associated payment does not belong to this customer.");
                    }
                }

                var existing = await _repository.Query<LedgerEntry>()
                    .SingleOrDefaultAsync(item => item.Id == request.OperationId, ct);
                if (existing is not null)
                {
                    EnsureSameCredit(existing, lockedWallet.Id, request.Amount, currency, request.Reason, request.PaymentId);
                    return ToTransactionDto(existing);
                }

                var ledger = NewLedgerEntry(
                    request.OperationId, lockedWallet.Id, request.PaymentId, null, "CREDIT",
                    request.Amount, currency, request.Reason);
                _repository.Add(ledger);
                AddAudit(request.ActorUserId, "WalletCredited", "LedgerEntry", ledger.Id, request.Reason, null,
                    LedgerDetails(ledger));
                return ToTransactionDto(ledger);
            }, cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
        {
            _repository.ClearTracking();
            var existing = await _repository.Query<LedgerEntry>()
                .AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == request.OperationId, cancellationToken);
            if (existing is null)
            {
                throw;
            }

            EnsureSameCredit(existing, wallet.Id, request.Amount, currency, request.Reason, request.PaymentId);
            return ToTransactionDto(existing);
        }
    }

    public async Task<FundsHoldDto> HoldFundsAsync(
        HoldFundsRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateOperation(request.Amount, request.Currency, request.Reason, request.PaymentId);
        await EnsureActorAsync(request.ActorUserId, cancellationToken, CustomerRole, AgentRole, "System");
        var wallet = await GetCustomerWalletAsync(request.CustomerId, cancellationToken);
        var currency = NormalizeCurrency(request.Currency);
        if (!string.Equals(wallet.Currency, currency, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The hold currency does not match the wallet currency.");
        }

        return await _repository.ExecuteInTransactionAsync(async ct =>
        {
            var lockedWallet = await _repository.LockWalletAsync(wallet.Id, ct);
            var payment = await LoadAndValidatePaymentForHoldAsync(request, ct);
            var existingHold = await FindExistingHoldAsync(
                payment.Id, lockedWallet.Id, request.Amount, ct);
            if (existingHold is not null)
            {
                return ToFundsHoldDto(existingHold);
            }

            return await CreateHoldAsync(request, lockedWallet, payment, currency, ct);
        }, cancellationToken);
    }

    private async Task<Payment> LoadAndValidatePaymentForHoldAsync(
        HoldFundsRequest request,
        CancellationToken cancellationToken)
    {
        var payment = await _repository.Query<Payment>()
            .SingleOrDefaultAsync(item => item.Id == request.PaymentId, cancellationToken)
            ?? throw new InvalidOperationException("The payment does not exist.");
        if (payment.CustomerId != request.CustomerId ||
            payment.State is not ("Initiated" or "FundsHeld"))
        {
            throw new InvalidOperationException("The payment cannot be held for this customer in its current state.");
        }

        if (ActorHasRole(CustomerRole) && request.ActorUserId != request.CustomerId)
        {
            throw new UnauthorizedAccessException("Customers may hold funds only for their own payments.");
        }

        if (payment.AgentId is { } paymentAgentId &&
            ActorHasRole(AgentRole) && paymentAgentId != request.ActorUserId)
        {
            throw new UnauthorizedAccessException("The agent is not associated with this payment.");
        }

        if (payment.AgentId is null && ActorHasRole(AgentRole))
        {
            throw new UnauthorizedAccessException("An agent may only hold funds for an assigned payment.");
        }

        if (payment.Total != request.Amount)
        {
            throw new ArgumentException("The hold amount must equal the payment total.", nameof(request));
        }

        await EnsureAccountCanSpendAsync(request.CustomerId, cancellationToken);
        var customer = await _repository.Query<Customer>()
            .SingleAsync(item => item.UserId == request.CustomerId, cancellationToken);
        await ValidatePaymentLimitsAsync(customer, payment.Amount, payment.CreatedAt, payment.Id, cancellationToken);
        return payment;
    }

    private async Task<FundsHold?> FindExistingHoldAsync(
        Guid paymentId,
        Guid walletId,
        decimal amount,
        CancellationToken cancellationToken)
    {
        var hold = await _repository.Query<FundsHold>()
            .SingleOrDefaultAsync(item => item.PaymentId == paymentId, cancellationToken);
        if (hold is not null && (hold.WalletId != walletId || hold.Amount != amount))
        {
            throw new IdempotencyConflictException();
        }

        return hold;
    }

    private async Task<FundsHoldDto> CreateHoldAsync(
        HoldFundsRequest request,
        Wallet wallet,
        Payment payment,
        string currency,
        CancellationToken cancellationToken)
    {
        var balances = await CalculateBalancesAsync(wallet.Id, cancellationToken);
        if (balances.Available < request.Amount)
        {
            throw new InsufficientFundsException();
        }

        var hold = new FundsHold
        {
            Id = Guid.NewGuid(),
            WalletId = wallet.Id,
            PaymentId = payment.Id,
            Amount = request.Amount,
            Status = "ACTIVE",
            CreatedAt = DateTime.UtcNow
        };
        _repository.Add(hold);
        var ledger = NewLedgerEntry(
            hold.Id, wallet.Id, payment.Id, hold.Id, "HOLD", request.Amount, currency, request.Reason);
        _repository.Add(ledger);
        AddAudit(request.ActorUserId, "FundsHeld", "FundsHold", hold.Id, request.Reason, null,
            LedgerDetails(ledger));
        return ToFundsHoldDto(hold);
    }

    public Task<WalletTransactionDto> ReleaseFundsAsync(
        Guid holdId,
        Guid actorUserId,
        string reason,
        CancellationToken cancellationToken = default) =>
        MoveHeldFundsAsync(holdId, actorUserId, reason, "RELEASED", "RELEASE", cancellationToken);

    public Task<WalletTransactionDto> CaptureFundsAsync(
        Guid holdId,
        Guid actorUserId,
        string reason,
        CancellationToken cancellationToken = default) =>
        MoveHeldFundsAsync(holdId, actorUserId, reason, "CAPTURED", "CAPTURE", cancellationToken);

    public Task<WalletTransactionDto> TopUpByCardAsync(
        TopUpWalletRequest request,
        CancellationToken cancellationToken = default) =>
        TopUpAsync(
            request.CustomerId,
            request.ActorUserId,
            null,
            request.Amount,
            request.Currency,
            request.Reason,
            request.OperationId,
            "CARD",
            cancellationToken);

    public Task<WalletTransactionDto> TopUpByAgentCashAsync(
        AgentCashTopUpRequest request,
        CancellationToken cancellationToken = default) =>
        TopUpAsync(
            request.CustomerId,
            request.AgentId,
            request.AgentId,
            request.Amount,
            request.Currency,
            request.Reason,
            request.OperationId,
            "AGENT_CASH",
            cancellationToken);

    public async Task<WalletTransactionDto?> ProcessPaymentOutcomeAsync(
        PaymentOutcomeRequest request,
        CancellationToken cancellationToken = default)
    {
        var reason = RequiredText(request.Reason, nameof(request.Reason));
        await EnsureActorAsync(request.ActorUserId, cancellationToken, "System",
            "Admin", "Support", "SupportEmployee");

        var payment = await _repository.Query<Payment>()
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == request.PaymentId, cancellationToken)
            ?? throw new InvalidOperationException("The payment does not exist.");
        if (request.Outcome == PaymentOutcome.Unknown || payment.State == "Unknown")
        {
            return null;
        }

        if (request.Outcome == PaymentOutcome.ConfirmedFailure && payment.State == "Failed")
        {
            return await MovePaymentHoldAsync(
                payment.Id, request.ActorUserId, reason, "RELEASED", "RELEASE", cancellationToken);
        }

        if (request.Outcome == PaymentOutcome.ConfirmedSuccess && payment.State == "Completed")
        {
            return await MovePaymentHoldAsync(
                payment.Id, request.ActorUserId, reason, "CAPTURED", "CAPTURE", cancellationToken);
        }

        throw new InvalidOperationException("The payment outcome does not match the persisted payment state.");
    }

    private async Task<WalletTransactionDto> MovePaymentHoldAsync(
        Guid paymentId,
        Guid actorUserId,
        string reason,
        string finalHoldStatus,
        string ledgerType,
        CancellationToken cancellationToken)
    {
        var outcome = ledgerType == "RELEASE" ? "failed" : "completed";
        var hold = await _repository.Query<FundsHold>()
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.PaymentId == paymentId, cancellationToken)
            ?? throw new InvalidOperationException($"The {outcome} payment has no associated wallet hold.");

        return await MoveHeldFundsAsync(
            hold.Id, actorUserId, reason, finalHoldStatus, ledgerType, cancellationToken);
    }

    public async Task<RefundRequestDto> RequestRefundAsync(
        RefundRequestCommand request,
        CancellationToken cancellationToken = default)
    {
        var reason = RequiredText(request.Reason, nameof(request.Reason));
        await EnsureActorAsync(request.ActorUserId, cancellationToken, CustomerRole);
        if (request.ActorUserId != request.CustomerId)
        {
            throw new UnauthorizedAccessException("Customers may request refunds only for themselves.");
        }

        var wallet = await GetCustomerWalletAsync(request.CustomerId, cancellationToken);
        try
        {
            return await _repository.ExecuteInTransactionAsync(async ct =>
            {
                await _repository.LockWalletAsync(wallet.Id, ct);
                var payment = await _repository.Query<Payment>()
                    .SingleOrDefaultAsync(item => item.Id == request.PaymentId, ct)
                    ?? throw new InvalidOperationException("The payment does not exist.");
                if (payment.CustomerId != request.CustomerId || payment.State != "Completed")
                {
                    throw new InvalidOperationException("Only a completed payment owned by the customer can be refunded.");
                }

                if (await _repository.Query<RefundRequest>().AnyAsync(
                        item => item.PaymentId == payment.Id &&
                                (item.Status == "PENDING" || item.Status == "APPROVED"),
                        ct))
                {
                    throw new InvalidOperationException("A refund request already exists for this payment.");
                }

                var refund = new RefundRequest
                {
                    Id = Guid.NewGuid(),
                    PaymentId = payment.Id,
                    RequestedBy = request.CustomerId,
                    Status = RefundStatus.Pending.ToString().ToUpperInvariant(),
                    Reason = reason
                };
                _repository.Add(refund);
                AddAudit(request.ActorUserId, "RefundRequested", "RefundRequest", refund.Id, reason, null,
                    JsonSerializer.Serialize(new { refund.PaymentId, Amount = payment.Total }));
                return ToRefundDto(refund, payment.Total);
            }, cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
        {
            _repository.ClearTracking();
            throw new InvalidOperationException("A refund request already exists for this payment.", exception);
        }
    }

    public async Task<RefundRequestDto> ApproveRefundAsync(
        ApproveRefundCommand request,
        CancellationToken cancellationToken = default)
    {
        var reason = RequiredText(request.Reason, nameof(request.Reason));
        await EnsureActorAsync(request.ApproverUserId, cancellationToken, PrivilegedRoles);

        // Resolve customer wallet ID before opening the transaction so WALLETS is always
        // locked before PAYMENTS and REFUND_REQUESTS (canonical cross-table lock order).
        var refundLookup = await _repository.Query<RefundRequest>()
            .AsNoTracking()
            .Where(item => item.Id == request.RefundRequestId)
            .Select(item => new { item.PaymentId })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("The refund request does not exist.");
        var paymentLookup = await _repository.Query<Payment>()
            .AsNoTracking()
            .Where(item => item.Id == refundLookup.PaymentId)
            .Select(item => new { item.CustomerId })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("The payment does not exist.");
        var customerWallet = await GetCustomerWalletAsync(paymentLookup.CustomerId, cancellationToken);

        return await _repository.ExecuteInTransactionAsync(async ct =>
        {
            var lockedWallet = await _repository.LockWalletAsync(customerWallet.Id, ct);
            var refund = await _repository.Query<RefundRequest>()
                .SingleOrDefaultAsync(item => item.Id == request.RefundRequestId, ct)
                ?? throw new InvalidOperationException("The refund request does not exist.");
            var payment = await _repository.Query<Payment>()
                .SingleOrDefaultAsync(item => item.Id == refund.PaymentId, ct)
                ?? throw new InvalidOperationException("The payment does not exist.");

            if (refund.Status != RefundStatus.Pending.ToString().ToUpperInvariant())
            {
                throw new InvalidOperationException("Only pending refund requests can be approved.");
            }

            if (payment.State != "Completed")
            {
                throw new InvalidOperationException("Only completed payments can be refunded.");
            }

            var refunded = await _repository.Query<LedgerEntry>()
                .Where(item => item.PaymentId == payment.Id && item.Type == "REFUND")
                .SumAsync(item => (decimal?)item.Amount, ct) ?? 0m;
            var eligibleAmount = payment.Total - refunded;
            if (eligibleAmount < payment.Total)
            {
                throw new InvalidOperationException("The eligible refund amount has already been refunded.");
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var ledger = NewLedgerEntry(
                refund.Id, lockedWallet.Id, payment.Id, null, "REFUND", payment.Total,
                lockedWallet.Currency, reason, now);
            _repository.Add(ledger);
            refund.Status = RefundStatus.Approved.ToString().ToUpperInvariant();
            refund.ApprovedBy = request.ApproverUserId;
            refund.DecidedAt = now;
            AddAudit(request.ApproverUserId, "RefundApproved", "RefundRequest", refund.Id, reason, "PENDING",
                JsonSerializer.Serialize(new { refund.Status, Amount = payment.Total, LedgerEntryId = ledger.Id }));
            return ToRefundDto(refund, payment.Total);
        }, cancellationToken);
    }

    public async Task<RefundRequestDto> RejectRefundAsync(
        RejectRefundCommand request,
        CancellationToken cancellationToken = default)
    {
        var reason = RequiredText(request.Reason, nameof(request.Reason));
        await EnsureActorAsync(request.RejectorUserId, cancellationToken, PrivilegedRoles);

        var refundLookup = await _repository.Query<RefundRequest>()
            .AsNoTracking()
            .Where(item => item.Id == request.RefundRequestId)
            .Select(item => new { item.PaymentId })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("The refund request does not exist.");
        var customerId = await _repository.Query<Payment>()
            .AsNoTracking()
            .Where(item => item.Id == refundLookup.PaymentId)
            .Select(item => item.CustomerId)
            .SingleOrDefaultAsync(cancellationToken);
        if (customerId == Guid.Empty)
        {
            throw new InvalidOperationException("The payment does not exist.");
        }

        var wallet = await GetCustomerWalletAsync(customerId, cancellationToken);
        return await _repository.ExecuteInTransactionAsync(async ct =>
        {
            await _repository.LockWalletAsync(wallet.Id, ct);
            var refund = await _repository.Query<RefundRequest>()
                .SingleOrDefaultAsync(item => item.Id == request.RefundRequestId, ct)
                ?? throw new InvalidOperationException("The refund request does not exist.");
            var payment = await _repository.Query<Payment>()
                .SingleOrDefaultAsync(item => item.Id == refund.PaymentId, ct)
                ?? throw new InvalidOperationException("The payment does not exist.");

            if (refund.Status != RefundStatus.Pending.ToString().ToUpperInvariant())
            {
                throw new InvalidOperationException("Only pending refund requests can be rejected.");
            }

            if (!string.Equals(payment.State, "Completed", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Only completed payments can have refund requests decided.");
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            refund.Status = RefundStatus.Rejected.ToString().ToUpperInvariant();
            refund.DecidedBy = request.RejectorUserId;
            refund.DecidedAt = now;
            AddAudit(
                request.RejectorUserId,
                "RefundRejected",
                "RefundRequest",
                refund.Id,
                reason,
                "PENDING",
                JsonSerializer.Serialize(new { refund.Status, refund.DecidedBy, refund.DecidedAt }));
            return ToRefundDto(refund, payment.Total);
        }, cancellationToken);
    }

    public async Task<RefundRequestPageDto> GetCustomerRefundRequestsAsync(
        Guid customerId,
        Guid actorUserId,
        int page,
        int pageSize,
        string? status,
        CancellationToken cancellationToken = default)
    {
        await EnsureActorAsync(actorUserId, cancellationToken, CustomerRole);
        if (customerId != actorUserId)
        {
            throw new UnauthorizedAccessException("Customers may view only their own refund requests.");
        }

        ValidatePage(page, pageSize);
        var normalizedStatus = NormalizeRefundStatus(status);
        var query =
            from refund in _repository.Query<RefundRequest>().AsNoTracking()
            join payment in _repository.Query<Payment>().AsNoTracking() on refund.PaymentId equals payment.Id
            where payment.CustomerId == customerId
            select new { Refund = refund, Payment = payment };
        if (normalizedStatus is not null)
        {
            query = query.Where(item => item.Refund.Status == normalizedStatus);
        }

        var count = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderByDescending(item => item.Refund.DecidedAt ?? item.Payment.CreatedAt)
            .ThenBy(item => item.Refund.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(item => new
            {
                item.Refund.Id,
                PaymentId = item.Payment.Id,
                Amount = item.Payment.Total,
                item.Refund.Status,
                item.Refund.RequestedBy,
                item.Refund.ApprovedBy,
                item.Refund.DecidedBy,
                item.Refund.DecidedAt,
                item.Refund.Reason
            })
            .ToArrayAsync(cancellationToken);
        var items = rows.Select(item => new RefundRequestDto(
            item.Id,
            item.PaymentId,
            item.Amount,
            Enum.Parse<RefundStatus>(item.Status, true),
            item.RequestedBy,
            item.ApprovedBy,
            item.DecidedBy,
            item.DecidedAt,
            item.Reason)).ToArray();
        return new RefundRequestPageDto(page, pageSize, count, items);
    }

    public async Task<RefundRequestPageDto> GetStaffRefundRequestsAsync(
        Guid actorUserId,
        int page,
        int pageSize,
        string? status,
        CancellationToken cancellationToken = default)
    {
        await EnsureActorAsync(actorUserId, cancellationToken, PrivilegedRoles);
        ValidatePage(page, pageSize);
        var normalizedStatus = NormalizeRefundStatus(status);
        var query =
            from refund in _repository.Query<RefundRequest>().AsNoTracking()
            join payment in _repository.Query<Payment>().AsNoTracking() on refund.PaymentId equals payment.Id
            select new { Refund = refund, Payment = payment };
        if (normalizedStatus is not null)
        {
            query = query.Where(item => item.Refund.Status == normalizedStatus);
        }

        var count = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderByDescending(item => item.Refund.DecidedAt ?? item.Payment.CreatedAt)
            .ThenBy(item => item.Refund.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(item => new
            {
                item.Refund.Id,
                PaymentId = item.Payment.Id,
                Amount = item.Payment.Total,
                item.Refund.Status,
                item.Refund.RequestedBy,
                item.Refund.ApprovedBy,
                item.Refund.DecidedBy,
                item.Refund.DecidedAt,
                item.Refund.Reason
            })
            .ToArrayAsync(cancellationToken);
        var items = rows.Select(item => new RefundRequestDto(
            item.Id,
            item.PaymentId,
            item.Amount,
            Enum.Parse<RefundStatus>(item.Status, true),
            item.RequestedBy,
            item.ApprovedBy,
            item.DecidedBy,
            item.DecidedAt,
            item.Reason)).ToArray();
        return new RefundRequestPageDto(page, pageSize, count, items);
    }

    public async Task<RefundRequestDto?> GetRefundRequestAsync(
        Guid refundRequestId,
        Guid actorUserId,
        CancellationToken cancellationToken = default)
    {
        await EnsureActorAsync(
            actorUserId,
            cancellationToken,
            CustomerRole,
            "Admin",
            "Support",
            "SupportEmployee");

        var item = await (
                from refund in _repository.Query<RefundRequest>().AsNoTracking()
                join payment in _repository.Query<Payment>().AsNoTracking() on refund.PaymentId equals payment.Id
                where refund.Id == refundRequestId
                select new { Refund = refund, Payment = payment })
            .SingleOrDefaultAsync(cancellationToken);
        if (item is null)
        {
            return null;
        }

        if (!IsPrivilegedRole(_actorContext.Role) && item.Payment.CustomerId != actorUserId)
        {
            throw new UnauthorizedAccessException("The refund request is not available to this customer.");
        }

        return new RefundRequestDto(
            item.Refund.Id,
            item.Payment.Id,
            item.Payment.Total,
            Enum.Parse<RefundStatus>(item.Refund.Status, true),
            item.Refund.RequestedBy,
            item.Refund.ApprovedBy,
            item.Refund.DecidedBy,
            item.Refund.DecidedAt,
            item.Refund.Reason);
    }

    public async Task<IReadOnlyList<AuditLogDto>> GetAuditTrailAsync(
        Guid entityId,
        CancellationToken cancellationToken = default)
    {
        if (entityId == Guid.Empty)
        {
            throw new ArgumentException("An entity identifier is required.", nameof(entityId));
        }

        var actorId = await RequireAuthenticatedActorAsync(cancellationToken);
        var isPrivileged = IsPrivilegedRole(_actorContext.Role);
        if (!isPrivileged && actorId != entityId)
        {
            var isOwnedLedgerEntry = await _repository.Query<LedgerEntry>()
                .AnyAsync(item => item.Id == entityId &&
                                  _repository.Query<Wallet>().Any(wallet =>
                                      wallet.Id == item.WalletId && wallet.OwnerUserId == actorId),
                    cancellationToken);
            if (!isOwnedLedgerEntry)
            {
                throw new UnauthorizedAccessException("The audit trail is not available to this actor.");
            }
        }

        return await _repository.Query<AuditLogEntry>()
            .AsNoTracking()
            .Where(item => item.EntityId == entityId)
            .OrderBy(item => item.At)
            .Select(item => new AuditLogDto(
                item.Id, item.ActorUserId, item.At, item.Action, item.EntityType, item.EntityId,
                item.Why, item.OldValue, item.NewValue))
            .ToArrayAsync(cancellationToken);
    }

    public async Task<AuditLogPageDto> GetAuditLogsAsync(
        Guid actorUserId,
        int page,
        int pageSize,
        Guid? filterActorId,
        string? action,
        string? entityType,
        Guid? entityId,
        DateTime? fromUtc,
        DateTime? toUtc,
        CancellationToken cancellationToken = default)
    {
        await EnsureActorAsync(actorUserId, cancellationToken, PrivilegedRoles);
        ValidatePage(page, pageSize);
        if (fromUtc is not null && toUtc is not null && fromUtc > toUtc)
        {
            throw new ArgumentException("The audit time range is invalid.");
        }

        var query =
            from entry in _repository.Query<AuditLogEntry>().AsNoTracking()
            join actor in _repository.Query<User>().AsNoTracking() on entry.ActorUserId equals actor.Id
            select new { Entry = entry, Actor = actor };
        if (filterActorId is { } actorFilter)
        {
            query = query.Where(item => item.Entry.ActorUserId == actorFilter);
        }

        if (!string.IsNullOrWhiteSpace(action))
        {
            var actionFilter = action.Trim();
            query = query.Where(item => item.Entry.Action.Contains(actionFilter));
        }

        if (!string.IsNullOrWhiteSpace(entityType))
        {
            var entityTypeFilter = entityType.Trim();
            query = query.Where(item => item.Entry.EntityType == entityTypeFilter);
        }

        if (entityId is { } affectedEntityId)
        {
            query = query.Where(item => item.Entry.EntityId == affectedEntityId);
        }

        if (fromUtc is { } from)
        {
            query = query.Where(item => item.Entry.At >= from);
        }

        if (toUtc is { } to)
        {
            query = query.Where(item => item.Entry.At <= to);
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderByDescending(item => item.Entry.At)
            .ThenBy(item => item.Entry.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(item => new AuditLogListItemDto(
                item.Entry.Id,
                item.Entry.ActorUserId,
                item.Actor.Name,
                item.Entry.At,
                item.Entry.Action,
                item.Entry.EntityType,
                item.Entry.EntityId,
                item.Entry.Why))
            .ToArrayAsync(cancellationToken);
        return new AuditLogPageDto(page, pageSize, totalCount, items);
    }

    private async Task<WalletTransactionDto> MoveHeldFundsAsync(
        Guid holdId,
        Guid actorUserId,
        string reason,
        string finalHoldStatus,
        string ledgerType,
        CancellationToken cancellationToken)
    {
        reason = RequiredText(reason, nameof(reason));
        await EnsureActorAsync(actorUserId, cancellationToken, "System",
            "Admin", "Support", "SupportEmployee");

        // Resolve wallet ID before transaction so WALLETS is always locked before
        // FUNDS_HOLDS and PAYMENTS (canonical cross-table lock order).
        var holdLookup = await _repository.Query<FundsHold>()
            .AsNoTracking()
            .Where(item => item.Id == holdId)
            .Select(item => new { item.WalletId })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("The funds hold does not exist.");

        return await _repository.ExecuteInTransactionAsync(async ct =>
        {
            var wallet = await _repository.LockWalletAsync(holdLookup.WalletId, ct);
            var hold = await _repository.Query<FundsHold>()
                .SingleOrDefaultAsync(item => item.Id == holdId, ct)
                ?? throw new InvalidOperationException("The funds hold does not exist.");
            var payment = await _repository.Query<Payment>()
                .SingleOrDefaultAsync(item => item.Id == hold.PaymentId, ct)
                ?? throw new InvalidOperationException("The payment does not exist.");

            var existingMovement = await _repository.Query<LedgerEntry>()
                .SingleOrDefaultAsync(item => item.HoldId == hold.Id && item.Type == ledgerType, ct);
            if (existingMovement is not null)
            {
                return ToTransactionDto(existingMovement);
            }

            var requiredPaymentState = ledgerType == "RELEASE" ? "Failed" : "Completed";
            if (payment.State != requiredPaymentState)
            {
                throw new InvalidOperationException(
                    $"Funds can only be {finalHoldStatus.ToLowerInvariant()} after the payment is {requiredPaymentState}.");
            }

            if (hold.Status != "ACTIVE")
            {
                throw new InvalidOperationException("The hold is no longer active.");
            }

            var now = DateTime.UtcNow;
            hold.Status = finalHoldStatus;
            var ledger = NewLedgerEntry(
                Guid.NewGuid(), wallet.Id, payment.Id, hold.Id, ledgerType, hold.Amount,
                wallet.Currency, reason, now);
            _repository.Add(ledger);
            AddAudit(actorUserId, ledgerType == "RELEASE" ? "FundsReleased" : "FundsCaptured",
                "FundsHold", hold.Id, reason, "ACTIVE", LedgerDetails(ledger));
            return ToTransactionDto(ledger);
        }, cancellationToken);
    }

    private async Task<WalletTransactionDto> TopUpAsync(
        Guid customerId,
        Guid actorUserId,
        Guid? agentId,
        decimal amount,
        string currencyValue,
        string reasonValue,
        Guid operationId,
        string method,
        CancellationToken cancellationToken)
    {
        ValidateOperation(amount, currencyValue, reasonValue, operationId);
        var allowedRole = agentId.HasValue ? AgentRole : CustomerRole;
        await EnsureActorAsync(actorUserId, cancellationToken, allowedRole);
        if (agentId.HasValue && agentId.Value != actorUserId)
        {
            throw new UnauthorizedAccessException("The agent cash top-up actor must be the authenticated agent.");
        }

        if (!agentId.HasValue && actorUserId != customerId)
        {
            throw new UnauthorizedAccessException("Customers may top up only their own wallet.");
        }

        var wallet = await GetCustomerWalletAsync(customerId, cancellationToken);
        var currency = NormalizeCurrency(currencyValue);
        if (!string.Equals(wallet.Currency, currency, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The top-up currency does not match the wallet currency.");
        }

        if (agentId is { } cashAgentId &&
            !await _repository.Query<Agent>().AnyAsync(item => item.UserId == cashAgentId, cancellationToken))
        {
            throw new InvalidOperationException("The agent does not exist.");
        }

        try
        {
            return await _repository.ExecuteInTransactionAsync(async ct =>
            {
                var lockedWallet = await _repository.LockWalletAsync(wallet.Id, ct);
                var existing = await _repository.Query<LedgerEntry>()
                    .SingleOrDefaultAsync(item => item.Id == operationId, ct);
                if (existing is not null)
                {
                    EnsureSameCredit(existing, lockedWallet.Id, amount, currency, reasonValue, null);
                    var existingTopUp = await _repository.Query<TopUp>()
                        .SingleOrDefaultAsync(item => item.Id == operationId, ct);
                    if (existingTopUp is null || existingTopUp.Method != method ||
                        existingTopUp.AgentId != agentId || existingTopUp.Amount != amount)
                    {
                        throw new IdempotencyConflictException();
                    }

                    return ToTransactionDto(existing);
                }

                var ledger = NewLedgerEntry(
                    operationId, lockedWallet.Id, null, null, "CREDIT", amount, currency, reasonValue);
                var topUp = new TopUp
                {
                    Id = operationId,
                    WalletId = lockedWallet.Id,
                    LedgerEntryId = ledger.Id,
                    AgentId = agentId,
                    Method = method,
                    Amount = amount,
                    CreatedAt = DateTime.UtcNow
                };
                _repository.Add(ledger);
                _repository.Add(topUp);
                AddAudit(actorUserId, "WalletToppedUp", "TopUp", topUp.Id, reasonValue, null,
                    JsonSerializer.Serialize(new { topUp.Method, topUp.Amount, topUp.AgentId, topUp.WalletId }));
                return ToTransactionDto(ledger);
            }, cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
        {
            _repository.ClearTracking();
            var existing = await _repository.Query<LedgerEntry>()
                .AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == operationId, cancellationToken);
            if (existing is null)
            {
                throw;
            }

            EnsureSameCredit(existing, wallet.Id, amount, currency, reasonValue, null);
            var existingTopUp = await _repository.Query<TopUp>()
                .AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == operationId, cancellationToken);
            if (existingTopUp is null || existingTopUp.Method != method ||
                existingTopUp.AgentId != agentId || existingTopUp.Amount != amount)
            {
                throw new IdempotencyConflictException();
            }

            return ToTransactionDto(existing);
        }
    }

    private async Task ValidatePaymentLimitsAsync(
        Customer customer,
        decimal amount,
        DateTime atUtc,
        Guid? excludedPaymentId,
        CancellationToken cancellationToken)
    {
        var level = ParseVerificationLevel(customer.VerificationLevel);
        var rule = await _repository.Query<LimitRule>()
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.VerificationLevel == level.ToString(), cancellationToken)
            ?? throw new InvalidOperationException($"No payment limit rule is configured for {level} accounts.");

        if (amount < rule.MinPayment || amount > rule.MaxPayment)
        {
            throw new PaymentLimitExceededException("single-payment");
        }

        var dayStart = atUtc.Date;
        var dayEnd = dayStart.AddDays(1);
        var dailyTotal = await _repository.Query<Payment>()
            .Where(item => item.CustomerId == customer.UserId &&
                           item.CreatedAt >= dayStart && item.CreatedAt < dayEnd &&
                           item.State != "Rejected" &&
                           item.State != "Failed" &&
                           item.State != "Refunded" &&
                           (excludedPaymentId == null || item.Id != excludedPaymentId.Value))
            .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
        if (dailyTotal + amount > rule.DailyLimit)
        {
            throw new PaymentLimitExceededException("daily");
        }
    }

    private static void ValidatePaymentLimitValues(
        decimal minPayment,
        decimal maxPayment,
        decimal dailyLimit)
    {
        ValidatePaymentLimitAmount(minPayment, nameof(minPayment));
        ValidatePaymentLimitAmount(maxPayment, nameof(maxPayment));
        ValidatePaymentLimitAmount(dailyLimit, nameof(dailyLimit));

        if (minPayment > maxPayment)
        {
            throw new ArgumentException("The minimum payment cannot exceed the maximum payment.");
        }

        if (dailyLimit < minPayment)
        {
            throw new ArgumentException("The daily limit cannot be lower than the minimum payment.");
        }
    }

    private static void ValidatePaymentLimitAmount(decimal amount, string parameterName)
    {
        if (amount < 0m || decimal.Round(amount, 2) != amount)
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                "Payment limits must be nonnegative and have no more than two decimal places.");
        }
    }

    private static PaymentLimitRuleDto ToPaymentLimitRuleDto(LimitRule rule) =>
        new(
            rule.Id,
            Enum.Parse<VerificationLevel>(rule.VerificationLevel, ignoreCase: true),
            rule.MinPayment,
            rule.MaxPayment,
            rule.DailyLimit);

    private async Task<(decimal Available, decimal Held)> CalculateBalancesAsync(
        Guid walletId,
        CancellationToken cancellationToken)
    {
        // Aggregate ledger totals by entry type in the database instead of materializing
        // every historical ledger row in memory, while preserving exact decimal arithmetic.
        var totalsByType = await _repository.Query<LedgerEntry>()
            .AsNoTracking()
            .Where(item => item.WalletId == walletId)
            .GroupBy(item => item.Type)
            .Select(group => new
            {
                Type = group.Key,
                Total = group.Sum(entry => entry.Amount)
            })
            .ToListAsync(cancellationToken);

        var available = 0m;
        var held = 0m;
        foreach (var bucket in totalsByType)
        {
            switch (bucket.Type.ToUpperInvariant())
            {
                case "CREDIT":
                case "REFUND":
                case "COMMISSION":
                    available += bucket.Total;
                    break;
                case "RELEASE":
                    available += bucket.Total;
                    held -= bucket.Total;
                    break;
                case "HOLD":
                    available -= bucket.Total;
                    held += bucket.Total;
                    break;
                case "DEBIT":
                    available -= bucket.Total;
                    break;
                case "CAPTURE":
                    held -= bucket.Total;
                    break;
            }
        }

        return (available, held);
    }

    private async Task<Wallet> GetCustomerWalletAsync(Guid customerId, CancellationToken cancellationToken) =>
        await _repository.Query<Wallet>()
            .SingleOrDefaultAsync(
                item => item.OwnerUserId == customerId && item.OwnerType == "CUSTOMER",
                cancellationToken)
        ?? throw new InvalidOperationException("The customer wallet does not exist.");

    private async Task EnsureAccountCanSpendAsync(Guid customerId, CancellationToken cancellationToken)
    {
        var account = await _repository.Query<Account>()
            .SingleOrDefaultAsync(item => item.CustomerId == customerId, cancellationToken)
            ?? throw new InvalidOperationException("The customer account does not exist.");
        if (await IsBlockedAsync(account, cancellationToken))
        {
            throw new InvalidOperationException("The customer account is blocked.");
        }
    }

    private Task<bool> IsBlockedAsync(Account account, CancellationToken cancellationToken) =>
        AccountBlockRules.IsBlockedAsync(
            _repository.Query<AccountBlock>(),
            account,
            _timeProvider.GetUtcNow().UtcDateTime,
            cancellationToken);

    private async Task EnsureCustomerReadAccessAsync(Guid customerId, CancellationToken cancellationToken)
    {
        var actorId = await RequireAuthenticatedActorAsync(cancellationToken);
        if (actorId != customerId && !IsPrivilegedRole(_actorContext.Role))
        {
            throw new UnauthorizedAccessException("The customer data is not available to this actor.");
        }
    }

    private async Task EnsureActorAsync(
        Guid expectedActorId,
        CancellationToken cancellationToken,
        params string[] allowedRoles)
    {
        var actorId = await RequireAuthenticatedActorAsync(cancellationToken);
        if (actorId != expectedActorId)
        {
            throw new UnauthorizedAccessException("The supplied actor identifier does not match the authenticated actor.");
        }

        var actor = await _repository.Query<User>()
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == actorId, cancellationToken)
            ?? throw new UnauthorizedAccessException("The authenticated actor does not exist.");
        if (!string.Equals(actor.Role, _actorContext.Role, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException("The authenticated actor role is not current.");
        }

        if (!allowedRoles.Contains(actor.Role, StringComparer.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException("The authenticated actor is not authorized for this operation.");
        }

    }

    private async Task<Guid> RequireAuthenticatedActorAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_actorContext.IsAuthenticated || _actorContext.UserId is not { } userId || userId == Guid.Empty)
        {
            throw new UnauthorizedAccessException("An authenticated actor is required.");
        }

        return userId;
    }

    private void AddAudit(
        Guid actorUserId,
        string action,
        string entityType,
        Guid entityId,
        string reason,
        string? oldValue,
        string? newValue)
    {
        var actorType = ActorHasRole("System")
            ? "SYSTEM"
            : "USER";
        _repository.Add(new AuditLogEntry
        {
            Id = Guid.NewGuid(),
            ActorUserId = actorUserId,
            ActorType = actorType,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            Why = reason,
            OldValue = oldValue,
            NewValue = newValue,
            At = DateTime.UtcNow
        });
    }

    private static LedgerEntry NewLedgerEntry(
        Guid id,
        Guid walletId,
        Guid? paymentId,
        Guid? holdId,
        string type,
        decimal amount,
        string currency,
        string reason,
        DateTime? createdAt = null) =>
        new()
        {
            Id = id,
            WalletId = walletId,
            PaymentId = paymentId,
            HoldId = holdId,
            Type = type,
            Amount = amount,
            Currency = currency,
            Reason = reason,
            CreatedAt = createdAt ?? DateTime.UtcNow
        };

    private static WalletTransactionDto ToTransactionDto(LedgerEntry entry) =>
        new(
            entry.Id,
            entry.WalletId,
            ParseLedgerType(entry.Type),
            entry.Amount,
            entry.Currency,
            entry.Reason,
            entry.CreatedAt,
            entry.PaymentId,
            entry.HoldId,
            entry.Id);

    private static FundsHoldDto ToFundsHoldDto(FundsHold hold) =>
        new(hold.Id, hold.PaymentId, hold.Amount, hold.Status, hold.CreatedAt);

    private static RefundRequestDto ToRefundDto(RefundRequest refund, decimal amount) =>
        new(
            refund.Id,
            refund.PaymentId,
            amount,
            Enum.Parse<RefundStatus>(refund.Status, true),
            refund.RequestedBy,
            refund.ApprovedBy,
            refund.DecidedBy,
            refund.DecidedAt,
            refund.Reason);

    private static LedgerEntryType ParseLedgerType(string type) =>
        Enum.TryParse<LedgerEntryType>(type, true, out var parsed)
            ? parsed
            : throw new InvalidOperationException($"Unknown ledger entry type '{type}'.");

    private static VerificationLevel ParseVerificationLevel(string value) =>
        Enum.TryParse<VerificationLevel>(value, true, out var level)
            ? level
            : throw new InvalidOperationException($"Unknown verification level '{value}'.");

    private static void EnsureSameCredit(
        LedgerEntry entry,
        Guid walletId,
        decimal amount,
        string currency,
        string reason,
        Guid? paymentId)
    {
        if (entry.WalletId != walletId ||
            !string.Equals(entry.Type, "CREDIT", StringComparison.OrdinalIgnoreCase) ||
            entry.Amount != amount ||
            !string.Equals(entry.Currency, currency, StringComparison.OrdinalIgnoreCase) ||
            entry.Reason != reason ||
            entry.PaymentId != paymentId)
        {
            throw new IdempotencyConflictException();
        }
    }

    private static string LedgerDetails(LedgerEntry entry) =>
        JsonSerializer.Serialize(new
        {
            entry.Id,
            entry.WalletId,
            entry.PaymentId,
            entry.HoldId,
            entry.Type,
            entry.Amount,
            entry.Currency
        });

    private static string RequiredText(string? value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("A non-empty value is required.", parameterName);
        }

        return value.Trim();
    }

    private static void ValidatePage(int page, int pageSize)
    {
        if (page < 1 || pageSize is < 1 or > 200)
        {
            throw new ArgumentOutOfRangeException(
                nameof(page),
                "Page must be positive and page size must be between 1 and 200.");
        }
    }

    private static string? NormalizeRefundStatus(string? status)
    {
        if (string.IsNullOrWhiteSpace(status))
        {
            return null;
        }

        return Enum.TryParse<RefundStatus>(status.Trim(), true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed.ToString().ToUpperInvariant()
            : throw new ArgumentException(
                "Refund status must be Pending, Approved, or Rejected.",
                nameof(status));
    }

    private static string NormalizeMobileNumber(string? mobileNumber, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(mobileNumber))
        {
            throw new ArgumentException("A mobile number is required.", parameterName);
        }

        var normalized = mobileNumber.Trim();
        if (!MobileNumberPattern.IsMatch(normalized))
        {
            throw new ArgumentException(
                "The mobile number must be a valid international number in E.164 format.",
                parameterName);
        }

        return normalized;
    }

    private static string? NormalizeEmailAddress(string? emailAddress)
    {
        if (string.IsNullOrWhiteSpace(emailAddress))
        {
            return null;
        }

        var normalized = emailAddress.Trim().ToLowerInvariant();
        if (normalized.Length > 320 ||
            !new EmailAddressAttribute().IsValid(normalized))
        {
            throw new ArgumentException(
                "A valid email address of at most 320 characters is required.",
                nameof(emailAddress));
        }

        return normalized;
    }

    private static string NormalizeCurrency(string currency)
    {
        var normalized = RequiredText(currency, nameof(currency)).ToUpperInvariant();
        if (normalized.Length != 3 || normalized.Any(character => character is < 'A' or > 'Z'))
        {
            throw new ArgumentException("Currency must be a three-letter ISO currency code.", nameof(currency));
        }

        if (!string.Equals(normalized, SupportedCurrency, StringComparison.Ordinal))
        {
            throw new ArgumentException($"PayLink supports {SupportedCurrency} only.", nameof(currency));
        }

        return normalized;
    }

    private static void ValidateAmount(decimal amount)
    {
        if (amount <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(amount), "The amount must be greater than zero.");
        }

        if (decimal.Round(amount, 2) != amount)
        {
            throw new ArgumentOutOfRangeException(nameof(amount), "The amount cannot contain fractions smaller than one cent.");
        }
    }

    private static void ValidateOperation(decimal amount, string currency, string reason, Guid operationId)
    {
        ValidateAmount(amount);
        _ = NormalizeCurrency(currency);
        _ = RequiredText(reason, nameof(reason));
        if (operationId == Guid.Empty)
        {
            throw new ArgumentException("An operation identifier is required.", nameof(operationId));
        }
    }

    private static bool IsPrivilegedRole(string? role) =>
        role is not null && PrivilegedRoles.Contains(role, StringComparer.OrdinalIgnoreCase);

    private bool ActorHasRole(string role) =>
        string.Equals(_actorContext.Role, role, StringComparison.OrdinalIgnoreCase);

    private static bool IsUniqueConstraintViolation(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
            {
                return true;
            }
        }

        return false;
    }
}
