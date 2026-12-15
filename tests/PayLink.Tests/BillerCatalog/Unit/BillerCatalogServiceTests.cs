using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.BillerCatalog.Application.DTOs;
using PayLink.Api.Modules.BillerCatalog.Application.Exceptions;
using PayLink.Api.Modules.BillerCatalog.Application.Interfaces;
using PayLink.Api.Modules.BillerCatalog.Application.Services;
using PayLink.Api.Modules.BillerCatalog.Application.Validators;
using PayLink.Api.Modules.BillerCatalog.Infrastructure.Persistence;

namespace PayLink.Tests.BillerCatalog.Unit;

public sealed class BillerCatalogServiceTests
{
    [Fact]
    public async Task Get_billers_filters_status_case_insensitively_and_orders_by_name()
    {
        var repository = new FakeBillerCatalogRepository();
        repository.Billers.AddRange(
            CreateBiller("Zulu", "Active"),
            CreateBiller("Alpha", "ACTIVE"),
            CreateBiller("Inactive", "Inactive"));
        var service = CreateService(repository);

        var result = await service.GetBillersAsync(" active ");

        Assert.Equal(["Alpha", "Zulu"], result.Select(biller => biller.Name));
    }

    [Fact]
    public async Task Get_billers_ignores_blank_status_and_returns_empty_for_unknown_status()
    {
        var repository = new FakeBillerCatalogRepository();
        repository.Billers.AddRange(
            CreateBiller("Zulu", "Active"),
            CreateBiller("Alpha", "Active"),
            CreateBiller("Inactive", "Inactive"));
        var service = CreateService(repository);

        foreach (var status in new string?[] { null, "", "   " })
        {
            var results = await service.GetBillersAsync(status);
            Assert.Equal(["Alpha", "Inactive", "Zulu"], results.Select(biller => biller.Name));
        }

        Assert.Empty(await service.GetBillersAsync("Unknown"));
    }

    [Fact]
    public async Task Create_biller_rejects_a_duplicate_name_after_trimming_and_ignoring_case()
    {
        var repository = new FakeBillerCatalogRepository();
        repository.Billers.Add(CreateBiller("  ElectroCo  "));
        var service = CreateService(repository);

        await AssertFailureAsync(
            () => service.CreateBillerAsync(CreateBillerRequest(name: "eLeCtRoCo")),
            BillerCatalogErrorKind.Conflict,
            "Biller name already exists.");
    }

    [Fact]
    public async Task Create_biller_translates_a_save_time_name_conflict()
    {
        var repository = new FakeBillerCatalogRepository
        {
            SaveChangesException = new BillerNameConflictException()
        };
        var service = CreateService(repository);

        await AssertFailureAsync(
            () => service.CreateBillerAsync(CreateBillerRequest(name: "ElectroCo")),
            BillerCatalogErrorKind.Conflict,
            "Biller name already exists.");
    }

    [Fact]
    public async Task Create_biller_trims_only_ordinary_spaces_and_preserves_display_casing()
    {
        var repository = new FakeBillerCatalogRepository();
        var service = CreateService(repository);

        var result = await service.CreateBillerAsync(
            CreateBillerRequest(name: " \tElectroCo\t "));

        Assert.Equal("\tElectroCo\t", result.Name);
        Assert.Equal("\tElectroCo\t", repository.LastNormalizedBillerName);
    }

    [Fact]
    public async Task Replace_biller_rejects_a_duplicate_name_after_trimming_and_ignoring_case()
    {
        var repository = new FakeBillerCatalogRepository();
        repository.Billers.Add(CreateBiller("ElectroCo", code: "ELECTRO"));
        var biller = CreateBiller("AquaCo", code: "AQUA");
        repository.Billers.Add(biller);
        var service = CreateService(repository);

        await AssertFailureAsync(
            () => service.ReplaceBillerAsync(biller.Id, new UpdateBillerRequest
            {
                Code = "AQUA",
                Name = " ELECTROCO ",
                ServiceType = "Utility",
                Protocol = "REST",
                Status = "Active",
                AdapterKey = "test"
            }),
            BillerCatalogErrorKind.Conflict,
            "Another biller already uses this name.");
    }

    [Fact]
    public async Task Replace_biller_translates_a_save_time_name_conflict()
    {
        var repository = new FakeBillerCatalogRepository
        {
            SaveChangesException = new BillerNameConflictException()
        };
        var biller = CreateBiller("AquaCo", code: "AQUA");
        repository.Billers.Add(biller);
        var service = CreateService(repository);

        await AssertFailureAsync(
            () => service.ReplaceBillerAsync(biller.Id, new UpdateBillerRequest
            {
                Code = "AQUA",
                Name = "ElectroCo",
                ServiceType = "Utility",
                Protocol = "REST",
                Status = "Active",
                AdapterKey = "test"
            }),
            BillerCatalogErrorKind.Conflict,
            "Another biller already uses this name.");
    }

    [Fact]
    public async Task Patch_biller_rejects_a_duplicate_name_after_trimming_and_ignoring_case()
    {
        var repository = new FakeBillerCatalogRepository();
        repository.Billers.Add(CreateBiller("ElectroCo", code: "ELECTRO"));
        var biller = CreateBiller("AquaCo", code: "AQUA");
        repository.Billers.Add(biller);
        var service = CreateService(repository);

        await AssertFailureAsync(
            () => service.PatchBillerAsync(biller.Id, new UpdateBillerRequest { Name = " ELECTROCO " }),
            BillerCatalogErrorKind.Conflict,
            "Another biller already uses this name.");
    }

    [Fact]
    public async Task Patch_biller_translates_a_save_time_name_conflict()
    {
        var repository = new FakeBillerCatalogRepository
        {
            SaveChangesException = new BillerNameConflictException()
        };
        var biller = CreateBiller("AquaCo", code: "AQUA");
        repository.Billers.Add(biller);
        var service = CreateService(repository);

        await AssertFailureAsync(
            () => service.PatchBillerAsync(biller.Id, new UpdateBillerRequest { Name = "ElectroCo" }),
            BillerCatalogErrorKind.Conflict,
            "Another biller already uses this name.");
    }

    [Fact]
    public async Task Create_biller_requires_at_least_one_valid_initial_service()
    {
        var repository = new FakeBillerCatalogRepository();
        var service = CreateService(repository);

        await AssertFailureAsync(
            () => service.CreateBillerAsync(CreateBillerRequest(services: [])),
            BillerCatalogErrorKind.Validation,
            "At least one service is required.");

        await AssertFailureAsync(
            () => service.CreateBillerAsync(CreateBillerRequest(services:
            [
                new CreateBillerServiceRequest { Name = "  ", MinAmount = 1m, MaxAmount = 10m }
            ])),
            BillerCatalogErrorKind.Validation,
            "Service name is required.");

        await AssertFailureAsync(
            () => service.CreateBillerAsync(CreateBillerRequest(services:
            [
                new CreateBillerServiceRequest { Name = "Electricity", MinAmount = 1m, MaxAmount = 10m },
                new CreateBillerServiceRequest { Name = "Water", MinAmount = 20m, MaxAmount = 10m }
            ])),
            BillerCatalogErrorKind.Validation,
            "Invalid minimum or maximum amount.");

        Assert.Empty(repository.Billers);
        Assert.Empty(repository.Services);
        Assert.Equal(0, repository.SaveChangesCount);
    }

    [Fact]
    public async Task Create_biller_saves_initial_services_together_and_preserves_name_casing()
    {
        var repository = new FakeBillerCatalogRepository();
        var service = CreateService(repository);

        var result = await service.CreateBillerAsync(CreateBillerRequest(
            name: " eLeCtRoCo ",
            services:
            [
                new CreateBillerServiceRequest { Name = " Electricity ", MinAmount = 1m, MaxAmount = 500m },
                new CreateBillerServiceRequest { Name = " Commercial ", MinAmount = 10m, MaxAmount = 1000m }
            ]));

        Assert.Equal("eLeCtRoCo", result.Name);
        Assert.Single(repository.Billers);
        Assert.Equal(2, repository.Services.Count);
        Assert.All(repository.Services, initialService =>
        {
            Assert.Equal(result.Id, initialService.BillerId);
            Assert.Equal("Active", initialService.Status);
        });
        Assert.Contains(repository.Services, initialService => initialService.Name == "Electricity");
        Assert.Contains(repository.Services, initialService => initialService.Name == "Commercial");
        Assert.Equal(1, repository.SaveChangesCount);
    }

    [Fact]
    public async Task Create_biller_save_failure_leaves_no_persisted_biller_or_initial_services()
    {
        var databaseName = $"BillerCatalogCreateFailure-{Guid.NewGuid():N}";
        var setupOptions = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseInMemoryDatabase(databaseName)
            .Options;
        await using (var setupContext = new PayLinkDbContext(setupOptions))
        {
            setupContext.Users.Add(CreateAdminUser(DefaultAdminUserId));
            await setupContext.SaveChangesAsync();
        }

        var options = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseInMemoryDatabase(databaseName)
            .AddInterceptors(new RejectingSaveChangesInterceptor())
            .Options;

        await using (var dbContext = new PayLinkDbContext(options))
        {
            var repository = new BillerCatalogRepository(dbContext);
            var service = CreateService(repository, DefaultAdminUserId, "Admin");

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateBillerAsync(CreateBillerRequest()));
        }

        var verificationOptions = new DbContextOptionsBuilder<PayLinkDbContext>()
            .UseInMemoryDatabase(databaseName)
            .Options;
        await using var verificationContext = new PayLinkDbContext(verificationOptions);
        Assert.Empty(await verificationContext.Billers.ToListAsync());
        Assert.Empty(await verificationContext.BillerServices.ToListAsync());
        Assert.Empty(await verificationContext.AuditLogEntries.ToListAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" active ")]
    public async Task Get_billers_forwards_status_and_cancellation_token_without_filtering(
        string? status)
    {
        var repository = new FakeBillerCatalogRepository
        {
            ApplyStatusFilter = false
        };
        repository.Billers.AddRange(
            CreateBiller("Zulu", "Active"),
            CreateBiller("Alpha", "Inactive"));
        var service = CreateService(repository);
        using var cancellationTokenSource = new CancellationTokenSource();
        var cancellationToken = cancellationTokenSource.Token;

        var result = await service.GetBillersAsync(status, cancellationToken);

        Assert.Equal(status, repository.LastStatus);
        Assert.Equal(cancellationToken, repository.LastCancellationToken);
        Assert.Equal(["Alpha", "Zulu"], result.Select(biller => biller.Name));
    }

    [Fact]
    public async Task Get_biller_reports_the_existing_not_found_error()
    {
        var service = CreateService(new FakeBillerCatalogRepository());

        await AssertFailureAsync(
            () => service.GetBillerAsync(Guid.NewGuid()),
            BillerCatalogErrorKind.NotFound,
            "Biller not found.");
    }

    [Fact]
    public async Task Create_biller_normalizes_fields_and_defaults_to_active_status()
    {
        var repository = new FakeBillerCatalogRepository();
        var service = CreateService(repository);

        var result = await service.CreateBillerAsync(new CreateBillerRequest
        {
            Code = " water ",
            Name = " Water ",
            ServiceType = " Utility ",
            Protocol = " rest ",
            Status = " active ",
            AdapterKey = " water-adapter ",
            Services =
            [
                new CreateBillerServiceRequest
                {
                    Name = " Electricity ",
                    MinAmount = 1m,
                    MaxAmount = 1000m
                }
            ]
        });

        Assert.Equal("WATER", result.Code);
        Assert.Equal("Water", result.Name);
        Assert.Equal("Utility", result.ServiceType);
        Assert.Equal("REST", result.Protocol);
        Assert.Equal("Active", result.Status);
        Assert.Equal("water-adapter", result.AdapterKey);
        Assert.Single(repository.Billers);
    }

    [Fact]
    public async Task Create_biller_without_status_saves_as_active()
    {
        var repository = new FakeBillerCatalogRepository();
        var service = CreateService(repository);

        var result = await service.CreateBillerAsync(new CreateBillerRequest
        {
            Code = "WATER",
            Name = "Water",
            ServiceType = "Utility",
            Protocol = "REST",
            AdapterKey = "water-adapter",
            Services =
            [
                new CreateBillerServiceRequest
                {
                    Name = "Electricity",
                    MinAmount = 1m,
                    MaxAmount = 1000m
                }
            ]
        });

        Assert.Equal("Active", result.Status);
        Assert.Equal("Active", Assert.Single(repository.Billers).Status);
    }

    [Fact]
    public async Task Create_biller_with_inactive_status_persists_inactive_status()
    {
        var repository = new FakeBillerCatalogRepository();
        var service = CreateService(repository);

        var result = await service.CreateBillerAsync(CreateBillerRequest(status: "Inactive"));

        Assert.Equal("Inactive", result.Status);
        Assert.Equal("Inactive", Assert.Single(repository.Billers).Status);
        Assert.Contains(repository.AuditLogEntries, entry =>
            entry.Action == "BillerCreated" && entry.EntityId == result.Id);
    }

    [Fact]
    public async Task Create_biller_normalizes_adapter_key_to_lowercase_and_writes_audit_entry()
    {
        var repository = new FakeBillerCatalogRepository();
        var service = CreateService(repository);
        var request = CreateBillerRequest(code: "ELEC", name: "ElectroCo");
        request.AdapterKey = "  ElectroCo  ";

        var result = await service.CreateBillerAsync(request);

        Assert.Equal("electroco", result.AdapterKey);
        Assert.Equal("electroco", Assert.Single(repository.Billers).AdapterKey);
        var audit = Assert.Single(repository.AuditLogEntries, entry => entry.Action == "BillerCreated");
        Assert.Equal(DefaultAdminUserId, audit.ActorUserId);
        Assert.Equal("USER", audit.ActorType);
        Assert.Equal(result.Id, audit.EntityId);
    }

    [Fact]
    public async Task Create_replace_and_patch_biller_translate_save_time_code_conflict()
    {
        var createRepo = new FakeBillerCatalogRepository
        {
            SaveChangesException = new BillerCodeConflictException()
        };
        var createService = CreateService(createRepo);

        await AssertFailureAsync(
            () => createService.CreateBillerAsync(CreateBillerRequest(code: "DUP", name: "Duplicate")),
            BillerCatalogErrorKind.Conflict,
            "Biller code already exists.");

        var replaceRepo = new FakeBillerCatalogRepository
        {
            SaveChangesException = new BillerCodeConflictException()
        };
        var existing = CreateBiller("Existing", code: "OLD");
        replaceRepo.Billers.Add(existing);
        var replaceService = CreateService(replaceRepo);

        await AssertFailureAsync(
            () => replaceService.ReplaceBillerAsync(existing.Id, new UpdateBillerRequest
            {
                Code = "NEWCODE",
                Name = "Existing",
                ServiceType = "Utility",
                Protocol = "REST",
                Status = "Active",
                AdapterKey = "electroco"
            }),
            BillerCatalogErrorKind.Conflict,
            "Another biller already uses this code.");

        var patchRepo = new FakeBillerCatalogRepository
        {
            SaveChangesException = new BillerCodeConflictException()
        };
        var existingPatch = CreateBiller("PatchExisting", code: "OLD2");
        patchRepo.Billers.Add(existingPatch);
        var patchService = CreateService(patchRepo);

        await AssertFailureAsync(
            () => patchService.PatchBillerAsync(existingPatch.Id, new UpdateBillerRequest
            {
                Code = "NEWCODE2"
            }),
            BillerCatalogErrorKind.Conflict,
            "Another biller already uses this code.");
    }

    [Fact]
    public async Task Privileged_mutations_and_admin_listing_reject_unauthenticated_non_admin_and_forged_role_actors()
    {
        var repository = new FakeBillerCatalogRepository();
        var customerId = Guid.NewGuid();
        repository.Users.Add(new User
        {
            Id = customerId,
            Name = "Persisted Customer",
            Role = "Customer",
            PasswordHash = "hash",
            CreatedAt = DateTime.UtcNow
        });

        var anonymousService = CreateService(repository, null, null);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            anonymousService.CreateBillerAsync(CreateBillerRequest()));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            anonymousService.GetAdminBillersAsync());

        var customerService = CreateService(repository, customerId, "Customer");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            customerService.CreateBillerAsync(CreateBillerRequest()));

        // Forged Admin role claim for a user whose persisted role is Customer must be rejected.
        var forgedAdminService = CreateService(repository, customerId, "Admin");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            forgedAdminService.CreateBillerAsync(CreateBillerRequest()));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            forgedAdminService.GetAdminBillersAsync());

        Assert.Empty(repository.Billers);
        Assert.Empty(repository.AuditLogEntries);
    }

    [Fact]
    public async Task Customer_queries_hide_inactive_billers_and_services_while_admin_listing_returns_all()
    {
        var repository = new FakeBillerCatalogRepository();
        var activeBiller = CreateBiller("Active Biller", "Active", code: "ACT");
        var inactiveBiller = CreateBiller("Disabled Biller", "Inactive", code: "DIS");
        var activeService = CreateServiceEntity(activeBiller.Id, "Active Service", "Active");
        var inactiveService = CreateServiceEntity(activeBiller.Id, "Disabled Service", "Inactive");
        repository.Billers.AddRange(activeBiller, inactiveBiller);
        repository.Services.AddRange(activeService, inactiveService);
        var service = CreateService(repository);

        await AssertFailureAsync(
            () => service.GetBillerAsync(inactiveBiller.Id),
            BillerCatalogErrorKind.NotFound,
            "Biller not found.");
        await AssertFailureAsync(
            () => service.GetBillerServicesAsync(inactiveBiller.Id),
            BillerCatalogErrorKind.NotFound,
            "Biller not found.");
        await AssertFailureAsync(
            () => service.GetBillerServiceAsync(activeBiller.Id, inactiveService.Id),
            BillerCatalogErrorKind.NotFound,
            "Service not found for this biller.");

        var customerServices = await service.GetBillerServicesAsync(activeBiller.Id);
        Assert.Equal([activeService.Id], customerServices.Select(item => item.Id));

        var adminBillers = await service.GetAdminBillersAsync();
        Assert.Equal(["Active Biller", "Disabled Biller"], adminBillers.Select(item => item.Name));
    }

    [Fact]
    public async Task Create_biller_preserves_required_protocol_and_status_validation()
    {
        var service = CreateService(new FakeBillerCatalogRepository());

        await AssertFailureAsync(
            () => service.CreateBillerAsync(new CreateBillerRequest
            {
                Code = "",
                Name = "Water",
                ServiceType = "Utility",
                Protocol = "REST",
                Status = "Active",
                AdapterKey = "test"
            }),
            BillerCatalogErrorKind.Validation,
            "All biller fields are required.");

        await AssertFailureAsync(
            () => service.CreateBillerAsync(CreateBillerRequest(protocol: "HTTP")),
            BillerCatalogErrorKind.Validation,
            "Protocol must be REST, SOAP, or BATCH.");

        await AssertFailureAsync(
            () => service.CreateBillerAsync(CreateBillerRequest(status: "Paused")),
            BillerCatalogErrorKind.Validation,
            "Status must be Active or Inactive.");
    }

    [Fact]
    public async Task Create_biller_rejects_a_duplicate_normalized_code()
    {
        var repository = new FakeBillerCatalogRepository();
        repository.Billers.Add(CreateBiller("Existing", code: "WATER"));
        var service = CreateService(repository);

        await AssertFailureAsync(
            () => service.CreateBillerAsync(CreateBillerRequest(code: " water ")),
            BillerCatalogErrorKind.Conflict,
            "Biller code already exists.");
    }

    [Fact]
    public async Task Replace_biller_rejects_a_duplicate_code()
    {
        var repository = new FakeBillerCatalogRepository();
        repository.Billers.Add(CreateBiller("First", code: "FIRST"));
        var second = CreateBiller("Second", code: "SECOND");
        repository.Billers.Add(second);
        var service = CreateService(repository);

        await AssertFailureAsync(
            () => service.ReplaceBillerAsync(
                second.Id,
                new UpdateBillerRequest
                {
                    Code = " first ",
                    Name = "Updated",
                    ServiceType = "Utility",
                    Protocol = "REST",
                    Status = "Active",
                    AdapterKey = "test"
                }),
            BillerCatalogErrorKind.Conflict,
            "Another biller already uses this code.");
    }

    [Fact]
    public async Task Replace_biller_requires_all_fields_and_updates_the_complete_resource()
    {
        var repository = new FakeBillerCatalogRepository();
        var existing = CreateBiller("Original", code: "OLD");
        repository.Billers.Add(existing);
        var service = CreateService(repository);

        await AssertFailureAsync(
            () => service.ReplaceBillerAsync(existing.Id, new UpdateBillerRequest
            {
                Name = "Updated"
            }),
            BillerCatalogErrorKind.Validation,
            "All biller fields are required.");

        var result = await service.ReplaceBillerAsync(existing.Id, new UpdateBillerRequest
        {
            Code = " new ",
            Name = " eLeCtRoCo ",
            ServiceType = " Utility ",
            Protocol = " soap ",
            Status = " inactive ",
            AdapterKey = " updated-adapter "
        });

        Assert.Equal("NEW", result.Code);
        Assert.Equal("eLeCtRoCo", result.Name);
        Assert.Equal("Utility", result.ServiceType);
        Assert.Equal("SOAP", result.Protocol);
        Assert.Equal("Inactive", result.Status);
        Assert.Equal("updated-adapter", result.AdapterKey);
    }

    [Fact]
    public async Task Patch_biller_changes_only_supplied_fields_and_rejects_empty_or_blank_values()
    {
        var repository = new FakeBillerCatalogRepository();
        var existing = CreateBiller("Original", code: "ORIGINAL");
        repository.Billers.Add(existing);
        var service = CreateService(repository);

        await AssertFailureAsync(
            () => service.PatchBillerAsync(existing.Id, new UpdateBillerRequest()),
            BillerCatalogErrorKind.Validation,
            "At least one field must be provided.");

        await AssertFailureAsync(
            () => service.PatchBillerAsync(existing.Id, new UpdateBillerRequest { Name = " " }),
            BillerCatalogErrorKind.Validation,
            "Provided fields cannot be empty.");

        var result = await service.PatchBillerAsync(
            existing.Id,
            new UpdateBillerRequest { Name = " eLeCtRoCo " });

        Assert.Equal("eLeCtRoCo", result.Name);
        Assert.Equal("ORIGINAL", result.Code);
        Assert.Equal("REST", result.Protocol);
    }

    [Fact]
    public async Task Patch_biller_rejects_a_duplicate_code()
    {
        var repository = new FakeBillerCatalogRepository();
        repository.Billers.Add(CreateBiller("First", code: "FIRST"));
        var second = CreateBiller("Second", code: "SECOND");
        repository.Billers.Add(second);
        var service = CreateService(repository);

        await AssertFailureAsync(
            () => service.PatchBillerAsync(second.Id, new UpdateBillerRequest { Code = " first " }),
            BillerCatalogErrorKind.Conflict,
            "Another biller already uses this code.");
    }

    [Fact]
    public async Task Create_service_trims_name_and_preserves_amount_and_parent_validation()
    {
        var repository = new FakeBillerCatalogRepository();
        var biller = CreateBiller("Utility");
        repository.Billers.Add(biller);
        var service = CreateService(repository);

        var result = await service.CreateBillerServiceAsync(
            biller.Id,
            new CreateBillerServiceRequest { Name = " Electricity ", MinAmount = 1m, MaxAmount = 100m });

        Assert.Equal("Electricity", result.Name);
        Assert.Equal(1m, result.MinAmount);
        Assert.Equal(100m, result.MaxAmount);
        Assert.Equal("Active", result.Status);

        await AssertFailureAsync(
            () => service.CreateBillerServiceAsync(
                Guid.NewGuid(),
                new CreateBillerServiceRequest { Name = "Electricity", MinAmount = 1m, MaxAmount = 100m }),
            BillerCatalogErrorKind.NotFound,
            "Biller not found.");

        await AssertFailureAsync(
            () => service.CreateBillerServiceAsync(
                biller.Id,
                new CreateBillerServiceRequest { Name = " ", MinAmount = 1m, MaxAmount = 100m }),
            BillerCatalogErrorKind.Validation,
            "Service name is required.");

        await AssertFailureAsync(
            () => service.CreateBillerServiceAsync(
                biller.Id,
                new CreateBillerServiceRequest { Name = "Invalid", MinAmount = 10m, MaxAmount = 5m }),
            BillerCatalogErrorKind.Validation,
            "Invalid minimum or maximum amount.");
    }

    [Fact]
    public async Task Create_service_accepts_zero_minimum_and_equal_amounts_but_rejects_negative_minimum_and_zero_maximum()
    {
        var repository = new FakeBillerCatalogRepository();
        var biller = CreateBiller("Utility");
        repository.Billers.Add(biller);
        var service = CreateService(repository);

        var zeroMinimum = await service.CreateBillerServiceAsync(
            biller.Id,
            new CreateBillerServiceRequest { Name = "Zero minimum", MinAmount = 0m, MaxAmount = 1m });
        var equalAmounts = await service.CreateBillerServiceAsync(
            biller.Id,
            new CreateBillerServiceRequest { Name = "Equal amounts", MinAmount = 5m, MaxAmount = 5m });

        Assert.Equal(0m, zeroMinimum.MinAmount);
        Assert.Equal(1m, zeroMinimum.MaxAmount);
        Assert.Equal(5m, equalAmounts.MinAmount);
        Assert.Equal(5m, equalAmounts.MaxAmount);

        await AssertFailureAsync(
            () => service.CreateBillerServiceAsync(
                biller.Id,
                new CreateBillerServiceRequest { Name = "Negative minimum", MinAmount = -1m, MaxAmount = 1m }),
            BillerCatalogErrorKind.Validation,
            "Invalid minimum or maximum amount.");

        await AssertFailureAsync(
            () => service.CreateBillerServiceAsync(
                biller.Id,
                new CreateBillerServiceRequest { Name = "Zero maximum", MinAmount = 0m, MaxAmount = 0m }),
            BillerCatalogErrorKind.Validation,
            "Invalid minimum or maximum amount.");
    }

    [Fact]
    public async Task Create_service_rejects_an_inactive_biller()
    {
        var repository = new FakeBillerCatalogRepository();
        var biller = CreateBiller("Utility", "Inactive");
        repository.Billers.Add(biller);
        var service = CreateService(repository);

        await AssertFailureAsync(
            () => service.CreateBillerServiceAsync(
                biller.Id,
                new CreateBillerServiceRequest { Name = "Electricity", MinAmount = 1m, MaxAmount = 100m }),
            BillerCatalogErrorKind.Validation,
            "Cannot add a service to an inactive biller.");
    }

    [Fact]
    public async Task Get_services_orders_results_and_requires_the_biller_to_exist()
    {
        var repository = new FakeBillerCatalogRepository();
        var biller = CreateBiller("Utility");
        repository.Billers.Add(biller);
        repository.Services.AddRange(
            CreateServiceEntity(biller.Id, "Zulu"),
            CreateServiceEntity(biller.Id, "Alpha"));
        var service = CreateService(repository);

        var results = await service.GetBillerServicesAsync(biller.Id);

        Assert.Equal(["Alpha", "Zulu"], results.Select(item => item.Name));

        await AssertFailureAsync(
            () => service.GetBillerServicesAsync(Guid.NewGuid()),
            BillerCatalogErrorKind.NotFound,
            "Biller not found.");
    }

    [Fact]
    public async Task Get_service_requires_the_service_to_belong_to_the_requested_biller()
    {
        var repository = new FakeBillerCatalogRepository();
        var biller = CreateBiller("Utility");
        var otherBiller = CreateBiller("Other");
        var serviceEntity = CreateServiceEntity(biller.Id, "Electricity");
        repository.Billers.AddRange(biller, otherBiller);
        repository.Services.Add(serviceEntity);
        var service = CreateService(repository);

        await AssertFailureAsync(
            () => service.GetBillerServiceAsync(otherBiller.Id, serviceEntity.Id),
            BillerCatalogErrorKind.NotFound,
            "Service not found for this biller.");
    }

    [Fact]
    public async Task Update_service_validates_parent_name_amounts_and_scoping()
    {
        var repository = new FakeBillerCatalogRepository();
        var biller = CreateBiller("Utility");
        var serviceEntity = CreateServiceEntity(biller.Id, "Old name");
        repository.Billers.Add(biller);
        repository.Services.Add(serviceEntity);
        var service = CreateService(repository);

        var result = await service.UpdateBillerServiceAsync(
            biller.Id,
            serviceEntity.Id,
            new UpdateBillerServiceRequest { Name = " New name ", MinAmount = 5m, MaxAmount = 250m });

        Assert.Equal("New name", result.Name);
        Assert.Equal(5m, result.MinAmount);
        Assert.Equal(250m, result.MaxAmount);

        await AssertFailureAsync(
            () => service.UpdateBillerServiceAsync(
                biller.Id,
                serviceEntity.Id,
                new UpdateBillerServiceRequest { Name = " ", MinAmount = 1m, MaxAmount = 10m }),
            BillerCatalogErrorKind.Validation,
            "Service name is required.");

        await AssertFailureAsync(
            () => service.UpdateBillerServiceAsync(
                biller.Id,
                serviceEntity.Id,
                new UpdateBillerServiceRequest { Name = "Invalid", MinAmount = 10m, MaxAmount = 5m }),
            BillerCatalogErrorKind.Validation,
            "Invalid minimum or maximum amount.");

        await AssertFailureAsync(
            () => service.UpdateBillerServiceAsync(
                Guid.NewGuid(),
                serviceEntity.Id,
                new UpdateBillerServiceRequest { Name = "Updated", MinAmount = 1m, MaxAmount = 10m }),
            BillerCatalogErrorKind.NotFound,
            "Biller not found.");
    }

    [Fact]
    public async Task Update_service_rejects_a_service_belonging_to_another_existing_biller()
    {
        var repository = new FakeBillerCatalogRepository();
        var requestedBiller = CreateBiller("Requested");
        var owningBiller = CreateBiller("Owner");
        var serviceEntity = CreateServiceEntity(owningBiller.Id, "Electricity");
        repository.Billers.AddRange(requestedBiller, owningBiller);
        repository.Services.Add(serviceEntity);
        var service = CreateService(repository);

        await AssertFailureAsync(
            () => service.UpdateBillerServiceAsync(
                requestedBiller.Id,
                serviceEntity.Id,
                new UpdateBillerServiceRequest { Name = "Updated", MinAmount = 1m, MaxAmount = 10m }),
            BillerCatalogErrorKind.NotFound,
            "Service not found for this biller.");
    }

    [Fact]
    public async Task Update_service_reports_a_missing_service_under_an_active_biller()
    {
        var repository = new FakeBillerCatalogRepository();
        var biller = CreateBiller("Utility");
        repository.Billers.Add(biller);
        var service = CreateService(repository);

        await AssertFailureAsync(
            () => service.UpdateBillerServiceAsync(
                biller.Id,
                Guid.NewGuid(),
                new UpdateBillerServiceRequest { Name = "Updated", MinAmount = 1m, MaxAmount = 10m }),
            BillerCatalogErrorKind.NotFound,
            "Service not found for this biller.");
    }

    [Fact]
    public async Task Update_service_accepts_zero_minimum_and_equal_amounts_but_rejects_negative_minimum_and_zero_maximum()
    {
        var repository = new FakeBillerCatalogRepository();
        var biller = CreateBiller("Utility");
        var serviceEntity = CreateServiceEntity(biller.Id, "Electricity");
        repository.Billers.Add(biller);
        repository.Services.Add(serviceEntity);
        var service = CreateService(repository);

        var zeroMinimum = await service.UpdateBillerServiceAsync(
            biller.Id,
            serviceEntity.Id,
            new UpdateBillerServiceRequest { Name = "Electricity", MinAmount = 0m, MaxAmount = 1m });
        var equalAmounts = await service.UpdateBillerServiceAsync(
            biller.Id,
            serviceEntity.Id,
            new UpdateBillerServiceRequest { Name = "Electricity", MinAmount = 5m, MaxAmount = 5m });

        Assert.Equal(0m, zeroMinimum.MinAmount);
        Assert.Equal(1m, zeroMinimum.MaxAmount);
        Assert.Equal(5m, equalAmounts.MinAmount);
        Assert.Equal(5m, equalAmounts.MaxAmount);

        await AssertFailureAsync(
            () => service.UpdateBillerServiceAsync(
                biller.Id,
                serviceEntity.Id,
                new UpdateBillerServiceRequest { Name = "Electricity", MinAmount = -1m, MaxAmount = 1m }),
            BillerCatalogErrorKind.Validation,
            "Invalid minimum or maximum amount.");

        await AssertFailureAsync(
            () => service.UpdateBillerServiceAsync(
                biller.Id,
                serviceEntity.Id,
                new UpdateBillerServiceRequest { Name = "Electricity", MinAmount = 0m, MaxAmount = 0m }),
            BillerCatalogErrorKind.Validation,
            "Invalid minimum or maximum amount.");
    }

    [Fact]
    public async Task Update_service_rejects_inactive_billers_and_missing_scoped_services()
    {
        var repository = new FakeBillerCatalogRepository();
        var inactiveBiller = CreateBiller("Inactive", "Inactive");
        var serviceEntity = CreateServiceEntity(inactiveBiller.Id, "Electricity");
        repository.Billers.Add(inactiveBiller);
        repository.Services.Add(serviceEntity);
        var service = CreateService(repository);

        await AssertFailureAsync(
            () => service.UpdateBillerServiceAsync(
                inactiveBiller.Id,
                serviceEntity.Id,
                new UpdateBillerServiceRequest { Name = "Updated", MinAmount = 1m, MaxAmount = 10m }),
            BillerCatalogErrorKind.Validation,
            "Cannot update services for an inactive biller.");

        await AssertFailureAsync(
            () => service.UpdateBillerServiceAsync(
                inactiveBiller.Id,
                Guid.NewGuid(),
                new UpdateBillerServiceRequest { Name = "Updated", MinAmount = 1m, MaxAmount = 10m }),
            BillerCatalogErrorKind.Validation,
            "Cannot update services for an inactive biller.");
    }

    [Fact]
    public async Task Update_service_status_normalizes_allowed_values_and_rejects_invalid_status()
    {
        var repository = new FakeBillerCatalogRepository();
        var biller = CreateBiller("Utility");
        var serviceEntity = CreateServiceEntity(biller.Id, "Electricity");
        repository.Billers.Add(biller);
        repository.Services.Add(serviceEntity);
        var service = CreateService(repository);

        var result = await service.UpdateBillerServiceStatusAsync(
            biller.Id,
            serviceEntity.Id,
            new UpdateBillerServiceStatusRequest { Status = " inactive " });

        Assert.Equal("Inactive", result.Status);

        await AssertFailureAsync(
            () => service.UpdateBillerServiceStatusAsync(
                biller.Id,
                serviceEntity.Id,
                new UpdateBillerServiceStatusRequest { Status = "Paused" }),
            BillerCatalogErrorKind.Validation,
            "Status must be Active or Inactive.");

        await AssertFailureAsync(
            () => service.UpdateBillerServiceStatusAsync(
                biller.Id,
                serviceEntity.Id,
                new UpdateBillerServiceStatusRequest { Status = " " }),
            BillerCatalogErrorKind.Validation,
            "Status is required.");
    }

    [Fact]
    public async Task Update_service_status_reports_a_missing_service()
    {
        var repository = new FakeBillerCatalogRepository();
        var biller = CreateBiller("Utility");
        repository.Billers.Add(biller);
        var service = CreateService(repository);

        await AssertFailureAsync(
            () => service.UpdateBillerServiceStatusAsync(
                biller.Id,
                Guid.NewGuid(),
                new UpdateBillerServiceStatusRequest { Status = "Inactive" }),
            BillerCatalogErrorKind.NotFound,
            "Service not found for this biller.");
    }

    [Fact]
    public async Task Create_required_field_trims_values_and_rejects_duplicate_labels()
    {
        var repository = new FakeBillerCatalogRepository();
        var biller = CreateBiller("Utility");
        var serviceEntity = CreateServiceEntity(biller.Id, "Electricity");
        repository.Billers.Add(biller);
        repository.Services.Add(serviceEntity);
        var service = CreateService(repository);

        var result = await service.CreateRequiredFieldAsync(
            biller.Id,
            serviceEntity.Id,
            new CreateRequiredFieldRequest
            {
                Label = " Account ",
                Type = " Number ",
                ValidationRule = " Required "
            });

        Assert.Equal("Account", result.Label);
        Assert.Equal("Number", result.Type);
        Assert.Equal("Required", result.ValidationRule);

        await AssertFailureAsync(
            () => service.CreateRequiredFieldAsync(
                biller.Id,
                serviceEntity.Id,
                new CreateRequiredFieldRequest
                {
                    Label = "ACCOUNT",
                    Type = "Text",
                    ValidationRule = "Required"
                }),
            BillerCatalogErrorKind.Conflict,
            "A required field with this label already exists for this service.");
    }

    [Fact]
    public async Task Create_required_field_requires_an_active_biller_and_service()
    {
        var repository = new FakeBillerCatalogRepository();
        var inactiveBiller = CreateBiller("Inactive", "Inactive");
        var serviceForInactiveBiller = CreateServiceEntity(inactiveBiller.Id, "Electricity");
        var activeBiller = CreateBiller("Active");
        var inactiveService = CreateServiceEntity(activeBiller.Id, "Water", "Inactive");
        repository.Billers.AddRange(inactiveBiller, activeBiller);
        repository.Services.AddRange(serviceForInactiveBiller, inactiveService);
        var service = CreateService(repository);
        var request = new CreateRequiredFieldRequest
        {
            Label = "Account",
            Type = "Text",
            ValidationRule = "Required"
        };

        await AssertFailureAsync(
            () => service.CreateRequiredFieldAsync(
                inactiveBiller.Id,
                serviceForInactiveBiller.Id,
                request),
            BillerCatalogErrorKind.Validation,
            "Cannot add required fields to an inactive biller.");

        await AssertFailureAsync(
            () => service.CreateRequiredFieldAsync(
                activeBiller.Id,
                inactiveService.Id,
                request),
            BillerCatalogErrorKind.Validation,
            "Cannot add required fields to an inactive service.");

        await AssertFailureAsync(
            () => service.CreateRequiredFieldAsync(
                activeBiller.Id,
                Guid.NewGuid(),
                request),
            BillerCatalogErrorKind.NotFound,
            "Service not found for this biller.");
    }

    [Fact]
    public async Task Create_required_field_requires_all_values_for_an_active_service()
    {
        var repository = new FakeBillerCatalogRepository();
        var biller = CreateBiller("Active");
        var serviceEntity = CreateServiceEntity(biller.Id, "Water");
        repository.Billers.Add(biller);
        repository.Services.Add(serviceEntity);
        var service = CreateService(repository);

        await AssertFailureAsync(
            () => service.CreateRequiredFieldAsync(
                biller.Id,
                serviceEntity.Id,
                new CreateRequiredFieldRequest()),
            BillerCatalogErrorKind.Validation,
            "Label, Type, and ValidationRule are required.");
    }

    [Fact]
    public async Task Create_and_update_required_field_reject_malformed_validation_rules()
    {
        var repository = new FakeBillerCatalogRepository();
        var biller = CreateBiller("Utility");
        var serviceEntity = CreateServiceEntity(biller.Id, "Electricity");
        var existingField = CreateRequiredField(serviceEntity.Id, "Account");
        repository.Billers.Add(biller);
        repository.Services.Add(serviceEntity);
        repository.RequiredFields.Add(existingField);
        var service = CreateService(repository);

        await AssertFailureAsync(
            () => service.CreateRequiredFieldAsync(
                biller.Id,
                serviceEntity.Id,
                new CreateRequiredFieldRequest
                {
                    Label = "Customer number",
                    Type = "Number",
                    ValidationRule = "exactly 2147483648 digits"
                }),
            BillerCatalogErrorKind.Validation,
            "ValidationRule contains an unsupported or malformed rule.");

        await AssertFailureAsync(
            () => service.UpdateRequiredFieldAsync(
                biller.Id,
                serviceEntity.Id,
                existingField.Id,
                new UpdateRequiredFieldRequest
                {
                    Label = "Account",
                    Type = "Text",
                    ValidationRule = "minimum length -1"
                }),
            BillerCatalogErrorKind.Validation,
            "ValidationRule contains an unsupported or malformed rule.");
    }

    [Fact]
    public async Task Get_required_fields_scopes_the_service_to_the_biller()
    {
        var repository = new FakeBillerCatalogRepository();
        var biller = CreateBiller("Utility");
        var otherBiller = CreateBiller("Other");
        var serviceEntity = CreateServiceEntity(biller.Id, "Electricity");
        var field = CreateRequiredField(serviceEntity.Id, "Account");
        repository.Billers.AddRange(biller, otherBiller);
        repository.Services.Add(serviceEntity);
        repository.RequiredFields.Add(field);
        var service = CreateService(repository);

        var results = await service.GetRequiredFieldsAsync(biller.Id, serviceEntity.Id);

        Assert.Single(results);
        Assert.Equal("Account", results[0].Label);

        await AssertFailureAsync(
            () => service.GetRequiredFieldsAsync(otherBiller.Id, serviceEntity.Id),
            BillerCatalogErrorKind.NotFound,
            "Service not found for this biller.");
    }

    [Fact]
    public async Task Get_required_fields_rejects_inactive_billers_and_services()
    {
        var repository = new FakeBillerCatalogRepository();
        var inactiveBiller = CreateBiller("Inactive", "Inactive");
        var serviceForInactiveBiller = CreateServiceEntity(inactiveBiller.Id, "Electricity");
        var activeBiller = CreateBiller("Active");
        var inactiveService = CreateServiceEntity(activeBiller.Id, "Water", "Inactive");
        repository.Billers.AddRange(inactiveBiller, activeBiller);
        repository.Services.AddRange(serviceForInactiveBiller, inactiveService);
        var service = CreateService(repository);

        await AssertFailureAsync(
            () => service.GetRequiredFieldsAsync(inactiveBiller.Id, serviceForInactiveBiller.Id),
            BillerCatalogErrorKind.Validation,
            "This biller is currently inactive.");

        await AssertFailureAsync(
            () => service.GetRequiredFieldsAsync(activeBiller.Id, inactiveService.Id),
            BillerCatalogErrorKind.Validation,
            "This service is currently inactive.");
    }

    [Fact]
    public async Task Update_required_field_updates_values_and_rejects_duplicate_labels()
    {
        var repository = new FakeBillerCatalogRepository();
        var biller = CreateBiller("Utility");
        var serviceEntity = CreateServiceEntity(biller.Id, "Electricity");
        var field = CreateRequiredField(serviceEntity.Id, "Account");
        var otherField = CreateRequiredField(serviceEntity.Id, "Customer name");
        repository.Billers.Add(biller);
        repository.Services.Add(serviceEntity);
        repository.RequiredFields.AddRange(field, otherField);
        var service = CreateService(repository);

        var result = await service.UpdateRequiredFieldAsync(
            biller.Id,
            serviceEntity.Id,
            field.Id,
            new UpdateRequiredFieldRequest
            {
                Label = " New account ",
                Type = " Number ",
                ValidationRule = " Required "
            });

        Assert.Equal("New account", result.Label);
        Assert.Equal("Number", result.Type);
        Assert.Equal("Required", result.ValidationRule);

        await AssertFailureAsync(
            () => service.UpdateRequiredFieldAsync(
                biller.Id,
                serviceEntity.Id,
                field.Id,
                new UpdateRequiredFieldRequest
                {
                    Label = otherField.Label,
                    Type = "Text",
                    ValidationRule = "Required"
                }),
            BillerCatalogErrorKind.Conflict,
            "A required field with this label already exists for this service.");

        await AssertFailureAsync(
            () => service.UpdateRequiredFieldAsync(
                biller.Id,
                serviceEntity.Id,
                field.Id,
                new UpdateRequiredFieldRequest()),
            BillerCatalogErrorKind.Validation,
            "Label, Type, and ValidationRule are required.");
    }

    [Fact]
    public async Task Update_required_field_reports_missing_parent_or_field()
    {
        var repository = new FakeBillerCatalogRepository();
        var biller = CreateBiller("Utility");
        var serviceEntity = CreateServiceEntity(biller.Id, "Electricity");
        repository.Billers.Add(biller);
        repository.Services.Add(serviceEntity);
        var service = CreateService(repository);
        var request = new UpdateRequiredFieldRequest
        {
            Label = "Account",
            Type = "Text",
            ValidationRule = "Required"
        };

        await AssertFailureAsync(
            () => service.UpdateRequiredFieldAsync(
                biller.Id,
                Guid.NewGuid(),
                Guid.NewGuid(),
                request),
            BillerCatalogErrorKind.NotFound,
            "Service not found for this biller.");

        await AssertFailureAsync(
            () => service.UpdateRequiredFieldAsync(
                biller.Id,
                serviceEntity.Id,
                Guid.NewGuid(),
                request),
            BillerCatalogErrorKind.NotFound,
            "Required field not found.");
    }

    [Fact]
    public async Task Delete_required_field_removes_the_scoped_field()
    {
        var repository = new FakeBillerCatalogRepository();
        var biller = CreateBiller("Utility");
        var serviceEntity = CreateServiceEntity(biller.Id, "Electricity");
        var field = CreateRequiredField(serviceEntity.Id, "Account");
        repository.Billers.Add(biller);
        repository.Services.Add(serviceEntity);
        repository.RequiredFields.Add(field);
        var service = CreateService(repository);

        await service.DeleteRequiredFieldAsync(biller.Id, serviceEntity.Id, field.Id);

        Assert.Empty(repository.RequiredFields);
        Assert.Equal(1, repository.SaveChangesCount);

        await AssertFailureAsync(
            () => service.DeleteRequiredFieldAsync(biller.Id, serviceEntity.Id, field.Id),
            BillerCatalogErrorKind.NotFound,
            "Required field not found.");
    }

    [Fact]
    public async Task Delete_required_field_reports_a_missing_service()
    {
        var service = CreateService(new FakeBillerCatalogRepository());

        await AssertFailureAsync(
            () => service.DeleteRequiredFieldAsync(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()),
            BillerCatalogErrorKind.NotFound,
            "Service not found for this biller.");
    }

    [Fact]
    public async Task Validate_customer_input_returns_validation_errors_and_success_result()
    {
        var repository = new FakeBillerCatalogRepository();
        var biller = CreateBiller("Utility");
        var serviceEntity = CreateServiceEntity(biller.Id, "Electricity");
        repository.Billers.Add(biller);
        repository.Services.Add(serviceEntity);
        repository.RequiredFields.Add(
            CreateRequiredField(serviceEntity.Id, "Account", "Number", "Required Digits only exactly 4 digits"));
        var service = CreateService(repository);

        var invalid = await service.ValidateCustomerInputAsync(
            biller.Id,
            serviceEntity.Id,
            new ValidateCustomerInputRequest
            {
                CustomerInputs = new Dictionary<string, string>()
            });

        Assert.False(invalid.IsValid);
        Assert.Equal(["Account is required."], invalid.Errors);

        var valid = await service.ValidateCustomerInputAsync(
            biller.Id,
            serviceEntity.Id,
            new ValidateCustomerInputRequest
            {
                CustomerInputs = new Dictionary<string, string> { ["Account"] = "1234" }
            });

        Assert.True(valid.IsValid);
        Assert.Empty(valid.Errors);
    }

    [Fact]
    public async Task Validate_customer_input_preserves_missing_and_inactive_resource_errors()
    {
        var repository = new FakeBillerCatalogRepository();
        var inactiveBiller = CreateBiller("Inactive", "Inactive");
        var inactiveBillerService = CreateServiceEntity(inactiveBiller.Id, "Electricity");
        var activeBiller = CreateBiller("Active");
        var inactiveService = CreateServiceEntity(activeBiller.Id, "Water", "Inactive");
        repository.Billers.AddRange(inactiveBiller, activeBiller);
        repository.Services.AddRange(inactiveBillerService, inactiveService);
        var service = CreateService(repository);
        var request = new ValidateCustomerInputRequest
        {
            CustomerInputs = new Dictionary<string, string>()
        };

        await AssertFailureAsync(
            () => service.ValidateCustomerInputAsync(Guid.NewGuid(), Guid.NewGuid(), request),
            BillerCatalogErrorKind.NotFound,
            "Service not found for this biller.");

        await AssertFailureAsync(
            () => service.ValidateCustomerInputAsync(
                inactiveBiller.Id,
                inactiveBillerService.Id,
                request),
            BillerCatalogErrorKind.Validation,
            "This biller is currently inactive.");

        await AssertFailureAsync(
            () => service.ValidateCustomerInputAsync(
                activeBiller.Id,
                inactiveService.Id,
                request),
            BillerCatalogErrorKind.Validation,
            "This service is currently inactive.");
    }

    [Fact]
    public async Task Validate_customer_input_reports_null_customer_inputs_as_the_existing_error()
    {
        var repository = new FakeBillerCatalogRepository();
        var biller = CreateBiller("Utility");
        var serviceEntity = CreateServiceEntity(biller.Id, "Electricity");
        repository.Billers.Add(biller);
        repository.Services.Add(serviceEntity);
        var service = CreateService(repository);

        var result = await service.ValidateCustomerInputAsync(
            biller.Id,
            serviceEntity.Id,
            new ValidateCustomerInputRequest { CustomerInputs = null! });

        Assert.False(result.IsValid);
        Assert.Equal(["CustomerInputs cannot be null."], result.Errors);
    }

    private static readonly Guid DefaultAdminUserId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static IBillerCatalogService CreateService(IBillerCatalogRepository repository)
    {
        if (repository is FakeBillerCatalogRepository fake &&
            fake.Users.All(user => user.Id != DefaultAdminUserId))
        {
            fake.Users.Add(CreateAdminUser(DefaultAdminUserId));
        }

        return new BillerCatalogService(
            repository,
            new CustomerInputValidator(),
            new StaticActorContext(DefaultAdminUserId, "Admin"));
    }

    private static IBillerCatalogService CreateService(
        IBillerCatalogRepository repository,
        Guid? actorUserId,
        string? actorRole) =>
        new BillerCatalogService(
            repository,
            new CustomerInputValidator(),
            new StaticActorContext(actorUserId, actorRole));

    private static User CreateAdminUser(Guid userId) =>
        new()
        {
            Id = userId,
            Name = "Catalog Test Admin",
            Role = "Admin",
            PasswordHash = "test-hash",
            CreatedAt = DateTime.UtcNow
        };

    private static async Task AssertFailureAsync(
        Func<Task> operation,
        BillerCatalogErrorKind expectedKind,
        string expectedMessage)
    {
        var exception = await Assert.ThrowsAsync<BillerCatalogException>(operation);

        Assert.Equal(expectedKind, exception.Kind);
        Assert.Equal(expectedMessage, exception.Message);
    }

    private static CreateBillerRequest CreateBillerRequest(
        string code = "WATER",
        string protocol = "REST",
        string status = "Active",
        string name = "Water",
        List<CreateBillerServiceRequest>? services = null) =>
        new()
        {
            Code = code,
            Name = name,
            ServiceType = "Utility",
            Protocol = protocol,
            Status = status,
            AdapterKey = "test",
            Services = services ??
            [
                new CreateBillerServiceRequest { Name = "Electricity", MinAmount = 1m, MaxAmount = 1000m }
            ]
        };

    private static Biller CreateBiller(
        string name,
        string status = "Active",
        string? code = null) =>
        new()
        {
            Id = Guid.NewGuid(),
            Code = code ?? $"TEST-{Guid.NewGuid():N}",
            Name = name,
            ServiceType = "Utility",
            Protocol = "REST",
            Status = status,
            AdapterKey = "test"
        };

    private static BillerService CreateServiceEntity(
        Guid billerId,
        string name,
        string status = "Active") =>
        new()
        {
            Id = Guid.NewGuid(),
            BillerId = billerId,
            Name = name,
            MinAmount = 1m,
            MaxAmount = 1000m,
            Status = status
        };

    private static RequiredField CreateRequiredField(
        Guid serviceId,
        string label,
        string type = "Text",
        string validationRule = "Required") =>
        new()
        {
            Id = Guid.NewGuid(),
            ServiceId = serviceId,
            Label = label,
            Type = type,
            ValidationRule = validationRule
        };

    private sealed class FakeBillerCatalogRepository : IBillerCatalogRepository
    {
        public List<Biller> Billers { get; } = [];

        public List<BillerService> Services { get; } = [];

        public List<RequiredField> RequiredFields { get; } = [];

        public List<User> Users { get; } = [];

        public List<AuditLogEntry> AuditLogEntries { get; } = [];

        public int SaveChangesCount { get; private set; }

        public Exception? SaveChangesException { get; set; }

        public bool ApplyStatusFilter { get; set; } = true;

        public string? LastStatus { get; private set; }

        public string? LastNormalizedBillerName { get; private set; }

        public CancellationToken LastCancellationToken { get; private set; }

        public Task<IReadOnlyList<Biller>> GetBillersAsync(
            string? status,
            CancellationToken cancellationToken = default)
        {
            LastStatus = status;
            LastCancellationToken = cancellationToken;

            IEnumerable<Biller> billers = Billers;
            if (ApplyStatusFilter && !string.IsNullOrWhiteSpace(status))
            {
                var normalizedStatus = status.Trim();
                billers = billers.Where(biller =>
                    string.Equals(
                        biller.Status,
                        normalizedStatus,
                        StringComparison.OrdinalIgnoreCase));
            }

            return Task.FromResult<IReadOnlyList<Biller>>(
                billers.OrderBy(biller => biller.Name).ToArray());
        }

        public Task<Biller?> GetBillerAsync(
            Guid id,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Billers.SingleOrDefault(biller => biller.Id == id));

        public Task<bool> BillerCodeExistsAsync(
            string code,
            Guid? excludedBillerId = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Billers.Any(biller =>
                biller.Id != excludedBillerId &&
                string.Equals(biller.Code, code, StringComparison.Ordinal)));

        public Task<bool> BillerNameExistsAsync(
            string normalizedName,
            Guid? excludedBillerId = null,
            CancellationToken cancellationToken = default)
        {
            LastNormalizedBillerName = normalizedName;
            return Task.FromResult(Billers.Any(biller =>
                biller.Id != excludedBillerId &&
                string.Equals(
                    biller.Name.Trim(' '),
                    normalizedName,
                    StringComparison.OrdinalIgnoreCase)));
        }

        public Task<IReadOnlyList<BillerService>> GetBillerServicesAsync(
            Guid billerId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<BillerService>>(
                Services
                    .Where(service => service.BillerId == billerId)
                    .OrderBy(service => service.Name)
                    .ToArray());

        public Task<BillerService?> GetBillerServiceAsync(
            Guid billerId,
            Guid serviceId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Services.SingleOrDefault(service =>
                service.BillerId == billerId && service.Id == serviceId));

        public Task<IReadOnlyList<RequiredField>> GetRequiredFieldsAsync(
            Guid serviceId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<RequiredField>>(
                RequiredFields.Where(field => field.ServiceId == serviceId).ToArray());

        public Task<RequiredField?> GetRequiredFieldAsync(
            Guid serviceId,
            Guid fieldId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(RequiredFields.SingleOrDefault(field =>
                field.ServiceId == serviceId && field.Id == fieldId));

        public Task<bool> RequiredFieldLabelExistsAsync(
            Guid serviceId,
            string label,
            Guid? excludedFieldId = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(RequiredFields.Any(field =>
                field.ServiceId == serviceId &&
                field.Id != excludedFieldId &&
                string.Equals(field.Label, label, StringComparison.OrdinalIgnoreCase)));

        public void Add(Biller biller) => Billers.Add(biller);

        public void Add(BillerService service) => Services.Add(service);

        public void Add(RequiredField field) => RequiredFields.Add(field);

        public void Add(AuditLogEntry auditLogEntry) => AuditLogEntries.Add(auditLogEntry);

        public void Remove(RequiredField field) => RequiredFields.Remove(field);

        public Task<User?> GetUserAsync(
            Guid userId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Users.SingleOrDefault(user => user.Id == userId));

        public Task SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            SaveChangesCount++;
            if (SaveChangesException is not null)
            {
                return Task.FromException(SaveChangesException);
            }

            return Task.CompletedTask;
        }
    }

    private sealed class StaticActorContext(Guid? userId, string? role)
        : IAccountsAndWalletActorContext
    {
        public Guid? UserId => userId;

        public string? Role => role;

        public bool IsAuthenticated => userId.HasValue && !string.IsNullOrWhiteSpace(role);
    }

    private sealed class RejectingSaveChangesInterceptor : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromException<InterceptionResult<int>>(
                new InvalidOperationException("Simulated persistence failure."));
    }
}
