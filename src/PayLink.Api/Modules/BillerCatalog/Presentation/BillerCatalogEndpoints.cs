using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;
using PayLink.Api.Modules.BillerCatalog.Application.DTOs;
using PayLink.Api.Modules.BillerCatalog.Application.Validators;

namespace PayLink.Api.Modules.BillerCatalog.Presentation;

public static class BillerCatalogEndpoints
{
    public static void MapBillerCatalogEndpoints(this WebApplication app)
    {
        app.MapGet("/api/billers", async (
     string? status,
     PayLinkDbContext dbContext) =>
 {
     var query = dbContext.Billers
         .AsNoTracking()
         .AsQueryable();

     if (!string.IsNullOrWhiteSpace(status))
     {
         query = query.Where(b => b.Status.ToUpper() == status.Trim().ToUpper());
     }

     var billers = await query
         .OrderBy(b => b.Name)
         .ToListAsync();

     return Results.Ok(billers);
 });


        app.MapGet("/api/billers/{id:guid}", async (
            Guid id,
            PayLinkDbContext dbContext) =>
        {
            var biller = await dbContext.Billers
                .AsNoTracking()
                .FirstOrDefaultAsync(b => b.Id == id);

            if (biller == null)
            {
                return Results.NotFound(new
                {
                    message = "Biller not found."
                });
            }

            return Results.Ok(biller);
        });

        //Update the whole resource
        app.MapPut("/api/billers/{id:guid}", async (
            Guid id,
            UpdateBillerRequest request,
            PayLinkDbContext dbContext) =>
        {
            // 1. Find the existing biller
            var biller = await dbContext.Billers
                .FirstOrDefaultAsync(b => b.Id == id);

            if (biller == null)
            {
                return Results.NotFound(new
                {
                    message = "Biller not found."
                });
            }

            // 2. Check required fields
            if (string.IsNullOrWhiteSpace(request.Code) ||
                string.IsNullOrWhiteSpace(request.Name) ||
                string.IsNullOrWhiteSpace(request.ServiceType) ||
                string.IsNullOrWhiteSpace(request.Protocol) ||
                string.IsNullOrWhiteSpace(request.Status) ||
                string.IsNullOrWhiteSpace(request.AdapterKey))
            {
                return Results.BadRequest(new
                {
                    message = "All biller fields are required."
                });
            }

            // 3. Normalize values
            var code = request.Code.Trim().ToUpperInvariant();
            var protocol = request.Protocol.Trim().ToUpperInvariant();
            var status = request.Status.Trim();

            // 4. Validate protocol
            if (protocol != "REST" &&
                protocol != "SOAP" &&
                protocol != "BATCH")
            {
                return Results.BadRequest(new
                {
                    message = "Protocol must be REST, SOAP, or BATCH."
                });
            }

            // 5. Validate status
            if (!status.Equals("Active", StringComparison.OrdinalIgnoreCase) &&
                !status.Equals("Inactive", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    message = "Status must be Active or Inactive."
                });
            }

            // 6. Check duplicate code
            var codeExists = await dbContext.Billers
                .AnyAsync(b => b.Code == code && b.Id != id);

            if (codeExists)
            {
                return Results.Conflict(new
                {
                    message = "Another biller already uses this code."
                });
            }

            // 7. Update biller
            biller.Code = code;
            biller.Name = request.Name.Trim();
            biller.ServiceType = request.ServiceType.Trim();
            biller.Protocol = protocol;
            biller.Status = status.Equals(
                "Active", StringComparison.OrdinalIgnoreCase)
                ? "Active"
                : "Inactive";
            biller.AdapterKey = request.AdapterKey.Trim();

            // 8. Save changes
            await dbContext.SaveChangesAsync();

            return Results.Ok(biller);
        });

        app.MapPost("/api/billers", async (
            CreateBillerRequest request,
            PayLinkDbContext dbContext) =>
        {
            // 1. Check required fields
            if (string.IsNullOrWhiteSpace(request.Code) ||
                string.IsNullOrWhiteSpace(request.Name) ||
                string.IsNullOrWhiteSpace(request.ServiceType) ||
                string.IsNullOrWhiteSpace(request.Protocol) ||
                string.IsNullOrWhiteSpace(request.Status) ||
                string.IsNullOrWhiteSpace(request.AdapterKey))
            {
                return Results.BadRequest(new
                {
                    message = "All biller fields are required."
                });
            }

            // 2. Normalize input
            var code = request.Code.Trim().ToUpperInvariant();
            var name = request.Name.Trim();
            var serviceType = request.ServiceType.Trim();
            var protocol = request.Protocol.Trim().ToUpperInvariant();
            var status = request.Status.Trim();

            // 3. Validate protocol
            if (protocol != "REST" &&
                protocol != "SOAP" &&
                protocol != "BATCH")
            {
                return Results.BadRequest(new
                {
                    message = "Protocol must be REST, SOAP, or BATCH."
                });
            }

            // 4. Validate status
            if (!status.Equals("Active", StringComparison.OrdinalIgnoreCase) &&
                !status.Equals("Inactive", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    message = "Status must be Active or Inactive."
                });
            }

            // 5. Check duplicate code
            var codeExists = await dbContext.Billers
                .AnyAsync(b => b.Code == code);

            if (codeExists)
            {
                return Results.Conflict(new
                {
                    message = "Biller code already exists."
                });
            }

            // 6. Create database entity
            var biller = new Biller
            {
                Id = Guid.NewGuid(),
                Code = code,
                Name = name,
                ServiceType = serviceType,
                Protocol = protocol,
                Status = status.Equals(
                    "Active", StringComparison.OrdinalIgnoreCase)
                    ? "Active"
                    : "Inactive",
                AdapterKey = request.AdapterKey.Trim()
            };

            // 7. Save to database
            dbContext.Billers.Add(biller);
            await dbContext.SaveChangesAsync();

            return Results.Created(
                $"/api/billers/{biller.Id}",
                biller);
        });


        //Update selected fields
        app.MapPatch("/api/billers/{id:guid}", async (
            Guid id,
            UpdateBillerRequest request,
            PayLinkDbContext dbContext) =>
        {
            // 1. Find biller
            var biller = await dbContext.Billers
                .FirstOrDefaultAsync(b => b.Id == id);

            if (biller == null)
            {
                return Results.NotFound(new
                {
                    message = "Biller not found."
                });
            }

            // 2. Check that at least one field was provided
            if (request.Code == null &&
                request.Name == null &&
                request.ServiceType == null &&
                request.Protocol == null &&
                request.Status == null &&
                request.AdapterKey == null)
            {
                return Results.BadRequest(new
                {
                    message = "At least one field must be provided."
                });
            }

            // 3. Validate provided fields are not empty
            if ((request.Code != null && string.IsNullOrWhiteSpace(request.Code)) ||
                (request.Name != null && string.IsNullOrWhiteSpace(request.Name)) ||
                (request.ServiceType != null && string.IsNullOrWhiteSpace(request.ServiceType)) ||
                (request.Protocol != null && string.IsNullOrWhiteSpace(request.Protocol)) ||
                (request.Status != null && string.IsNullOrWhiteSpace(request.Status)) ||
                (request.AdapterKey != null && string.IsNullOrWhiteSpace(request.AdapterKey)))
            {
                return Results.BadRequest(new
                {
                    message = "Provided fields cannot be empty."
                });
            }

            // 4. Normalize provided values
            var code = request.Code?.Trim().ToUpperInvariant();
            var protocol = request.Protocol?.Trim().ToUpperInvariant();
            var status = request.Status?.Trim();

            // 5. Validate protocol if provided
            if (protocol != null &&
                protocol != "REST" &&
                protocol != "SOAP" &&
                protocol != "BATCH")
            {
                return Results.BadRequest(new
                {
                    message = "Protocol must be REST, SOAP, or BATCH."
                });
            }

            // 6. Validate status if provided
            if (status != null &&
                !status.Equals("Active", StringComparison.OrdinalIgnoreCase) &&
                !status.Equals("Inactive", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    message = "Status must be Active or Inactive."
                });
            }

            // 7. Check duplicate code if provided
            if (code != null)
            {
                var codeExists = await dbContext.Billers
                    .AnyAsync(b => b.Code == code && b.Id != id);

                if (codeExists)
                {
                    return Results.Conflict(new
                    {
                        message = "Another biller already uses this code."
                    });
                }

                biller.Code = code;
            }

            // 8. Update only provided fields
            if (request.Name != null)
                biller.Name = request.Name.Trim();

            if (request.ServiceType != null)
                biller.ServiceType = request.ServiceType.Trim();

            if (protocol != null)
                biller.Protocol = protocol;

            if (status != null)
                biller.Status = status.Equals(
                    "Active", StringComparison.OrdinalIgnoreCase)
                    ? "Active"
                    : "Inactive";

            if (request.AdapterKey != null)
                biller.AdapterKey = request.AdapterKey.Trim();

            // 9. Save
            await dbContext.SaveChangesAsync();

            return Results.Ok(biller);
        });

        //add services for a biller
        app.MapPost("/api/billers/{billerId:guid}/services", async (
            Guid billerId,
            CreateBillerServiceRequest request,
            PayLinkDbContext dbContext) =>
        {
            // 1. Check if the biller exists
            var biller = await dbContext.Billers
                .FirstOrDefaultAsync(b => b.Id == billerId);

            if (biller == null)
            {
                return Results.NotFound(new
                {
                    message = "Biller not found."
                });
            }

            // 2. Check if the biller is active
            if (!biller.Status.Equals(
                "Active", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    message = "Cannot add a service to an inactive biller."
                });
            }

            // 3. Validate service name
            if (string.IsNullOrWhiteSpace(request.Name))
            {
                return Results.BadRequest(new
                {
                    message = "Service name is required."
                });
            }

            // 4. Validate amounts
            if (request.MinAmount < 0 ||
                request.MaxAmount <= 0 ||
                request.MinAmount > request.MaxAmount)
            {
                return Results.BadRequest(new
                {
                    message = "Invalid minimum or maximum amount."
                });
            }

            // 5. Create the service
            var service = new BillerService
            {
                Id = Guid.NewGuid(),
                BillerId = billerId,
                Name = request.Name.Trim(),
                MinAmount = request.MinAmount,
                MaxAmount = request.MaxAmount,
                Status = "Active"
            };

            // 6. Save to database
            dbContext.BillerServices.Add(service);
            await dbContext.SaveChangesAsync();

            // 7. Return created service
            return Results.Created(
                $"/api/billers/{billerId}/services/{service.Id}",
                service);
        });

        //GET all services for a specific biller.
        app.MapGet("/api/billers/{billerId:guid}/services", async (
            Guid billerId,
            PayLinkDbContext dbContext) =>
        {
            // 1. Check whether the biller exists
            var billerExists = await dbContext.Billers
                .AnyAsync(b => b.Id == billerId);

            if (!billerExists)
            {
                return Results.NotFound(new
                {
                    message = "Biller not found."
                });
            }

            // 2. Get all services belonging to this biller
            var services = await dbContext.BillerServices
                .AsNoTracking()
                .Where(s => s.BillerId == billerId)
                .OrderBy(s => s.Name)
                .ToListAsync();

            // 3. Return the services
            return Results.Ok(services);
        });

        //GET one Biller Service by ID.
        app.MapGet("/api/billers/{billerId:guid}/services/{serviceId:guid}", async (
            Guid billerId,
            Guid serviceId,
            PayLinkDbContext dbContext) =>
        {
            // 1. Find the service belonging to this biller
            var service = await dbContext.BillerServices
                .AsNoTracking()
                .FirstOrDefaultAsync(s =>
                    s.Id == serviceId &&
                    s.BillerId == billerId);

            // 2. Check whether the service exists
            if (service == null)
            {
                return Results.NotFound(new
                {
                    message = "Service not found for this biller."
                });
            }

            // 3. Return the service
            return Results.Ok(service);
        });

        //Edit Biller Service.
        app.MapPut("/api/billers/{billerId:guid}/services/{serviceId:guid}", async (
            Guid billerId,
            Guid serviceId,
            UpdateBillerServiceRequest request,
            PayLinkDbContext dbContext) =>
        {
            // 1. Find the biller
            var biller = await dbContext.Billers
                .FirstOrDefaultAsync(b => b.Id == billerId);

            if (biller == null)
            {
                return Results.NotFound(new
                {
                    message = "Biller not found."
                });
            }

            // 2. Check if the biller is active
            if (!biller.Status.Equals(
                "Active", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    message = "Cannot update services for an inactive biller."
                });
            }

            // 3. Find the service belonging to this biller
            var service = await dbContext.BillerServices
                .FirstOrDefaultAsync(s =>
                    s.Id == serviceId &&
                    s.BillerId == billerId);

            if (service == null)
            {
                return Results.NotFound(new
                {
                    message = "Service not found for this biller."
                });
            }

            // 4. Validate service name
            if (string.IsNullOrWhiteSpace(request.Name))
            {
                return Results.BadRequest(new
                {
                    message = "Service name is required."
                });
            }

            // 5. Validate amounts
            if (request.MinAmount < 0 ||
                request.MaxAmount <= 0 ||
                request.MinAmount > request.MaxAmount)
            {
                return Results.BadRequest(new
                {
                    message = "Invalid minimum or maximum amount."
                });
            }

            // 6. Update service
            service.Name = request.Name.Trim();
            service.MinAmount = request.MinAmount;
            service.MaxAmount = request.MaxAmount;

            // 7. Save changes
            await dbContext.SaveChangesAsync();

            return Results.Ok(service);
        });

        //Disable and Re-enable a Biller Service.

        app.MapPatch("/api/billers/{billerId:guid}/services/{serviceId:guid}", async (
            Guid billerId,
            Guid serviceId,
            UpdateBillerServiceStatusRequest request,
            PayLinkDbContext dbContext) =>
        {
            // 1. Find the biller
            var biller = await dbContext.Billers
                .FirstOrDefaultAsync(b => b.Id == billerId);

            if (biller == null)
            {
                return Results.NotFound(new
                {
                    message = "Biller not found."
                });
            }

            // 2. Check if the biller is active
            if (!biller.Status.Equals(
                "Active", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    message = "Cannot update services for an inactive biller."
                });
            }

            // 3. Find the service belonging to this biller
            var service = await dbContext.BillerServices
                .FirstOrDefaultAsync(s =>
                    s.Id == serviceId &&
                    s.BillerId == billerId);

            if (service == null)
            {
                return Results.NotFound(new
                {
                    message = "Service not found for this biller."
                });
            }

            // 4. Validate status
            if (string.IsNullOrWhiteSpace(request.Status))
            {
                return Results.BadRequest(new
                {
                    message = "Status is required."
                });
            }

            var newStatus = request.Status.Trim();

            if (!newStatus.Equals("Active", StringComparison.OrdinalIgnoreCase) &&
                !newStatus.Equals("Inactive", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    message = "Status must be Active or Inactive."
                });
            }

            // 5. Update status
            service.Status = newStatus.Equals(
                "Active", StringComparison.OrdinalIgnoreCase)
                ? "Active"
                : "Inactive";

            // 6. Save changes
            await dbContext.SaveChangesAsync();

            return Results.Ok(service);
        });

        //add Required customer fields
        app.MapPost("/api/billers/{billerId:guid}/services/{serviceId:guid}/required-fields", async (
            Guid billerId,
            Guid serviceId,
            CreateRequiredFieldRequest request,
            PayLinkDbContext dbContext) =>
        {
            // 1. Find the biller
            var biller = await dbContext.Billers
                .FirstOrDefaultAsync(b => b.Id == billerId);

            if (biller == null)
            {
                return Results.NotFound(new
                {
                    message = "Biller not found."
                });
            }

            // 2. Check biller status
            if (!biller.Status.Equals(
                "Active", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    message = "Cannot add required fields to an inactive biller."
                });
            }

            // 3. Find the service belonging to this biller
            var service = await dbContext.BillerServices
                .FirstOrDefaultAsync(s =>
                    s.Id == serviceId &&
                    s.BillerId == billerId);

            if (service == null)
            {
                return Results.NotFound(new
                {
                    message = "Service not found for this biller."
                });
            }

            // 4. Check service status
            if (!service.Status.Equals(
                "Active", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    message = "Cannot add required fields to an inactive service."
                });
            }

            // 5. Validate required information
            if (string.IsNullOrWhiteSpace(request.Label) ||
                string.IsNullOrWhiteSpace(request.Type) ||
                string.IsNullOrWhiteSpace(request.ValidationRule))
            {
                return Results.BadRequest(new
                {
                    message = "Label, Type, and ValidationRule are required."
                });
            }

            var duplicateLabel = await dbContext.RequiredFields.AnyAsync(
            f => f.ServiceId == serviceId &&
                 f.Label.ToLower() == request.Label.Trim().ToLower());

            if (duplicateLabel)
            {
                return Results.Conflict(new
                {
                    message = "A required field with this label already exists for this service."
                });
            }

            // 6. Create required field
            var requiredField = new RequiredField
            {
                Id = Guid.NewGuid(),
                ServiceId = serviceId,
                Label = request.Label.Trim(),
                Type = request.Type.Trim(),
                ValidationRule = request.ValidationRule.Trim()
            };

            // 7. Save
            dbContext.RequiredFields.Add(requiredField);
            await dbContext.SaveChangesAsync();

            return Results.Created(
                $"/api/billers/{billerId}/services/{serviceId}/required-fields/{requiredField.Id}",
                requiredField);
        });

        // Get required fields
        app.MapGet("/api/billers/{billerId:guid}/services/{serviceId:guid}/required-fields", async (
            Guid billerId,
            Guid serviceId,
            PayLinkDbContext dbContext) =>
        {
            var serviceExists = await dbContext.BillerServices
                .AnyAsync(s =>
                    s.Id == serviceId &&
                    s.BillerId == billerId);

            if (!serviceExists)
            {
                return Results.NotFound(new
                {
                    message = "Service not found for this biller."
                });
            }

            var fields = await dbContext.RequiredFields
                .AsNoTracking()
                .Where(f => f.ServiceId == serviceId)
                .ToListAsync();

            return Results.Ok(fields);
        });
        //Edit a required field
        app.MapPut("/api/billers/{billerId:guid}/services/{serviceId:guid}/required-fields/{fieldId:guid}", async (
            Guid billerId,
            Guid serviceId,
            Guid fieldId,
            UpdateRequiredFieldRequest request,
            PayLinkDbContext dbContext) =>
        {
            var serviceExists = await dbContext.BillerServices
                .AnyAsync(s =>
                    s.Id == serviceId &&
                    s.BillerId == billerId);

            if (!serviceExists)
            {
                return Results.NotFound(new
                {
                    message = "Service not found for this biller."
                });
            }

            var field = await dbContext.RequiredFields
                .FirstOrDefaultAsync(f =>
                    f.Id == fieldId &&
                    f.ServiceId == serviceId);

            if (field == null)
            {
                return Results.NotFound(new
                {
                    message = "Required field not found."
                });
            }

            if (string.IsNullOrWhiteSpace(request.Label) ||
                string.IsNullOrWhiteSpace(request.Type) ||
                string.IsNullOrWhiteSpace(request.ValidationRule))
            {
                return Results.BadRequest(new
                {
                    message = "Label, Type, and ValidationRule are required."
                });
            }

            var duplicateLabel = await dbContext.RequiredFields.AnyAsync(
            f => f.ServiceId == serviceId &&
                 f.Id != fieldId &&
                 f.Label.ToLower() == request.Label.Trim().ToLower());

            if (duplicateLabel)
            {
                return Results.Conflict(new
                {
                    message = "A required field with this label already exists for this service."
                });
            }

            field.Label = request.Label.Trim();
            field.Type = request.Type.Trim();
            field.ValidationRule = request.ValidationRule.Trim();

            await dbContext.SaveChangesAsync();

            return Results.Ok(field);
        });
        //remove required field
        app.MapDelete("/api/billers/{billerId:guid}/services/{serviceId:guid}/required-fields/{fieldId:guid}", async (
            Guid billerId,
            Guid serviceId,
            Guid fieldId,
            PayLinkDbContext dbContext) =>
        {
            var serviceExists = await dbContext.BillerServices
                .AnyAsync(s =>
                    s.Id == serviceId &&
                    s.BillerId == billerId);

            if (!serviceExists)
            {
                return Results.NotFound(new
                {
                    message = "Service not found for this biller."
                });
            }

            var field = await dbContext.RequiredFields
                .FirstOrDefaultAsync(f =>
                    f.Id == fieldId &&
                    f.ServiceId == serviceId);

            if (field == null)
            {
                return Results.NotFound(new
                {
                    message = "Required field not found."
                });
            }

            dbContext.RequiredFields.Remove(field);
            await dbContext.SaveChangesAsync();

            return Results.Ok(new
            {
                message = "Required field deleted successfully."
            });
        });
        //ValidateCustomerInputRequest
        app.MapPost("/api/billers/{billerId:guid}/services/{serviceId:guid}/validate-input", async (
            Guid billerId,
            Guid serviceId,
            ValidateCustomerInputRequest request,
            PayLinkDbContext dbContext,
            CustomerInputValidator validator) =>
        {
            var service = await dbContext.BillerServices
                .FirstOrDefaultAsync(s =>
                    s.Id == serviceId &&
                    s.BillerId == billerId);

            if (service == null)
            {
                return Results.NotFound(new
                {
                    message = "Service not found for this biller."
                });
            }

            var biller = await dbContext.Billers
            .FirstOrDefaultAsync(b => b.Id == billerId);

            if (biller == null)
            {
                return Results.NotFound(new
                {
                    message = "Biller not found."
                });
            }
            if (!biller.Status.Equals("Active", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    message = "This biller is currently inactive."
                });
            }

            if (!service.Status.Equals("Active", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    message = "This service is currently inactive."
                });
            }

            if (request.CustomerInputs == null)
            {
                return Results.BadRequest(new
                {
                    valid = false,
                    errors = new[] { "CustomerInputs cannot be null." }
                });
            }

            var fields = await dbContext.RequiredFields
                .AsNoTracking()
                .Where(f => f.ServiceId == serviceId)
                .ToListAsync();

            var errors = validator.Validate(
                fields,
                request.CustomerInputs);

            if (errors.Count > 0)
            {
                return Results.BadRequest(new
                {
                    valid = false,
                    errors
                });
            }

            return Results.Ok(new
            {
                valid = true,
                message = "Customer inputs are valid."
            });
        });
    }
}
