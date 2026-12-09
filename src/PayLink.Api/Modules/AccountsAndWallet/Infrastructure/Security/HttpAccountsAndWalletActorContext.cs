using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;

namespace PayLink.Api.Modules.AccountsAndWallet.Infrastructure.Security;

public sealed class HttpAccountsAndWalletActorContext : IAccountsAndWalletActorContext
{
    private readonly IHttpContextAccessor _httpContextAccessor;

    public HttpAccountsAndWalletActorContext(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    private ClaimsPrincipal? Principal => _httpContextAccessor.HttpContext?.User;

    public bool IsAuthenticated => Principal?.Identity?.IsAuthenticated == true;

    public Guid? UserId
    {
        get
        {
            if (!IsAuthenticated)
            {
                return null;
            }

            var value = Principal?.FindFirstValue(ClaimTypes.NameIdentifier)
                ?? Principal?.FindFirstValue("sub");
            return Guid.TryParse(value, out var userId) ? userId : null;
        }
    }

    public string? Role => IsAuthenticated
        ? Principal?.FindFirstValue(ClaimTypes.Role) ?? Principal?.FindFirstValue("role")
        : null;
}
