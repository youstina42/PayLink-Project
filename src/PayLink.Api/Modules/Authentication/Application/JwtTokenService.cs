using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using PayLink.Api.Data;

namespace PayLink.Api.Modules.Authentication.Application;

public sealed record CreateAccessTokenRequest(Guid UserId, string Password);

public sealed record AccessTokenResponse(
    string AccessToken,
    string TokenType,
    Guid UserId,
    string Role,
    DateTime ExpiresAtUtc);

public sealed class JwtTokenService
{
    private readonly PayLinkDbContext _db;
    private readonly JwtTokenOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly PasswordHasher<User> _passwordHasher = new();

    public JwtTokenService(
        PayLinkDbContext db,
        JwtTokenOptions options,
        TimeProvider timeProvider)
    {
        _db = db;
        _options = options;
        _timeProvider = timeProvider;
    }

    public async Task<AccessTokenResponse?> CreateAsync(
        CreateAccessTokenRequest request,
        CancellationToken cancellationToken = default)
    {
        var signingKey = _options.GetSigningKey();
        if (request.UserId == Guid.Empty ||
            string.IsNullOrWhiteSpace(request.Password))
        {
            return null;
        }

        if (_options.AccessTokenMinutes is < 1 or > 1440)
        {
            throw new InvalidOperationException(
                "JWT access-token lifetime must be between 1 and 1440 minutes.");
        }

        var user = await _db.Users.SingleOrDefaultAsync(
            candidate => candidate.Id == request.UserId,
            cancellationToken);

        if (user is null ||
            string.Equals(user.Role, "System", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(user.PasswordHash) ||
            !VerifyPassword(user, request.Password))
        {
            return null;
        }

        var now = _timeProvider.GetUtcNow();
        var expiresAt = now.AddMinutes(_options.AccessTokenMinutes);
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString("D")),
            new Claim("sub", user.Id.ToString("D")),
            new Claim(ClaimTypes.Name, user.Name),
            new Claim(ClaimTypes.Role, user.Role)
        };
        var credentials = new SigningCredentials(
            signingKey, SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            issuer: _options.Issuer,
            audience: _options.Audience,
            claims: claims,
            notBefore: now.UtcDateTime,
            expires: expiresAt.UtcDateTime,
            signingCredentials: credentials);
        var encodedToken = new JwtSecurityTokenHandler().WriteToken(token);

        return new AccessTokenResponse(
            encodedToken,
            "Bearer",
            user.Id,
            user.Role,
            expiresAt.UtcDateTime);
    }

    private bool VerifyPassword(User user, string password)
    {
        try
        {
            return _passwordHasher.VerifyHashedPassword(
                user,
                user.PasswordHash,
                password) != PasswordVerificationResult.Failed;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
