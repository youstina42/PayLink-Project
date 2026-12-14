using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PayLink.Api.Data;
using PayLink.Api.Modules.Authentication.Application;
using PayLink.Api.Modules.Authentication.Infrastructure;
using PayLink.Api.Modules.Authentication.Presentation;
using PayLink.Api.Modules.Notifications.Application.Interfaces;
using PayLink.Api.Modules.Notifications.Application.Services;
using PayLink.Api.Modules.Notifications.Presentation;
using PayLink.Api.Modules.Reconciliation.Application.Interfaces;
using PayLink.Api.Modules.Reconciliation.Application.Services;
using PayLink.Api.Modules.Reconciliation.Presentation;

namespace PayLink.Tests;

public sealed class NotificationsAndReconciliationEndpointTests
{
    [Fact]
    public async Task Openapi_exposes_notifications_and_reconciliation_contracts()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Development"
        });
        builder.WebHost.UseTestServer();
        builder.Services.AddDbContext<PayLinkDbContext>(options =>
            options.UseInMemoryDatabase(Guid.NewGuid().ToString()));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddPayLinkJwtAuthentication(new JwtTokenOptions
        {
            SigningKey = "endpoint-test-signing-key-with-at-least-32-bytes"
        });
        builder.Services.AddScoped<JwtTokenService>();
        builder.Services.AddScoped<INotificationService, NotificationService>();
        builder.Services.AddScoped<IReconciliationService, ReconciliationService>();
        builder.Services.AddSingleton<INotificationQueue, NoOpNotificationQueue>();
        builder.Services.AddOpenApi();

        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapNotificationsEndpoints();
        app.MapAuthenticationEndpoints();
        app.MapReconciliationEndpoints();
        app.MapOpenApi();
        await app.StartAsync();

        using var response = await app.GetTestClient().GetAsync("/openapi/v1.json");
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());
        var paths = document.RootElement.GetProperty("paths");

        Assert.True(paths.TryGetProperty("/api/notifications", out _));
        Assert.True(paths.TryGetProperty("/api/auth/token", out _));
        Assert.True(paths.TryGetProperty("/api/notifications/{id}", out _));
        Assert.True(paths.TryGetProperty(
            "/api/reconciliation/settlement-files", out var importPath));
        Assert.True(paths.TryGetProperty(
            "/api/reconciliation/reports/{reportId}", out _));
        Assert.True(paths.TryGetProperty(
            "/api/reconciliation/differences/open", out _));
        Assert.True(paths.TryGetProperty(
            "/api/reconciliation/differences/{differenceId}/resolve", out _));
        Assert.True(importPath.GetProperty("post")
            .GetProperty("requestBody")
            .GetProperty("content")
            .TryGetProperty("text/csv", out _));
    }

    private sealed class NoOpNotificationQueue : INotificationQueue
    {
        public Task PublishAsync(
            Guid notificationId,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task ConsumeAsync(
            Func<Guid, Task> handler,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
