using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using PayLink.Api.Data;

namespace PayLink.Api.Modules.Authentication.Application;

public sealed record CreateAccessTokenRequest(
    Guid? UserId,
    string Password,
    string? EmailAddress = null,
    string? MobileNumber = null);

public sealed record AccessTokenResponse(
    string AccessToken,
    string TokenType,
    Guid UserId,
    string Role,
    DateTime ExpiresAtUtc);

public sealed record CurrentUserResponse(
    Guid UserId,
    string Name,
    string Role,
    string? MobileNumber,
    string? EmailAddress);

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
        var identifierCount = (request.UserId.HasValue ? 1 : 0) +
                              (!string.IsNullOrWhiteSpace(request.EmailAddress) ? 1 : 0) +
                              (!string.IsNullOrWhiteSpace(request.MobileNumber) ? 1 : 0);
        if (identifierCount != 1 || string.IsNullOrWhiteSpace(request.Password))
        {
            return null;
        }

        if (_options.AccessTokenMinutes is < 1 or > 1440)
        {
            throw new InvalidOperationException(
                "JWT access-token lifetime must be between 1 and 1440 minutes.");
        }

        var userId = await ResolveUserIdAsync(request, cancellationToken);
        var user = userId is null
            ? null
            : await _db.Users.SingleOrDefaultAsync(
                candidate => candidate.Id == userId.Value,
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

    public async Task<CurrentUserResponse?> GetCurrentUserAsync(
        ClaimsPrincipal principal,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var nameIdentifier = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        var subject = principal.FindFirstValue("sub");
        if (nameIdentifier is not null && subject is not null && nameIdentifier != subject)
        {
            return null;
        }

        var idValue = nameIdentifier ?? subject;
        var roleClaim = principal.FindFirstValue(ClaimTypes.Role) ?? principal.FindFirstValue("role");
        if (!Guid.TryParse(idValue, out var userId) || userId == Guid.Empty ||
            string.IsNullOrWhiteSpace(roleClaim))
        {
            return null;
        }

        var user = await _db.Users.AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == userId, cancellationToken);
        if (user is null ||
            string.Equals(user.Role, "System", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(user.Role, roleClaim, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var customer = string.Equals(user.Role, "Customer", StringComparison.OrdinalIgnoreCase)
            ? await _db.Customers.AsNoTracking()
                .SingleOrDefaultAsync(candidate => candidate.UserId == user.Id, cancellationToken)
            : null;

        return new CurrentUserResponse(
            user.Id,
            user.Name,
            user.Role,
            customer?.MobileNumber,
            customer?.EmailAddress);
    }

    private async Task<Guid?> ResolveUserIdAsync(
        CreateAccessTokenRequest request,
        CancellationToken cancellationToken)
    {
        if (request.UserId is { } userId)
        {
            return userId == Guid.Empty ? null : userId;
        }

        if (!string.IsNullOrWhiteSpace(request.EmailAddress))
        {
            var email = request.EmailAddress.Trim().ToUpperInvariant();
            var matches = await _db.Customers.AsNoTracking()
                .Where(customer =>
                    customer.EmailAddress != null &&
                    customer.EmailAddress.Trim().ToUpper() == email)
                .Select(customer => customer.UserId)
                .Take(2)
                .ToArrayAsync(cancellationToken);
            return matches.Length == 1 ? matches[0] : null;
        }

        if (!TryNormalizeMobile(request.MobileNumber, out var mobile))
        {
            return null;
        }

        var mobileMatches = await _db.Customers.AsNoTracking()
            .Where(customer => customer.MobileNumber == mobile)
            .Select(customer => customer.UserId)
            .Take(2)
            .ToArrayAsync(cancellationToken);
        return mobileMatches.Length == 1 ? mobileMatches[0] : null;
    }

    private static bool TryNormalizeMobile(string? value, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        if (!trimmed.StartsWith("+", StringComparison.Ordinal) &&
            !trimmed.StartsWith("00", StringComparison.Ordinal))
        {
            return false;
        }

        var digits = new string(trimmed.Where(char.IsDigit).ToArray());
        if (trimmed.StartsWith("00", StringComparison.Ordinal))
        {
            digits = digits[2..];
        }

        if (digits.Length is < 8 or > 15 || digits[0] == '0')
        {
            return false;
        }

        normalized = $"+{digits}";
        return true;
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
