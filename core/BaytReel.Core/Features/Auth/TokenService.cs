using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace BaytReel.Core.Features.Auth;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    public string Issuer { get; set; } = "baytreel";

    public string Audience { get; set; } = "baytreel";

    /// <summary>HMAC-SHA256 key, at least 32 characters. Set from the environment in production.</summary>
    [Required, MinLength(32)]
    public string SigningKey { get; set; } = "";

    /// <summary>Staff stay signed in for this long (no refresh tokens yet).</summary>
    public TimeSpan Lifetime { get; set; } = TimeSpan.FromDays(14);

    public SymmetricSecurityKey GetSecurityKey() => new(Encoding.UTF8.GetBytes(SigningKey));
}

public sealed record AccessToken(string Token, DateTimeOffset ExpiresAt);

public static class SessionClaims
{
    /// <summary>The <see cref="UserSession"/> id; a token whose session is revoked or gone is refused.</summary>
    public const string SessionId = "sid";
}

/// <summary>Tokens name the user only; the agency is chosen per request (X-Agency-Id) and checked against memberships.</summary>
public sealed class TokenService(IOptions<JwtOptions> options, TimeProvider time)
{
    private readonly JwtOptions _options = options.Value;
    private readonly JsonWebTokenHandler _handler = new();

    public TimeSpan Lifetime => _options.Lifetime;

    public AccessToken CreateFor(Guid userId, Guid sessionId, DateTimeOffset expiresAt)
    {
        var now = time.GetUtcNow();

        var token = _handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = _options.Issuer,
            Audience = _options.Audience,
            Subject = new ClaimsIdentity([
                new Claim(JwtRegisteredClaimNames.Sub, userId.ToString()),
                new Claim(SessionClaims.SessionId, sessionId.ToString()),
            ]),
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = expiresAt.UtcDateTime,
            SigningCredentials = new SigningCredentials(_options.GetSecurityKey(), SecurityAlgorithms.HmacSha256),
        });

        return new AccessToken(token, expiresAt);
    }
}
