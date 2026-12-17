using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.FeesAndCommissions.Application.Configuration;
using PayLink.Api.Modules.FeesAndCommissions.Application.DTOs;
using PayLink.Api.Modules.FeesAndCommissions.Application.Interfaces;
using PayLink.Api.Modules.FeesAndCommissions.Domain;

namespace PayLink.Api.Modules.FeesAndCommissions.Application.Services;

public sealed class FeesAndCommissionsService : IFeesAndCommissionsService
{
    private const string Currency = "EGP";
    private const string CommissionLedgerType = "COMMISSION";

    private readonly IFeesAndCommissionsRepository _repository;
    private readonly IAccountsAndWalletActorContext _actorContext;
    private readonly IAccountsAndWalletRepository _walletRepository;
    private readonly IReadOnlyDictionary<FeeRuleType, IFeeCalculationStrategy> _strategies;
    private readonly TimeProvider _timeProvider;
    private readonly decimal _agentCommissionRatePercent;

    public FeesAndCommissionsService(
        IFeesAndCommissionsRepository repository,
        IAccountsAndWalletActorContext actorContext,
        IEnumerable<IFeeCalculationStrategy> strategies,
        IAccountsAndWalletRepository walletRepository,
        TimeProvider timeProvider)
        : this(
            repository,
            actorContext,
            strategies,
            walletRepository,
            timeProvider,
            Options.Create(new FeesAndCommissionsOptions()))
    {
    }

    public FeesAndCommissionsService(
        IFeesAndCommissionsRepository repository,
        IAccountsAndWalletActorContext actorContext,
        IEnumerable<IFeeCalculationStrategy> strategies,
        IAccountsAndWalletRepository walletRepository,
        TimeProvider timeProvider,
        IOptions<FeesAndCommissionsOptions> options)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _actorContext = actorContext ?? throw new ArgumentNullException(nameof(actorContext));
        _walletRepository = walletRepository ?? throw new ArgumentNullException(nameof(walletRepository));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        ArgumentNullException.ThrowIfNull(options);
        options.Value.Validate();
        _agentCommissionRatePercent = options.Value.AgentCommissionRatePercent;
        ArgumentNullException.ThrowIfNull(strategies);
        _strategies = strategies.ToDictionary(strategy => strategy.RuleType);
    }

    public async Task<FeeCalculationResult> CalculateFeeAsync(
        FeeCalculationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        FeeConfigurationValidation.ValidatePaymentAmount(request.PaymentAmount);
        var evaluatedAt = _timeProvider.GetUtcNow();
        return await CalculateFeeAtAsync(
            request.ServiceId,
            request.PaymentAmount,
            evaluatedAt,
            cancellationToken);
    }

    public async Task<FeeQuoteResult> CalculateFeeQuoteAsync(
        FeeCalculationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        FeeConfigurationValidation.ValidatePaymentAmount(request.PaymentAmount);
        var quotedAt = _timeProvider.GetUtcNow();
        var calculation = await CalculateFeeAtAsync(
            request.ServiceId,
            request.PaymentAmount,
            quotedAt,
            cancellationToken);
        return new FeeQuoteResult(
            calculation.ServiceId,
            calculation.PaymentAmount,
            calculation.Fee,
            calculation.Currency,
            calculation.FeeRuleId,
            calculation.PromotionId,
            quotedAt.UtcDateTime);
    }

    public async Task<FeeRuleDto> ProvisionFeeRuleIfMissingAsync(
        FeeRuleProvisioningRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var configuration = new FeeRuleConfiguration(
            request.Type, request.Value, request.MinimumFee, request.Tiers);
        ValidateFeeRuleConfiguration(configuration);

        try
        {
            return await _walletRepository.ExecuteInSerializableTransactionAsync(async ct =>
            {
                var actor = await EnsureTrustedProcessingActorAsync(ct);
                await EnsureServiceExistsAsync(request.ServiceId, ct);
                var rules = await _repository.Query<FeeRule>()
                    .Where(rule => rule.ServiceId == request.ServiceId)
                    .ToListAsync(ct);
                if (rules.Count > 1)
                {
                    throw new InvalidOperationException(
                        "The service has multiple fee rules; resolve the configuration before provisioning.");
                }

                if (rules.Count == 1)
                {
                    return ToFeeRuleDto(rules[0]);
                }

                var feeRule = new FeeRule
                {
                    Id = Guid.NewGuid(),
                    ServiceId = request.ServiceId,
                    Type = request.Type.ToString(),
                    Value = request.Value,
                    MinFee = request.MinimumFee,
                    Tiers = request.Tiers
                };
                _repository.Add(feeRule);
                _repository.Add(new AuditLogEntry
                {
                    Id = Guid.NewGuid(),
                    ActorUserId = actor.Id,
                    ActorType = string.Equals(actor.Role, "System", StringComparison.OrdinalIgnoreCase)
                        ? "SYSTEM"
                        : "USER",
                    Action = "FeeRuleProvisioned",
                    EntityType = "FeeRule",
                    EntityId = feeRule.Id,
                    Why = "Initial fee rule provisioned.",
                    OldValue = null,
                    NewValue = SerializeFeeRule(feeRule),
                    At = _timeProvider.GetUtcNow().UtcDateTime
                });
                return ToFeeRuleDto(feeRule);
            }, cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
        {
            _walletRepository.ClearTracking();
            var existing = await _repository.Query<FeeRule>()
                .AsNoTracking()
                .SingleOrDefaultAsync(rule => rule.ServiceId == request.ServiceId, cancellationToken);
            if (existing is not null)
            {
                return ToFeeRuleDto(existing);
            }

            throw;
        }
    }

    public async Task<FeeRuleDto> UpdateFeeRuleAsync(
        UpdateFeeRuleRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var configuration = new FeeRuleConfiguration(
            request.Type, request.Value, request.MinimumFee, request.Tiers);

        return await _walletRepository.ExecuteInTransactionAsync(async ct =>
        {
            var actor = await EnsureAdministratorAsync(request.ActorUserId, ct);
            var reason = RequiredText(request.Reason, nameof(request.Reason));
            ValidateFeeRuleConfiguration(configuration);
            var rule = await _repository.Query<FeeRule>()
                .SingleOrDefaultAsync(item => item.Id == request.FeeRuleId, ct)
                ?? throw new InvalidOperationException("The fee rule does not exist.");
            await EnsureServiceExistsAsync(rule.ServiceId, ct);

            var otherRules = await _repository.Query<FeeRule>()
                .CountAsync(item => item.ServiceId == rule.ServiceId && item.Id != rule.Id, ct);
            if (otherRules != 0)
            {
                throw new InvalidOperationException(
                    "The service has multiple fee rules; resolve the configuration before updating it.");
            }

            var oldValue = SerializeFeeRule(rule);
            rule.Type = request.Type.ToString();
            rule.Value = request.Value;
            rule.MinFee = request.MinimumFee;
            rule.Tiers = request.Tiers;
            var newValue = SerializeFeeRule(rule);
            _repository.Add(new AuditLogEntry
            {
                Id = Guid.NewGuid(),
                ActorUserId = actor.Id,
                ActorType = "USER",
                Action = "FeeRuleUpdated",
                EntityType = "FeeRule",
                EntityId = rule.Id,
                Why = reason,
                OldValue = oldValue,
                NewValue = newValue,
                At = _timeProvider.GetUtcNow().UtcDateTime
            });

            return ToFeeRuleDto(rule);
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<FeeRuleDto>> GetFeeRulesAsync(
        Guid actorUserId,
        CancellationToken cancellationToken = default)
    {
        await EnsureAdministratorAsync(actorUserId, cancellationToken);
        var rules = await _repository.Query<FeeRule>()
            .AsNoTracking()
            .OrderBy(item => item.ServiceId)
            .ThenBy(item => item.Id)
            .ToListAsync(cancellationToken);
        return rules.Select(ToFeeRuleDto).ToArray();
    }

    public async Task<FeeRuleDto?> GetFeeRuleAsync(
        Guid feeRuleId,
        Guid actorUserId,
        CancellationToken cancellationToken = default)
    {
        if (feeRuleId == Guid.Empty)
        {
            throw new ArgumentException("Fee rule ID is required.", nameof(feeRuleId));
        }

        await EnsureAdministratorAsync(actorUserId, cancellationToken);
        var rule = await _repository.Query<FeeRule>()
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == feeRuleId, cancellationToken);
        return rule is null ? null : ToFeeRuleDto(rule);
    }

    public async Task<FeeRuleDto> CreateFeeRuleAsync(
        CreateFeeRuleRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var configuration = new FeeRuleConfiguration(
            request.Type, request.Value, request.MinimumFee, request.Tiers);

        try
        {
            return await _walletRepository.ExecuteInTransactionAsync(async ct =>
            {
                var actor = await EnsureAdministratorAsync(request.ActorUserId, ct);
                var reason = RequiredText(request.Reason, nameof(request.Reason));
                ValidateFeeRuleConfiguration(configuration);
                await GetActiveServiceAsync(request.ServiceId, ct);
                var existingCount = await _repository.Query<FeeRule>()
                    .CountAsync(item => item.ServiceId == request.ServiceId, ct);
                if (existingCount > 0)
                {
                    throw new InvalidOperationException(
                        "A fee rule is already configured for this service.");
                }

                var rule = new FeeRule
                {
                    Id = Guid.NewGuid(),
                    ServiceId = request.ServiceId,
                    Type = request.Type.ToString(),
                    Value = request.Value,
                    MinFee = request.MinimumFee,
                    Tiers = request.Tiers
                };
                _repository.Add(rule);
                _repository.Add(new AuditLogEntry
                {
                    Id = Guid.NewGuid(),
                    ActorUserId = actor.Id,
                    ActorType = "USER",
                    Action = "FeeRuleCreated",
                    EntityType = "FeeRule",
                    EntityId = rule.Id,
                    Why = reason,
                    OldValue = null,
                    NewValue = SerializeFeeRule(rule),
                    At = _timeProvider.GetUtcNow().UtcDateTime
                });
                return ToFeeRuleDto(rule);
            }, cancellationToken);
        }
        catch (DbUpdateException exception) when (IsFeeRuleServiceUniqueConstraintViolation(exception))
        {
            throw new InvalidOperationException(
                "A fee rule is already configured for this service.",
                exception);
        }
    }

    public async Task<IReadOnlyList<PromotionDto>> GetPromotionsAsync(
        Guid actorUserId,
        Guid? billerId = null,
        CancellationToken cancellationToken = default)
    {
        await EnsureAdministratorAsync(actorUserId, cancellationToken);
        if (billerId is { } requestedBillerId)
        {
            await EnsureBillerExistsAsync(requestedBillerId, cancellationToken);
        }

        var promotions = _repository.Query<Promotion>()
            .AsNoTracking();
        if (billerId is { } filterBillerId)
        {
            promotions = promotions.Where(item => item.BillerId == filterBillerId);
        }

        return await promotions
            .OrderBy(item => item.BillerId)
            .ThenBy(item => item.StartDate)
            .ThenBy(item => item.Id)
            .Select(item => new PromotionDto(
                item.Id,
                item.BillerId,
                item.StartDate,
                item.EndDate))
            .ToArrayAsync(cancellationToken);
    }

    public async Task<PromotionDto?> GetPromotionAsync(
        Guid promotionId,
        Guid actorUserId,
        CancellationToken cancellationToken = default)
    {
        if (promotionId == Guid.Empty)
        {
            throw new ArgumentException("Promotion ID is required.", nameof(promotionId));
        }

        await EnsureAdministratorAsync(actorUserId, cancellationToken);
        return await _repository.Query<Promotion>()
            .AsNoTracking()
            .Where(item => item.Id == promotionId)
            .Select(item => new PromotionDto(
                item.Id,
                item.BillerId,
                item.StartDate,
                item.EndDate))
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<PromotionDto> CreatePromotionAsync(
        CreatePromotionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.BillerId == Guid.Empty)
        {
            throw new ArgumentException("Biller ID is required.", nameof(request));
        }

        ValidatePromotionPeriod(request.StartDate, request.EndDate);
        var reason = RequiredText(request.Reason, nameof(request.Reason));

        return await _walletRepository.ExecuteInSerializableTransactionAsync(async ct =>
        {
            var actor = await EnsureAdministratorAsync(request.ActorUserId, ct);
            await EnsureBillerExistsAsync(request.BillerId, ct);
            await EnsurePromotionDoesNotOverlapAsync(
                request.BillerId,
                request.StartDate,
                request.EndDate,
                null,
                ct);

            var promotion = new Promotion
            {
                Id = Guid.NewGuid(),
                BillerId = request.BillerId,
                StartDate = request.StartDate,
                EndDate = request.EndDate
            };
            _repository.Add(promotion);
            AddPromotionAudit(
                actor,
                promotion,
                "PromotionCreated",
                reason,
                null,
                SerializePromotion(promotion));
            return ToPromotionDto(promotion);
        }, cancellationToken);
    }

    public async Task<PromotionDto> UpdatePromotionAsync(
        UpdatePromotionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.PromotionId == Guid.Empty)
        {
            throw new ArgumentException("Promotion ID is required.", nameof(request));
        }

        ValidatePromotionPeriod(request.StartDate, request.EndDate);
        var reason = RequiredText(request.Reason, nameof(request.Reason));

        return await _walletRepository.ExecuteInSerializableTransactionAsync(async ct =>
        {
            var actor = await EnsureAdministratorAsync(request.ActorUserId, ct);
            var promotion = await _repository.Query<Promotion>()
                .SingleOrDefaultAsync(item => item.Id == request.PromotionId, ct)
                ?? throw new InvalidOperationException("The promotion does not exist.");
            await EnsureBillerExistsAsync(promotion.BillerId, ct);
            await EnsurePromotionDoesNotOverlapAsync(
                promotion.BillerId,
                request.StartDate,
                request.EndDate,
                promotion.Id,
                ct);

            var oldValue = SerializePromotion(promotion);
            promotion.StartDate = request.StartDate;
            promotion.EndDate = request.EndDate;
            AddPromotionAudit(
                actor,
                promotion,
                "PromotionUpdated",
                reason,
                oldValue,
                SerializePromotion(promotion));
            return ToPromotionDto(promotion);
        }, cancellationToken);
    }

    public async Task<AgentCommissionResult?> ProcessAgentCommissionAsync(
        Guid paymentId,
        CancellationToken cancellationToken = default)
    {
        if (paymentId == Guid.Empty)
        {
            throw new ArgumentException("Payment ID is required.", nameof(paymentId));
        }

        try
        {
            return await _walletRepository.ExecuteInTransactionAsync(
                ct => ProcessAgentCommissionInTransactionAsync(paymentId, ct),
                cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
        {
            var existing = await ReadCommissionAfterUniqueConflictAsync(paymentId, cancellationToken);
            if (existing is null)
            {
                throw;
            }

            return existing;
        }
    }

    private async Task<AgentCommissionResult?> ProcessAgentCommissionInTransactionAsync(
        Guid paymentId,
        CancellationToken cancellationToken)
    {
        var actor = await EnsureTrustedProcessingActorAsync(cancellationToken);
        var paymentHeader = await _repository.Query<Payment>()
            .AsNoTracking()
            .Where(item => item.Id == paymentId)
            .Select(item => new { item.State, item.AgentId })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("The payment does not exist.");
        if (!string.Equals(paymentHeader.State, "Completed", StringComparison.OrdinalIgnoreCase) ||
            paymentHeader.AgentId is not { } agentId)
        {
            return null;
        }

        var agentExists = await _repository.Query<Agent>()
            .AsNoTracking()
            .AnyAsync(item => item.UserId == agentId, cancellationToken);
        if (!agentExists)
        {
            throw new InvalidOperationException("The payment agent does not exist.");
        }

        var wallet = await _repository.Query<Wallet>()
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OwnerUserId == agentId && item.OwnerType == "AGENT",
                cancellationToken)
            ?? throw new InvalidOperationException("The agent wallet does not exist.");

        // Lock WALLETS before loading the tracked PAYMENT row so concurrent commission
        // calls always observe the latest committed Payment.CommissionAmount and preserve
        // canonical WALLETS -> PAYMENTS lock ordering.
        var lockedWallet = await _walletRepository.LockWalletAsync(wallet.Id, cancellationToken);
        if (!string.Equals(lockedWallet.Currency, Currency, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Agent commission wallets must use EGP.");
        }

        var payment = await _repository.Query<Payment>()
            .SingleOrDefaultAsync(item => item.Id == paymentId, cancellationToken)
            ?? throw new InvalidOperationException("The payment does not exist.");
        if (!string.Equals(payment.State, "Completed", StringComparison.OrdinalIgnoreCase) ||
            payment.AgentId != agentId)
        {
            return null;
        }

        if (payment.Fee < 0m || decimal.Round(payment.Fee, 2) != payment.Fee)
        {
            throw new InvalidOperationException("The persisted payment fee is invalid.");
        }

        var commission = FeeConfigurationValidation.RoundMoney(
            payment.Fee * _agentCommissionRatePercent / 100m);
        var existing = await _repository.Query<AgentCommission>()
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.PaymentId == payment.Id, cancellationToken);
        if (existing is not null)
        {
            return EnsureExistingCommission(existing, payment, agentId);
        }

        if (payment.CommissionAmount != 0m)
        {
            throw new InvalidOperationException(
                "A commission amount exists without its idempotency record; reconcile the payment before retrying.");
        }

        return RecordAgentCommission(payment, agentId, lockedWallet, actor, commission);
    }

    private async Task<AgentCommissionResult?> ReadCommissionAfterUniqueConflictAsync(
        Guid paymentId,
        CancellationToken cancellationToken)
    {
        _walletRepository.ClearTracking();
        var existing = await _repository.Query<AgentCommission>()
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.PaymentId == paymentId, cancellationToken);
        if (existing is null)
        {
            return null;
        }

        var payment = await _repository.Query<Payment>()
            .AsNoTracking()
            .SingleAsync(item => item.Id == paymentId, cancellationToken);
        if (payment.AgentId is not { } agentId)
        {
            throw new InvalidOperationException("The persisted payment is not an agent payment.");
        }

        return EnsureExistingCommission(existing, payment, agentId);
    }

    private AgentCommissionResult RecordAgentCommission(
        Payment payment,
        Guid agentId,
        Wallet wallet,
        User actor,
        decimal commission)
    {
        Guid? ledgerEntryId = null;
        if (commission > 0m)
        {
            var ledgerEntry = new LedgerEntry
            {
                Id = Guid.NewGuid(),
                WalletId = wallet.Id,
                PaymentId = payment.Id,
                Type = CommissionLedgerType,
                Amount = commission,
                Currency = wallet.Currency,
                Reason = $"Agent commission for completed payment {payment.Reference}",
                CreatedAt = _timeProvider.GetUtcNow().UtcDateTime
            };
            ledgerEntryId = ledgerEntry.Id;
            _repository.Add(ledgerEntry);
        }

        payment.CommissionAmount = commission;
        _repository.Add(new AgentCommission
        {
            PaymentId = payment.Id,
            AgentId = agentId,
            LedgerEntryId = ledgerEntryId,
            Amount = commission,
            CreatedAt = _timeProvider.GetUtcNow().UtcDateTime
        });
        _repository.Add(new AuditLogEntry
        {
            Id = Guid.NewGuid(),
            ActorUserId = actor.Id,
            ActorType = string.Equals(actor.Role, "System", StringComparison.OrdinalIgnoreCase)
                ? "SYSTEM"
                : "USER",
            Action = commission > 0m ? "AgentCommissionCredited" : "AgentCommissionRecorded",
            EntityType = commission > 0m ? "LedgerEntry" : "AgentCommission",
            EntityId = ledgerEntryId ?? payment.Id,
            Why = "Commission for a completed agent payment.",
            OldValue = null,
            NewValue = JsonSerializer.Serialize(new
            {
                payment.Id,
                AgentId = agentId,
                Fee = payment.Fee,
                Commission = commission,
                WalletId = wallet.Id,
                LedgerEntryId = ledgerEntryId
            }),
            At = _timeProvider.GetUtcNow().UtcDateTime
        });

        return new AgentCommissionResult(
            payment.Id, agentId, payment.Fee, commission, ledgerEntryId);
    }

    private async Task<FeeCalculationResult> CalculateFeeAtAsync(
        Guid serviceId,
        decimal paymentAmount,
        DateTimeOffset evaluatedAt,
        CancellationToken cancellationToken)
    {
        if (serviceId == Guid.Empty)
        {
            throw new ArgumentException("Service ID is required.", nameof(serviceId));
        }

        var (service, biller) = await GetActiveServiceAsync(serviceId, cancellationToken);
        if (service.MinAmount < 0m || service.MaxAmount < service.MinAmount)
        {
            throw new InvalidOperationException("The biller service has invalid amount limits.");
        }
        if (paymentAmount < service.MinAmount || paymentAmount > service.MaxAmount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(paymentAmount),
                "Payment amount is outside the active biller service limits.");
        }

        var feeRules = await _repository.Query<FeeRule>()
            .AsNoTracking()
            .Where(item => item.ServiceId == serviceId)
            .ToListAsync(cancellationToken);
        if (feeRules.Count == 0)
        {
            throw new InvalidOperationException("No fee rule is configured for the biller service.");
        }

        if (feeRules.Count != 1)
        {
            throw new InvalidOperationException("Multiple fee rules are configured for the biller service.");
        }

        var rule = ToRuleConfiguration(feeRules[0]);
        var normalStrategy = GetStrategy(rule.Type);
        normalStrategy.ValidateConfiguration(rule);

        var today = DateOnly.FromDateTime(evaluatedAt.UtcDateTime);
        var promotion = await GetApplicablePromotionAsync(biller.Id, today, cancellationToken);
        var strategy = promotion is null
            ? normalStrategy
            : GetStrategy(FeeRuleType.Promotional);
        var fee = strategy.Calculate(new FeeCalculationContext(
            paymentAmount,
            rule,
            promotion is not null));
        return new FeeCalculationResult(
            serviceId,
            paymentAmount,
            fee,
            Currency,
            feeRules[0].Id,
            promotion?.Id);
    }

    private async Task EnsureServiceExistsAsync(Guid serviceId, CancellationToken cancellationToken)
    {
        var exists = await _repository.Query<BillerService>()
            .AsNoTracking()
            .Join(
                _repository.Query<Biller>().AsNoTracking(),
                service => service.BillerId,
                biller => biller.Id,
                (service, biller) => service.Id)
            .AnyAsync(id => id == serviceId, cancellationToken);
        if (!exists)
        {
            throw new InvalidOperationException("The biller service or its biller does not exist.");
        }
    }

    private async Task<(BillerService Service, Biller Biller)> GetActiveServiceAsync(
        Guid serviceId,
        CancellationToken cancellationToken)
    {
        var result = await _repository.Query<BillerService>()
            .AsNoTracking()
            .Join(
                _repository.Query<Biller>().AsNoTracking(),
                service => service.BillerId,
                biller => biller.Id,
                (service, biller) => new { Service = service, Biller = biller })
            .SingleOrDefaultAsync(item => item.Service.Id == serviceId, cancellationToken)
            ?? throw new InvalidOperationException("The biller service or its biller does not exist.");
        if (!IsActiveStatus(result.Service.Status) ||
            !IsActiveStatus(result.Biller.Status))
        {
            throw new InvalidOperationException("The biller service or its biller is inactive.");
        }

        return (result.Service, result.Biller);
    }

    private static bool IsActiveStatus(string status) =>
        string.Equals(status, "ACTIVE", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(status, "ENABLED", StringComparison.OrdinalIgnoreCase);

    private async Task<Promotion?> GetApplicablePromotionAsync(
        Guid billerId,
        DateOnly today,
        CancellationToken cancellationToken)
    {
        var promotions = await _repository.Query<Promotion>()
            .AsNoTracking()
            .Where(item => item.BillerId == billerId &&
                           item.StartDate <= today &&
                           item.EndDate >= today)
            .ToListAsync(cancellationToken);
        if (promotions.Count > 1)
        {
            throw new InvalidOperationException(
                "Multiple active promotions are configured for the biller.");
        }

        return promotions.SingleOrDefault();
    }

    private async Task<User> EnsureAdministratorAsync(
        Guid expectedActorId,
        CancellationToken cancellationToken)
    {
        var actorId = RequireAuthenticatedActor();
        if (actorId != expectedActorId)
        {
            throw new UnauthorizedAccessException("The supplied actor ID does not match the authenticated actor.");
        }

        var actor = await _repository.Query<User>()
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == actorId, cancellationToken)
            ?? throw new UnauthorizedAccessException("The authenticated administrator does not exist.");
        if (!string.Equals(actor.Role, "Admin", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(_actorContext.Role, actor.Role, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException("An authenticated administrator is required.");
        }

        return actor;
    }

    private async Task<User> EnsureTrustedProcessingActorAsync(CancellationToken cancellationToken)
    {
        var actorId = RequireAuthenticatedActor();
        var actor = await _repository.Query<User>()
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == actorId, cancellationToken)
            ?? throw new UnauthorizedAccessException("The authenticated processing actor does not exist.");
        if (!string.Equals(actor.Role, _actorContext.Role, StringComparison.OrdinalIgnoreCase) ||
            !(string.Equals(actor.Role, "System", StringComparison.OrdinalIgnoreCase) ||
              string.Equals(actor.Role, "Admin", StringComparison.OrdinalIgnoreCase)))
        {
            throw new UnauthorizedAccessException("A trusted payment-processing actor is required.");
        }

        return actor;
    }

    private Guid RequireAuthenticatedActor()
    {
        if (!_actorContext.IsAuthenticated ||
            _actorContext.UserId is not { } actorId ||
            actorId == Guid.Empty)
        {
            throw new UnauthorizedAccessException("An authenticated actor is required.");
        }

        return actorId;
    }

    private IFeeCalculationStrategy GetStrategy(FeeRuleType type) =>
        _strategies.TryGetValue(type, out var strategy)
            ? strategy
            : throw new InvalidOperationException($"No fee calculation strategy is registered for {type}.");

    private void ValidateFeeRuleConfiguration(FeeRuleConfiguration configuration)
    {
        if (!Enum.IsDefined(configuration.Type) || configuration.Type == FeeRuleType.Promotional)
        {
            throw new ArgumentException("The fee rule type is invalid.", nameof(configuration));
        }

        GetStrategy(configuration.Type).ValidateConfiguration(configuration);
    }

    private static FeeRuleConfiguration ToRuleConfiguration(FeeRule feeRule)
    {
        if (!Enum.TryParse<FeeRuleType>(feeRule.Type, true, out var type) ||
            !Enum.IsDefined(type) ||
            type == FeeRuleType.Promotional)
        {
            throw new InvalidOperationException("The persisted fee rule type is invalid.");
        }

        return new FeeRuleConfiguration(type, feeRule.Value, feeRule.MinFee, feeRule.Tiers);
    }

    private static FeeRuleDto ToFeeRuleDto(FeeRule rule)
    {
        var configuration = ToRuleConfiguration(rule);
        return new FeeRuleDto(
            rule.Id,
            rule.ServiceId,
            configuration.Type,
            rule.Value,
            rule.MinFee,
            rule.Tiers);
    }

    private static string SerializeFeeRule(FeeRule rule) =>
        JsonSerializer.Serialize(new
        {
            rule.Type,
            rule.Value,
            rule.MinFee,
            rule.Tiers
        });

    private static AgentCommissionResult EnsureExistingCommission(
        AgentCommission commission,
        Payment payment,
        Guid agentId)
    {
        if (commission.AgentId != agentId ||
            commission.Amount != payment.CommissionAmount)
        {
            throw new InvalidOperationException(
                "The existing commission record conflicts with the persisted payment.");
        }

        return new AgentCommissionResult(
            payment.Id,
            agentId,
            payment.Fee,
            commission.Amount,
            commission.LedgerEntryId);
    }

    private static string RequiredText(string value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("A non-empty reason is required.", parameterName);
        }

        return value.Trim();
    }

    private async Task EnsureBillerExistsAsync(Guid billerId, CancellationToken cancellationToken)
    {
        if (!await _repository.Query<Biller>()
            .AnyAsync(item => item.Id == billerId, cancellationToken))
        {
            throw new InvalidOperationException("The biller does not exist.");
        }
    }

    private async Task EnsurePromotionDoesNotOverlapAsync(
        Guid billerId,
        DateOnly startDate,
        DateOnly endDate,
        Guid? excludedPromotionId,
        CancellationToken cancellationToken)
    {
        var query = _repository.Query<Promotion>()
            .Where(item => item.BillerId == billerId &&
                           item.StartDate <= endDate &&
                           item.EndDate >= startDate);
        if (excludedPromotionId is { } promotionId)
        {
            query = query.Where(item => item.Id != promotionId);
        }

        if (await query.AnyAsync(cancellationToken))
        {
            throw new InvalidOperationException("The promotion period overlaps an existing promotion.");
        }
    }

    private static void ValidatePromotionPeriod(DateOnly startDate, DateOnly endDate)
    {
        if (startDate == DateOnly.MinValue || endDate == DateOnly.MinValue || endDate < startDate)
        {
            throw new ArgumentException("Promotion dates must be valid and the end date cannot precede the start date.");
        }
    }

    private void AddPromotionAudit(
        User actor,
        Promotion promotion,
        string action,
        string reason,
        string? oldValue,
        string? newValue)
    {
        _repository.Add(new AuditLogEntry
        {
            Id = Guid.NewGuid(),
            ActorUserId = actor.Id,
            ActorType = "USER",
            Action = action,
            EntityType = "Promotion",
            EntityId = promotion.Id,
            Why = reason,
            OldValue = oldValue,
            NewValue = newValue,
            At = _timeProvider.GetUtcNow().UtcDateTime
        });
    }

    private static PromotionDto ToPromotionDto(Promotion promotion) =>
        new(promotion.Id, promotion.BillerId, promotion.StartDate, promotion.EndDate);

    private static string SerializePromotion(Promotion promotion) =>
        JsonSerializer.Serialize(new
        {
            promotion.BillerId,
            promotion.StartDate,
            promotion.EndDate
        });

    private static bool IsUniqueConstraintViolation(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException { Number: 2601 or 2627 })
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsFeeRuleServiceUniqueConstraintViolation(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException { Number: 2601 or 2627 } &&
                current.Message.Contains("IX_FEE_RULES_ServiceId", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
