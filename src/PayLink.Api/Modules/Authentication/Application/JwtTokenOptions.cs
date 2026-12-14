using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace PayLink.Api.Modules.Authentication.Application;

public sealed class JwtTokenOptions
{
    public const string SectionName = "Authentication:Jwt";

    public string? SigningKey { get; set; }
    public string Issuer { get; set; } = "PayLink";
    public string Audience { get; set; } = "PayLink.Api";
    public int AccessTokenMinutes { get; set; } = 15;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(SigningKey) &&
        Encoding.UTF8.GetByteCount(SigningKey) >= 32;

    public bool HasValidSettings =>
        IsConfigured &&
        !string.IsNullOrWhiteSpace(Issuer) &&
        !string.IsNullOrWhiteSpace(Audience) &&
        AccessTokenMinutes is >= 1 and <= 1440;

    public SymmetricSecurityKey GetSigningKey()
    {
        if (!IsConfigured)
        {
            throw new InvalidOperationException(
                "JWT signing is not configured. Set Authentication:Jwt:SigningKey to a secret of at least 32 bytes.");
        }

        return new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey!));
    }
}
