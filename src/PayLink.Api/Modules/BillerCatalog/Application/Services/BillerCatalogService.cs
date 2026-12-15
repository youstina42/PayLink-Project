using System.Text.Json;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.BillerCatalog.Application.DTOs;
using PayLink.Api.Modules.BillerCatalog.Application.Exceptions;
using PayLink.Api.Modules.BillerCatalog.Application.Interfaces;
using PayLink.Api.Modules.BillerCatalog.Application.Validators;

namespace PayLink.Api.Modules.BillerCatalog.Application.Services;

public sealed class BillerCatalogService : IBillerCatalogService
{
    private const string AdminRole = "Admin";

    private readonly IBillerCatalogRepository _repository;
    private readonly CustomerInputValidator _customerInputValidator;
    private readonly IAccountsAndWalletActorContext _actorContext;
    private readonly TimeProvider _timeProvider;

    public BillerCatalogService(
        IBillerCatalogRepository repository,
        CustomerInputValidator customerInputValidator,
        IAccountsAndWalletActorContext actorContext,
        TimeProvider? timeProvider = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _customerInputValidator = customerInputValidator ?? throw new ArgumentNullException(nameof(customerInputValidator));
        _actorContext = actorContext ?? throw new ArgumentNullException(nameof(actorContext));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<IReadOnlyList<BillerDto>> GetBillersAsync(
        string? status,
        CancellationToken cancellationToken = default)
    {
        var billers = await _repository.GetBillersAsync(status, cancellationToken);

        return billers.Select(ToDto).ToArray();
    }

    public async Task<IReadOnlyList<BillerDto>> GetAdminBillersAsync(
        string? status = null,
        CancellationToken cancellationToken = default)
    {
        await EnsureAdministratorAsync(cancellationToken);
        var billers = await _repository.GetBillersAsync(status, cancellationToken);

        return billers.Select(ToDto).ToArray();
    }

    public async Task<BillerDto> GetBillerAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var biller = await _repository.GetBillerAsync(id, cancellationToken);
        return biller is null || !IsActive(biller.Status)
            ? throw NotFound("Biller not found.")
            : ToDto(biller);
    }

    public async Task<BillerDto> CreateBillerAsync(
        CreateBillerRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await EnsureAdministratorAsync(cancellationToken);

        if (HasMissingBillerFields(
                request.Code,
                request.Name,
                request.ServiceType,
                request.Protocol,
                request.Status,
                request.AdapterKey))
        {
            throw Validation("All biller fields are required.");
        }

        if (request.Services is null || request.Services.Count == 0)
        {
            throw Validation("At least one service is required.");
        }

        foreach (var initialService in request.Services)
        {
            if (initialService is null)
            {
                throw Validation("Initial services cannot contain null values.");
            }

            ValidateServiceName(initialService.Name);
            ValidateAmounts(initialService.MinAmount, initialService.MaxAmount);
        }

        var code = request.Code.Trim().ToUpperInvariant();
        var name = NormalizeBillerName(request.Name);
        var normalizedName = name;
        var protocol = request.Protocol.Trim().ToUpperInvariant();
        var status = NormalizeBillerStatus(request.Status.Trim());

        ValidateProtocol(protocol);

        if (await _repository.BillerCodeExistsAsync(code, cancellationToken: cancellationToken))
        {
            throw Conflict("Biller code already exists.");
        }

        if (await _repository.BillerNameExistsAsync(
                normalizedName,
                cancellationToken: cancellationToken))
        {
            throw Conflict("Biller name already exists.");
        }

        var biller = new Biller
        {
            Id = Guid.NewGuid(),
            Code = code,
            Name = name,
            ServiceType = request.ServiceType.Trim(),
            Protocol = protocol,
            Status = status,
            AdapterKey = NormalizeAdapterKey(request.AdapterKey)
        };

        _repository.Add(biller);
        var createdServices = new List<BillerService>(request.Services.Count);
        foreach (var initialService in request.Services)
        {
            var createdService = new BillerService
            {
                Id = Guid.NewGuid(),
                BillerId = biller.Id,
                Name = initialService.Name.Trim(),
                MinAmount = initialService.MinAmount,
                MaxAmount = initialService.MaxAmount,
                Status = "Active"
            };
            createdServices.Add(createdService);
            _repository.Add(createdService);
        }

        AddAudit(
            actor,
            "BillerCreated",
            "Biller",
            biller.Id,
            "Administrator created biller.",
            null,
            SerializeBillerWithServices(biller, createdServices));

        try
        {
            await _repository.SaveChangesAsync(cancellationToken);
        }
        catch (BillerNameConflictException)
        {
            throw Conflict("Biller name already exists.");
        }
        catch (BillerCodeConflictException)
        {
            throw Conflict("Biller code already exists.");
        }

        return ToDto(biller);
    }

    public async Task<BillerDto> ReplaceBillerAsync(
        Guid id,
        UpdateBillerRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await EnsureAdministratorAsync(cancellationToken);
        var biller = await GetBillerEntityAsync(id, cancellationToken);

        if (HasMissingBillerFields(
                request.Code,
                request.Name,
                request.ServiceType,
                request.Protocol,
                request.Status,
                request.AdapterKey))
        {
            throw Validation("All biller fields are required.");
        }

        var code = request.Code!.Trim().ToUpperInvariant();
        var name = NormalizeBillerName(request.Name!);
        var protocol = request.Protocol!.Trim().ToUpperInvariant();
        var status = request.Status!.Trim();

        ValidateProtocol(protocol);
        status = NormalizeBillerStatus(status);

        if (await _repository.BillerCodeExistsAsync(code, id, cancellationToken))
        {
            throw Conflict("Another biller already uses this code.");
        }

        if (await _repository.BillerNameExistsAsync(name, id, cancellationToken))
        {
            throw Conflict("Another biller already uses this name.");
        }

        var oldValue = SerializeBiller(biller);
        biller.Code = code;
        biller.Name = name;
        biller.ServiceType = request.ServiceType!.Trim();
        biller.Protocol = protocol;
        biller.Status = status;
        biller.AdapterKey = NormalizeAdapterKey(request.AdapterKey!);

        AddAudit(
            actor,
            "BillerUpdated",
            "Biller",
            biller.Id,
            "Administrator replaced biller configuration.",
            oldValue,
            SerializeBiller(biller));

        try
        {
            await _repository.SaveChangesAsync(cancellationToken);
        }
        catch (BillerNameConflictException)
        {
            throw Conflict("Another biller already uses this name.");
        }
        catch (BillerCodeConflictException)
        {
            throw Conflict("Another biller already uses this code.");
        }

        return ToDto(biller);
    }

    public async Task<BillerDto> PatchBillerAsync(
        Guid id,
        UpdateBillerRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await EnsureAdministratorAsync(cancellationToken);
        var biller = await GetBillerEntityAsync(id, cancellationToken);

        if (request.Code is null &&
            request.Name is null &&
            request.ServiceType is null &&
            request.Protocol is null &&
            request.Status is null &&
            request.AdapterKey is null)
        {
            throw Validation("At least one field must be provided.");
        }

        if (HasBlankProvidedBillerField(
                request.Code,
                request.Name,
                request.ServiceType,
                request.Protocol,
                request.Status,
                request.AdapterKey))
        {
            throw Validation("Provided fields cannot be empty.");
        }

        var code = request.Code?.Trim().ToUpperInvariant();
        var protocol = request.Protocol?.Trim().ToUpperInvariant();
        var status = request.Status?.Trim();

        if (protocol is not null)
        {
            ValidateProtocol(protocol);
        }

        if (status is not null)
        {
            status = NormalizeBillerStatus(status);
        }

        var name = request.Name is null ? null : NormalizeBillerName(request.Name);
        if (name is not null &&
            await _repository.BillerNameExistsAsync(name, id, cancellationToken))
        {
            throw Conflict("Another biller already uses this name.");
        }

        if (code is not null &&
            await _repository.BillerCodeExistsAsync(code, id, cancellationToken))
        {
            throw Conflict("Another biller already uses this code.");
        }

        var oldValue = SerializeBiller(biller);
        var oldStatus = biller.Status;

        if (code is not null)
        {
            biller.Code = code;
        }

        if (name is not null)
        {
            biller.Name = name;
        }

        if (request.ServiceType is not null)
        {
            biller.ServiceType = request.ServiceType.Trim();
        }

        if (protocol is not null)
        {
            biller.Protocol = protocol;
        }

        if (status is not null)
        {
            biller.Status = status;
        }

        if (request.AdapterKey is not null)
        {
            biller.AdapterKey = NormalizeAdapterKey(request.AdapterKey);
        }

        var statusChanged = status is not null &&
            !string.Equals(oldStatus, biller.Status, StringComparison.OrdinalIgnoreCase);
        var onlyStatusRequested = request.Status is not null &&
            request.Code is null &&
            request.Name is null &&
            request.ServiceType is null &&
            request.Protocol is null &&
            request.AdapterKey is null;

        AddAudit(
            actor,
            statusChanged && onlyStatusRequested ? "BillerStatusChanged" : "BillerUpdated",
            "Biller",
            biller.Id,
            statusChanged && onlyStatusRequested
                ? $"Administrator changed biller status to {biller.Status}."
                : "Administrator updated biller configuration.",
            oldValue,
            SerializeBiller(biller));

        try
        {
            await _repository.SaveChangesAsync(cancellationToken);
        }
        catch (BillerNameConflictException)
        {
            throw Conflict("Another biller already uses this name.");
        }
        catch (BillerCodeConflictException)
        {
            throw Conflict("Another biller already uses this code.");
        }

        return ToDto(biller);
    }

    public async Task<BillerServiceDto> CreateBillerServiceAsync(
        Guid billerId,
        CreateBillerServiceRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await EnsureAdministratorAsync(cancellationToken);
        var biller = await GetBillerEntityAsync(billerId, cancellationToken);

        if (!IsActive(biller.Status))
        {
            throw Validation("Cannot add a service to an inactive biller.");
        }

        ValidateServiceName(request.Name);
        ValidateAmounts(request.MinAmount, request.MaxAmount);

        var service = new BillerService
        {
            Id = Guid.NewGuid(),
            BillerId = billerId,
            Name = request.Name.Trim(),
            MinAmount = request.MinAmount,
            MaxAmount = request.MaxAmount,
            Status = "Active"
        };

        _repository.Add(service);
        AddAudit(
            actor,
            "BillerServiceCreated",
            "BillerService",
            service.Id,
            "Administrator created biller service.",
            null,
            SerializeBillerService(service));
        await _repository.SaveChangesAsync(cancellationToken);
        return ToDto(service);
    }

    public async Task<IReadOnlyList<BillerServiceDto>> GetBillerServicesAsync(
        Guid billerId,
        CancellationToken cancellationToken = default)
    {
        var biller = await GetBillerEntityAsync(billerId, cancellationToken);
        if (!IsActive(biller.Status))
        {
            throw NotFound("Biller not found.");
        }

        var services = await _repository.GetBillerServicesAsync(billerId, cancellationToken);

        return services
            .Where(service => IsActive(service.Status))
            .Select(ToDto)
            .ToArray();
    }

    public async Task<BillerServiceDto> GetBillerServiceAsync(
        Guid billerId,
        Guid serviceId,
        CancellationToken cancellationToken = default)
    {
        var biller = await _repository.GetBillerAsync(billerId, cancellationToken);
        if (biller is null || !IsActive(biller.Status))
        {
            throw NotFound("Service not found for this biller.");
        }

        var service = await _repository.GetBillerServiceAsync(billerId, serviceId, cancellationToken);
        return service is null || !IsActive(service.Status)
            ? throw NotFound("Service not found for this biller.")
            : ToDto(service);
    }

    public async Task<BillerServiceDto> UpdateBillerServiceAsync(
        Guid billerId,
        Guid serviceId,
        UpdateBillerServiceRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await EnsureAdministratorAsync(cancellationToken);
        var biller = await GetBillerEntityAsync(billerId, cancellationToken);

        if (!IsActive(biller.Status))
        {
            throw Validation("Cannot update services for an inactive biller.");
        }

        var service = await GetBillerServiceEntityAsync(billerId, serviceId, cancellationToken);
        ValidateServiceName(request.Name);
        ValidateAmounts(request.MinAmount, request.MaxAmount);

        var oldValue = SerializeBillerService(service);
        service.Name = request.Name.Trim();
        service.MinAmount = request.MinAmount;
        service.MaxAmount = request.MaxAmount;

        AddAudit(
            actor,
            "BillerServiceUpdated",
            "BillerService",
            service.Id,
            "Administrator updated biller service.",
            oldValue,
            SerializeBillerService(service));
        await _repository.SaveChangesAsync(cancellationToken);
        return ToDto(service);
    }

    public async Task<BillerServiceDto> UpdateBillerServiceStatusAsync(
        Guid billerId,
        Guid serviceId,
        UpdateBillerServiceStatusRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await EnsureAdministratorAsync(cancellationToken);
        var biller = await GetBillerEntityAsync(billerId, cancellationToken);

        if (!IsActive(biller.Status))
        {
            throw Validation("Cannot update services for an inactive biller.");
        }

        var service = await GetBillerServiceEntityAsync(billerId, serviceId, cancellationToken);

        if (string.IsNullOrWhiteSpace(request.Status))
        {
            throw Validation("Status is required.");
        }

        var status = request.Status.Trim();
        if (!IsActive(status) && !IsInactive(status))
        {
            throw Validation("Status must be Active or Inactive.");
        }

        var oldValue = SerializeBillerService(service);
        service.Status = IsActive(status) ? "Active" : "Inactive";
        AddAudit(
            actor,
            "BillerServiceStatusChanged",
            "BillerService",
            service.Id,
            $"Administrator changed biller service status to {service.Status}.",
            oldValue,
            SerializeBillerService(service));
        await _repository.SaveChangesAsync(cancellationToken);
        return ToDto(service);
    }

    public async Task<RequiredFieldDto> CreateRequiredFieldAsync(
        Guid billerId,
        Guid serviceId,
        CreateRequiredFieldRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await EnsureAdministratorAsync(cancellationToken);
        var biller = await GetBillerEntityAsync(billerId, cancellationToken);

        if (!IsActive(biller.Status))
        {
            throw Validation("Cannot add required fields to an inactive biller.");
        }

        var service = await GetBillerServiceEntityAsync(billerId, serviceId, cancellationToken);

        if (!IsActive(service.Status))
        {
            throw Validation("Cannot add required fields to an inactive service.");
        }

        ValidateRequiredFieldValues(request.Label, request.Type, request.ValidationRule);

        var label = request.Label.Trim();
        if (await _repository.RequiredFieldLabelExistsAsync(serviceId, label, cancellationToken: cancellationToken))
        {
            throw Conflict("A required field with this label already exists for this service.");
        }

        var field = new RequiredField
        {
            Id = Guid.NewGuid(),
            ServiceId = serviceId,
            Label = label,
            Type = request.Type.Trim(),
            ValidationRule = request.ValidationRule.Trim()
        };

        _repository.Add(field);
        AddAudit(
            actor,
            "RequiredFieldCreated",
            "RequiredField",
            field.Id,
            "Administrator created required field.",
            null,
            SerializeRequiredField(field));
        await _repository.SaveChangesAsync(cancellationToken);
        return ToDto(field);
    }

    public async Task<IReadOnlyList<RequiredFieldDto>> GetRequiredFieldsAsync(
        Guid billerId,
        Guid serviceId,
        CancellationToken cancellationToken = default)
    {
        var biller = await GetBillerEntityAsync(billerId, cancellationToken);
        if (!IsActive(biller.Status))
        {
            throw Validation("This biller is currently inactive.");
        }

        var service = await GetBillerServiceEntityAsync(billerId, serviceId, cancellationToken);
        if (!IsActive(service.Status))
        {
            throw Validation("This service is currently inactive.");
        }

        var fields = await _repository.GetRequiredFieldsAsync(serviceId, cancellationToken);
        return fields.Select(ToDto).ToArray();
    }

    public async Task<RequiredFieldDto> UpdateRequiredFieldAsync(
        Guid billerId,
        Guid serviceId,
        Guid fieldId,
        UpdateRequiredFieldRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await EnsureAdministratorAsync(cancellationToken);
        _ = await GetBillerServiceEntityAsync(billerId, serviceId, cancellationToken);
        var field = await _repository.GetRequiredFieldAsync(serviceId, fieldId, cancellationToken);

        if (field is null)
        {
            throw NotFound("Required field not found.");
        }

        ValidateRequiredFieldValues(request.Label, request.Type, request.ValidationRule);
        var label = request.Label.Trim();

        if (await _repository.RequiredFieldLabelExistsAsync(
                serviceId,
                label,
                fieldId,
                cancellationToken))
        {
            throw Conflict("A required field with this label already exists for this service.");
        }

        var oldValue = SerializeRequiredField(field);
        field.Label = label;
        field.Type = request.Type.Trim();
        field.ValidationRule = request.ValidationRule.Trim();

        AddAudit(
            actor,
            "RequiredFieldUpdated",
            "RequiredField",
            field.Id,
            "Administrator updated required field.",
            oldValue,
            SerializeRequiredField(field));
        await _repository.SaveChangesAsync(cancellationToken);
        return ToDto(field);
    }

    public async Task DeleteRequiredFieldAsync(
        Guid billerId,
        Guid serviceId,
        Guid fieldId,
        CancellationToken cancellationToken = default)
    {
        var actor = await EnsureAdministratorAsync(cancellationToken);
        _ = await GetBillerServiceEntityAsync(billerId, serviceId, cancellationToken);
        var field = await _repository.GetRequiredFieldAsync(serviceId, fieldId, cancellationToken);

        if (field is null)
        {
            throw NotFound("Required field not found.");
        }

        var oldValue = SerializeRequiredField(field);
        _repository.Remove(field);
        AddAudit(
            actor,
            "RequiredFieldDeleted",
            "RequiredField",
            field.Id,
            "Administrator deleted required field.",
            oldValue,
            null);
        await _repository.SaveChangesAsync(cancellationToken);
    }

    public async Task<CustomerInputValidationResultDto> ValidateCustomerInputAsync(
        Guid billerId,
        Guid serviceId,
        ValidateCustomerInputRequest request,
        CancellationToken cancellationToken = default)
    {
        var service = await _repository.GetBillerServiceAsync(billerId, serviceId, cancellationToken);
        if (service is null)
        {
            throw NotFound("Service not found for this biller.");
        }

        var biller = await _repository.GetBillerAsync(billerId, cancellationToken);
        if (biller is null)
        {
            throw NotFound("Biller not found.");
        }

        if (!IsActive(biller.Status))
        {
            throw Validation("This biller is currently inactive.");
        }

        if (!IsActive(service.Status))
        {
            throw Validation("This service is currently inactive.");
        }

        if (request.CustomerInputs is null)
        {
            return new CustomerInputValidationResultDto
            {
                IsValid = false,
                Errors = ["CustomerInputs cannot be null."]
            };
        }

        var fields = await _repository.GetRequiredFieldsAsync(serviceId, cancellationToken);
        var errors = _customerInputValidator.Validate(fields.ToList(), request.CustomerInputs);

        return errors.Count > 0
            ? new CustomerInputValidationResultDto
            {
                IsValid = false,
                Errors = errors
            }
            : new CustomerInputValidationResultDto
            {
                IsValid = true,
                Message = "Customer inputs are valid."
            };
    }

    private async Task<Biller> GetBillerEntityAsync(Guid id, CancellationToken cancellationToken)
    {
        var biller = await _repository.GetBillerAsync(id, cancellationToken);
        return biller ?? throw NotFound("Biller not found.");
    }

    private async Task<BillerService> GetBillerServiceEntityAsync(
        Guid billerId,
        Guid serviceId,
        CancellationToken cancellationToken)
    {
        var service = await _repository.GetBillerServiceAsync(billerId, serviceId, cancellationToken);
        return service ?? throw NotFound("Service not found for this biller.");
    }

    private static bool HasMissingBillerFields(
        string? code,
        string? name,
        string? serviceType,
        string? protocol,
        string? status,
        string? adapterKey) =>
        string.IsNullOrWhiteSpace(code) ||
        string.IsNullOrWhiteSpace(name) ||
        string.IsNullOrWhiteSpace(serviceType) ||
        string.IsNullOrWhiteSpace(protocol) ||
        string.IsNullOrWhiteSpace(status) ||
        string.IsNullOrWhiteSpace(adapterKey);

    private static bool HasBlankProvidedBillerField(
        string? code,
        string? name,
        string? serviceType,
        string? protocol,
        string? status,
        string? adapterKey) =>
        (code is not null && string.IsNullOrWhiteSpace(code)) ||
        (name is not null && string.IsNullOrWhiteSpace(name)) ||
        (serviceType is not null && string.IsNullOrWhiteSpace(serviceType)) ||
        (protocol is not null && string.IsNullOrWhiteSpace(protocol)) ||
        (status is not null && string.IsNullOrWhiteSpace(status)) ||
        (adapterKey is not null && string.IsNullOrWhiteSpace(adapterKey));

    private static void ValidateProtocol(string protocol)
    {
        if (protocol is not ("REST" or "SOAP" or "BATCH"))
        {
            throw Validation("Protocol must be REST, SOAP, or BATCH.");
        }
    }

    private static string NormalizeBillerStatus(string status)
    {
        if (IsActive(status))
        {
            return "Active";
        }

        if (IsInactive(status))
        {
            return "Inactive";
        }

        throw Validation("Status must be Active or Inactive.");
    }

    private static bool IsActive(string status) =>
        status.Equals("Active", StringComparison.OrdinalIgnoreCase);

    private static bool IsInactive(string status) =>
        status.Equals("Inactive", StringComparison.OrdinalIgnoreCase);

    private static void ValidateServiceName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw Validation("Service name is required.");
        }
    }

    private static void ValidateAmounts(decimal minAmount, decimal maxAmount)
    {
        if (minAmount < 0 || maxAmount <= 0 || minAmount > maxAmount)
        {
            throw Validation("Invalid minimum or maximum amount.");
        }
    }

    private void ValidateRequiredFieldValues(string label, string type, string validationRule)
    {
        if (string.IsNullOrWhiteSpace(label) ||
            string.IsNullOrWhiteSpace(type) ||
            string.IsNullOrWhiteSpace(validationRule))
        {
            throw Validation("Label, Type, and ValidationRule are required.");
        }

        _customerInputValidator.ValidateRule(validationRule);
    }

    private static BillerDto ToDto(Biller biller) =>
        new()
        {
            Id = biller.Id,
            Code = biller.Code,
            Name = biller.Name,
            ServiceType = biller.ServiceType,
            Protocol = biller.Protocol,
            Status = biller.Status,
            AdapterKey = biller.AdapterKey
        };

    private static BillerServiceDto ToDto(BillerService service) =>
        new()
        {
            Id = service.Id,
            BillerId = service.BillerId,
            Name = service.Name,
            MinAmount = service.MinAmount,
            MaxAmount = service.MaxAmount,
            Status = service.Status
        };

    private static RequiredFieldDto ToDto(RequiredField field) =>
        new()
        {
            Id = field.Id,
            ServiceId = field.ServiceId,
            Label = field.Label,
            Type = field.Type,
            ValidationRule = field.ValidationRule
        };

    private static BillerCatalogException NotFound(string message) =>
        new(BillerCatalogErrorKind.NotFound, message);

    private static BillerCatalogException Validation(string message) =>
        new(BillerCatalogErrorKind.Validation, message);

    private static BillerCatalogException Conflict(string message) =>
        new(BillerCatalogErrorKind.Conflict, message);

    private static string NormalizeBillerName(string name) => name.Trim(' ');

    private static string NormalizeAdapterKey(string adapterKey) =>
        adapterKey.Trim().ToLowerInvariant();

    private async Task<User> EnsureAdministratorAsync(CancellationToken cancellationToken)
    {
        if (!_actorContext.IsAuthenticated ||
            _actorContext.UserId is not { } actorId ||
            actorId == Guid.Empty)
        {
            throw new UnauthorizedAccessException("An authenticated administrator is required.");
        }

        var actor = await _repository.GetUserAsync(actorId, cancellationToken)
            ?? throw new UnauthorizedAccessException("The authenticated administrator does not exist.");

        if (!string.Equals(actor.Role, AdminRole, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(_actorContext.Role, actor.Role, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException("An authenticated administrator is required.");
        }

        return actor;
    }

    private void AddAudit(
        User actor,
        string action,
        string entityType,
        Guid entityId,
        string why,
        string? oldValue,
        string? newValue)
    {
        _repository.Add(new AuditLogEntry
        {
            Id = Guid.NewGuid(),
            ActorUserId = actor.Id,
            ActorType = "USER",
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            Why = why,
            OldValue = oldValue,
            NewValue = newValue,
            At = _timeProvider.GetUtcNow().UtcDateTime
        });
    }

    private static string SerializeBiller(Biller biller) =>
        JsonSerializer.Serialize(new
        {
            biller.Code,
            biller.Name,
            biller.ServiceType,
            biller.Protocol,
            biller.Status,
            biller.AdapterKey
        });

    private static string SerializeBillerWithServices(
        Biller biller,
        IReadOnlyList<BillerService> services) =>
        JsonSerializer.Serialize(new
        {
            biller.Code,
            biller.Name,
            biller.ServiceType,
            biller.Protocol,
            biller.Status,
            biller.AdapterKey,
            Services = services.Select(service => new
            {
                service.Id,
                service.Name,
                service.MinAmount,
                service.MaxAmount,
                service.Status
            })
        });

    private static string SerializeBillerService(BillerService service) =>
        JsonSerializer.Serialize(new
        {
            service.BillerId,
            service.Name,
            service.MinAmount,
            service.MaxAmount,
            service.Status
        });

    private static string SerializeRequiredField(RequiredField field) =>
        JsonSerializer.Serialize(new
        {
            field.ServiceId,
            field.Label,
            field.Type,
            field.ValidationRule
        });
}
