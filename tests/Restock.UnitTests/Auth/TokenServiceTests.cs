using System.Text;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Restock.Application.Abstractions;
using Restock.Application.Auth;
using Restock.Infrastructure.Security;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace Restock.UnitTests.Auth;

public sealed class TokenServiceTests
{
    private static readonly JwtOptions Jwt = new()
    {
        Issuer = "restock-api",
        Audience = "restock-web",
        SigningKey = "unit-test-signing-key-unit-test-signing-key",
        AccessTokenMinutes = 15,
    };

    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);

    private TokenService Create(JwtOptions? options = null) => new(MsOptions.Create(options ?? Jwt), _clock);

    [Fact]
    public void Refresh_tokens_are_random_and_their_hash_fits_the_column()
    {
        var service = Create();
        var a = service.GenerateRefreshToken();
        var b = service.GenerateRefreshToken();

        Assert.NotEqual(a, b);
        Assert.Equal(43, a.Length);                                  // 32 bytes, base64url, no padding
        Assert.Equal(32, service.HashToken(a).Length);               // CHECK (octet_length(token_hash) = 32)
        Assert.Equal(service.HashToken(a), service.HashToken(a));    // deterministic, so it can be looked up
    }

    [Fact]
    public async Task Access_token_validates_and_carries_company_and_permission_claims()
    {
        var subject = Subject(["orders.approve", "products.write"]);

        var token = Create().CreateAccessToken(subject);
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(token.Token, ValidationParameters());

        Assert.True(result.IsValid, result.Exception?.Message);
        Assert.Equal(subject.CompanyId.ToString(), result.Claims[RestockClaims.CompanyId]);
        var permissions = ((IEnumerable<object>)result.Claims[RestockClaims.Permission]).Select(p => p.ToString());
        Assert.Equal(["orders.approve", "products.write"], permissions);
        Assert.Equal(_clock.GetUtcNow().AddMinutes(15), token.ExpiresAt);
    }

    [Fact]
    public async Task Access_token_signed_with_another_key_is_rejected()
    {
        var forged = Create(new JwtOptions
        {
            Issuer = Jwt.Issuer,
            Audience = Jwt.Audience,
            SigningKey = "an-attackers-key-an-attackers-key-0000000",
        }).CreateAccessToken(Subject([]));

        var result = await new JsonWebTokenHandler().ValidateTokenAsync(forged.Token, ValidationParameters());

        Assert.False(result.IsValid);
    }

    [Fact]
    public async Task Access_token_is_rejected_after_it_expires()
    {
        var token = Create().CreateAccessToken(Subject([]));
        _clock.Advance(TimeSpan.FromMinutes(16));

        var result = await new JsonWebTokenHandler().ValidateTokenAsync(token.Token, ValidationParameters());

        Assert.False(result.IsValid);
    }

    private static TokenSubject Subject(string[] permissions) => new(
        Guid.NewGuid(), "nika@restock.ge", Guid.NewGuid(), Guid.NewGuid(), "distributor", "active",
        ["distributor_admin"], permissions);

    private TokenValidationParameters ValidationParameters() => new()
    {
        ValidIssuer = Jwt.Issuer,
        ValidAudience = Jwt.Audience,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Jwt.SigningKey)),
        ClockSkew = TimeSpan.Zero,
        // validate lifetime against the fake clock, not the machine clock
        LifetimeValidator = (_, expires, _, _) => expires > _clock.GetUtcNow().UtcDateTime,
    };
}
