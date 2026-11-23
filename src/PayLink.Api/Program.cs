using Microsoft.EntityFrameworkCore;
using PayLink.Api.Data;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<PayLinkDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));

builder.Services.AddOpenApi();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.MapGet("/health", () => "PayLink is running");

app.Run();
