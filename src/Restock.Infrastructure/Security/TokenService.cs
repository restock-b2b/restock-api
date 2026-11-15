using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

using Restock.Application.Abstractions;
using Restock.Application.Auth;

namespace Restock.Infrastructure.Security;

/// <summary>Issues HMAC-SHA256-signed JWT access tokens and generates and hashes refresh tokens.</summary>
internal sealed class TokenService(IOptions<JwtOptions> options, TimeProvider clock) : ITokenService
{
    private readonly JwtOptions _options = options.Value;
    private readonly JsonWebTokenHandler _handler = new();
    private readonly SigningCredentials _credentials = new(
        new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.Value.SigningKey)),
        SecurityAlgorithms.HmacSha256);

    public AccessToken CreateAccessToken(TokenSubject s)
    {
        var now = clock.GetUtcNow();
        var expires = now.AddMinutes(_options.AccessTokenMinutes);

        var claims = new Dictionary<string, object>
        {
            [JwtRegisteredClaimNames.Sub] = s.UserId.ToString(),
            [JwtRegisteredClaimNames.Email] = s.Email,
            [JwtRegisteredClaimNames.Jti] = Guid.NewGuid().ToString(),
            [RestockClaims.SecurityStamp] = s.SecurityStamp.ToString(),
            [RestockClaims.CompanyId] = s.CompanyId.ToString(),
            [RestockClaims.CompanyType] = s.CompanyType,
            [RestockClaims.CompanyStatus] = s.CompanyStatus,
            [RestockClaims.Role] = s.Roles.ToArray(),
            [RestockClaims.Permission] = s.Permissions.ToArray(),
        };

        var token = _handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = _options.Issuer,
            Audience = _options.Audience,
            Claims = claims,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = expires.UtcDateTime,
            SigningCredentials = _credentials,
        });

        return new AccessToken(token, expires);
    }

    public string GenerateRefreshToken() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    public byte[] HashToken(string rawToken) => SHA256.HashData(Encoding.UTF8.GetBytes(rawToken));
}
