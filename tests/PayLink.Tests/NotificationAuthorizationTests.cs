using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PayLink.Api.Data;
using PayLink.Api.Modules.Authentication.Application;
using PayLink.Api.Modules.Authentication.Infrastructure;
using PayLink.Api.Modules.Authentication.Presentation;
using PayLink.Api.Modules.Notifications.Application.DTOs;
using PayLink.Api.Modules.Notifications.Application.Interfaces;
using PayLink.Api.Modules.Notifications.Application.Services;
using PayLink.Api.Modules.Notifications.Domain;
using PayLink.Api.Modules.Notifications.Presentation;

namespace PayLink.Tests;

public sealed class NotificationAuthorizationTests
{
    private const string Password = "customer-password-123";
    private const string SigningKey =
        "notification-test-signing-key-with-at-least-32-bytes";

    [Fact]
    public async Task Notification_routes_enforce_authentication_ownership_and_staff_access()
    {
        var ownerId = Guid.NewGuid();
        var otherCustomerId = Guid.NewGuid();
        var supportId = Guid.NewGuid();
        var ownerPaymentId = Guid.NewGuid();
        var otherPaymentId = Guid.NewGuid();
        var otherNotificationId = Guid.NewGuid();
        var databaseName = Guid.NewGuid().ToString();

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddDbContext<PayLinkDbContext>(options =>
            options.UseInMemoryDatabase(databaseName));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddPayLinkJwtAuthentication(new JwtTokenOptions
        {
            SigningKey = SigningKey
        });
        builder.Services.AddScoped<JwtTokenService>();
        builder.Services.AddScoped<INotificationService, NotificationService>();

        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapAuthenticationEndpoints();
        app.MapNotificationsEndpoints();
        await app.StartAsync();

        await SeedAsync(
            app.Services,
            ownerId,
            otherCustomerId,
            supportId,
            ownerPaymentId,
            otherPaymentId,
            otherNotificationId);

        using var client = app.GetTestClient();
        using var anonymousResponse = await client.GetAsync(
            $"/api/notifications/customer/{ownerId}");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);

        var ownerToken = await GetTokenAsync(client, ownerId);
        using var ownList = await SendAuthorizedAsync(
            client,
            HttpMethod.Get,
            $"/api/notifications/customer/{ownerId}",
            ownerToken);
        Assert.Equal(HttpStatusCode.OK, ownList.StatusCode);

        using var otherList = await SendAuthorizedAsync(
            client,
            HttpMethod.Get,
            $"/api/notifications/customer/{otherCustomerId}",
            ownerToken);
        Assert.Equal(HttpStatusCode.Forbidden, otherList.StatusCode);

        using var otherNotification = await SendAuthorizedAsync(
            client,
            HttpMethod.Get,
            $"/api/notifications/{otherNotificationId}",
            ownerToken);
        Assert.Equal(HttpStatusCode.NotFound, otherNotification.StatusCode);

        using var crossCustomerCreate = await SendAuthorizedAsync(
            client,
            HttpMethod.Post,
            "/api/notifications",
            ownerToken,
            CreateRequest(otherPaymentId, otherCustomerId, "+201000000002"));
        Assert.Equal(HttpStatusCode.Forbidden, crossCustomerCreate.StatusCode);

        using var wrongRecipient = await SendAuthorizedAsync(
            client,
            HttpMethod.Post,
            "/api/notifications",
            ownerToken,
            CreateRequest(ownerPaymentId, ownerId, "+201099999999"));
        Assert.Equal(HttpStatusCode.BadRequest, wrongRecipient.StatusCode);

        using var ownCreate = await SendAuthorizedAsync(
            client,
            HttpMethod.Post,
            "/api/notifications",
            ownerToken,
            CreateRequest(ownerPaymentId, ownerId, "+201000000001"));
        Assert.Equal(HttpStatusCode.Created, ownCreate.StatusCode);

        var supportToken = await GetTokenAsync(client, supportId);
        using var supportList = await SendAuthorizedAsync(
            client,
            HttpMethod.Get,
            $"/api/notifications/customer/{otherCustomerId}",
            supportToken);
        Assert.Equal(HttpStatusCode.OK, supportList.StatusCode);
    }

    private static CreateNotificationRequest CreateRequest(
        Guid paymentId,
        Guid customerId,
        string recipient) =>
        new(
            paymentId,
            customerId,
            NotificationChannel.SMS,
            recipient,
            "PaymentCompleted",
            new Dictionary<string, string>
            {
                ["CustomerName"] = "Customer",
                ["PaymentReference"] = "PL-AUTH",
                ["Amount"] = "10.00",
                ["Currency"] = "EGP"
            });

    private static async Task SeedAsync(
        IServiceProvider services,
        Guid ownerId,
        Guid otherCustomerId,
        Guid supportId,
        Guid ownerPaymentId,
        Guid otherPaymentId,
        Guid otherNotificationId)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLinkDbContext>();
        var hasher = new PasswordHasher<User>();
        var owner = CreateUser(ownerId, "Customer");
        var otherCustomer = CreateUser(otherCustomerId, "Customer");
        var support = CreateUser(supportId, "Support");
        owner.PasswordHash = hasher.HashPassword(owner, Password);
        otherCustomer.PasswordHash = hasher.HashPassword(otherCustomer, Password);
        support.PasswordHash = hasher.HashPassword(support, Password);

        var billerId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        db.Users.AddRange(owner, otherCustomer, support);
        db.Customers.AddRange(
            new Customer
            {
                UserId = ownerId,
                MobileNumber = "+201000000001"
            },
            new Customer
            {
                UserId = otherCustomerId,
                MobileNumber = "+201000000002"
            });
        db.Billers.Add(new Biller
        {
            Id = billerId,
            Code = $"AUTH-{billerId:N}",
            Name = "Authorization Test Biller"
        });
        db.BillerServices.Add(new BillerService
        {
            Id = serviceId,
            BillerId = billerId,
            Name = "Test service"
        });
        db.Payments.AddRange(
            CreatePayment(ownerPaymentId, ownerId, serviceId, "PL-AUTH-OWNER"),
            CreatePayment(otherPaymentId, otherCustomerId, serviceId, "PL-AUTH-OTHER"));
        db.Notifications.Add(new Notification
        {
            Id = otherNotificationId,
            PaymentId = otherPaymentId,
            CustomerId = otherCustomerId,
            ChannelCode = (int)NotificationChannel.SMS,
            Channel = NotificationChannel.SMS.ToString(),
            Recipient = "+201000000002",
            TemplateKey = "PaymentCompleted",
            Message = "Payment completed",
            Status = NotificationStatus.DELIVERED.ToString(),
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private static User CreateUser(Guid id, string role) =>
        new()
        {
            Id = id,
            Name = role,
            Role = role,
            CreatedAt = DateTime.UtcNow
        };

    private static Payment CreatePayment(
        Guid id,
        Guid customerId,
        Guid serviceId,
        string reference) =>
        new()
        {
            Id = id,
            CustomerId = customerId,
            ServiceId = serviceId,
            Reference = reference,
            Amount = 10m,
            Total = 10m,
            State = "Completed",
            CreatedAt = DateTime.UtcNow
        };

    private static async Task<string> GetTokenAsync(
        HttpClient client,
        Guid userId)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/auth/token",
            new CreateAccessTokenRequest(userId, Password));
        response.EnsureSuccessStatusCode();
        var token = await response.Content.ReadFromJsonAsync<AccessTokenResponse>();
        Assert.NotNull(token);
        return token.AccessToken;
    }

    private static async Task<HttpResponseMessage> SendAuthorizedAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        string token,
        CreateNotificationRequest? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request);
    }
}
