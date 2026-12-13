using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Asp.Versioning;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Restock.Api.Auth;
using Restock.Api.Background;
using Restock.Api.Common;
using Restock.Api.OpenApi;
using Restock.Api.RateLimiting;
using Restock.Application;
using Restock.Application.Abstractions;
using Restock.Application.Bootstrap;
using Restock.Application.Auth;
using Restock.Infrastructure;
using Restock.Infrastructure.Security;

var builder = WebApplication.CreateBuilder(args);

// ------------------------------------------------------------------ layers
builder.Services
    .AddApplication(builder.Configuration)
    .AddInfrastructure(builder.Configuration);

// -------------------------------------------------------------------- HTTP
builder.Services.AddControllers().AddJsonOptions(o =>
{
    // Enums travel as the same labels the database uses: "partially_paid", "distributor".
    o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower));
    // Money and quantities travel as strings: "1284.50".
    o.JsonSerializerOptions.Converters.Add(new DecimalStringConverter());
});

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();

// RFC 7807 bodies for every error, including unhandled exceptions; traceId is added automatically.
builder.Services.AddProblemDetails();

builder.Services
    .AddApiVersioning(o =>
    {
        o.DefaultApiVersion = new ApiVersion(1, 0);
        o.ReportApiVersions = true;                       // api-supported-versions response header
        o.ApiVersionReader = new UrlSegmentApiVersionReader();
    })
    .AddMvc()
    .AddApiExplorer(o =>
    {
        o.GroupNameFormat = "'v'VVV";
        o.SubstituteApiVersionInUrl = true;
    });

// ------------------------------------------------------------ authentication
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IOptions<JwtOptions>>((bearer, jwtOptions) =>
    {
        var jwt = jwtOptions.Value;
        bearer.MapInboundClaims = false;   // keep "sub", "role", "perm" as issued
        bearer.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt.Issuer,
            ValidAudience = jwt.Audience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey)),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            NameClaimType = JwtRegisteredClaimNames.Sub,
            RoleClaimType = RestockClaims.Role,
            // The default is 5 minutes, which silently stretches the revocation window to 20.
            ClockSkew = TimeSpan.FromSeconds(30),
        };
        // Revocation takes effect on the next request, not when the access token expires.
        bearer.Events = new JwtBearerEvents { OnTokenValidated = SecurityStampCheck.OnTokenValidatedAsync };
    });
builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
builder.Services.AddAuthorization(o => o.AddPolicy(Policies.ActiveCompany, p => p
    .RequireAuthenticatedUser()
    .RequireClaim(RestockClaims.CompanyStatus, "active")));

builder.Services.AddRestockRateLimiting(builder.Configuration);

// Behind a reverse proxy every connection comes from the proxy, so per-IP rate limits would lump all
// users together and sessions and audit entries would record the proxy's address. When enabled, the
// client address is taken from X-Forwarded-For, trusting as many hops as there are proxies in front.
// Only safe when the proxies are the sole way in (the production compose file publishes no API
// port): otherwise a client could send the header itself and pick any address.
var forwardedHeaders = builder.Configuration.GetValue("ForwardedHeaders:Enabled", false);
if (forwardedHeaders)
{
    builder.Services.Configure<ForwardedHeadersOptions>(o =>
    {
        o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        o.ForwardLimit = builder.Configuration.GetValue("ForwardedHeaders:ProxyHops", 1);
        // The proxies' addresses inside the container network are not fixed, and nothing else can
        // reach the API there, so any immediate peer counts as a proxy.
        o.KnownIPNetworks.Clear();
        o.KnownProxies.Clear();
    });
}

var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins(allowedOrigins)
    .AllowAnyHeader()
    .AllowAnyMethod()
    .AllowCredentials()));   // the React app must send the refresh cookie

builder.Services.AddHostedService<OverdueInvoicesJob>();
builder.Services.AddHostedService<SyncWorker>();

builder.Services.AddSwaggerGen();
builder.Services.ConfigureOptions<ConfigureSwaggerOptions>();

// ---------------------------------------------------------------- pipeline
var app = builder.Build();

// Creates the first platform administrator from configuration, once.
await using (var scope = app.Services.CreateAsyncScope())
    await scope.ServiceProvider.GetRequiredService<IPlatformBootstrapper>().EnsurePlatformAdminAsync();

if (forwardedHeaders) app.UseForwardedHeaders();   // first, so everything after sees the client's address
app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(o =>
    {
        foreach (var description in app.DescribeApiVersions())
            o.SwaggerEndpoint($"/swagger/{description.GroupName}/swagger.json", description.GroupName.ToUpperInvariant());
    });
}

// Off in containers: there TLS ends at the reverse proxy in front, and the API itself speaks HTTP.
if (app.Configuration.GetValue("UseHttpsRedirection", true)) app.UseHttpsRedirection();
app.UseCors();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapHealthChecks("/health").AllowAnonymous();

app.Run();

// Exposed for WebApplicationFactory in the integration tests.
public partial class Program;
