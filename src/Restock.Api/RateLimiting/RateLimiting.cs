using System.ComponentModel.DataAnnotations;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;

namespace Restock.Api.RateLimiting;

/// <summary>Names of the rate-limiting policies, for <c>[EnableRateLimiting]</c>.</summary>
public static class RateLimitPolicies
{
    /// <summary>
    /// Endpoints that accept credentials or send email: login, registration, invitation acceptance,
    /// email resend, and the password endpoints. Slows password guessing and email flooding. Per client IP.
    /// </summary>
    public const string Credentials = "credentials";

    /// <summary>Refresh: generous, since every open tab refreshes every few minutes.</summary>
    public const string Refresh = "refresh";
}

/// <summary>Rate-limiting settings (configuration section <c>RateLimiting</c>).</summary>
public sealed class RateLimitingOptions
{
    public const string SectionName = "RateLimiting";

    /// <summary>Requests per minute per client IP to the <see cref="RateLimitPolicies.Credentials"/> endpoints.</summary>
    [Range(1, 100_000)] public int CredentialsPerMinute { get; init; } = 10;

    /// <summary>Requests per minute per client IP to the refresh endpoint.</summary>
    [Range(1, 100_000)] public int RefreshPerMinute { get; init; } = 60;
}

/// <summary>Registers the rate-limiting policies.</summary>
public static class RateLimitingSetup
{
    /// <summary>Registers the policies in <see cref="RateLimitPolicies"/>. Rejected requests receive 429.</summary>
    public static IServiceCollection AddRestockRateLimiting(this IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<RateLimitingOptions>()
            .Bind(config.GetSection(RateLimitingOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        return services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(RateLimitPolicies.Credentials, ctx => PerIp(ctx, o => o.CredentialsPerMinute));
            options.AddPolicy(RateLimitPolicies.Refresh, ctx => PerIp(ctx, o => o.RefreshPerMinute));
        });
    }

    // Behind a reverse proxy RemoteIpAddress is the proxy until UseForwardedHeaders is configured (stage 7).
    private static RateLimitPartition<string> PerIp(HttpContext ctx, Func<RateLimitingOptions, int> limit)
    {
        var permits = limit(ctx.RequestServices.GetRequiredService<IOptions<RateLimitingOptions>>().Value);
        return RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permits,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            });
    }
}
