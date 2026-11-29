using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Restock.Application.Abstractions;
using Restock.Domain.Enums;
using Restock.Infrastructure.Caching;
using Restock.Infrastructure.Integrations;
using Restock.Infrastructure.Messaging;
using Restock.Infrastructure.Persistence;
using Restock.Infrastructure.Storage;
using Restock.Infrastructure.Security;

namespace Restock.Infrastructure;

/// <summary>Registers the Infrastructure layer.</summary>
public static class DependencyInjection
{
    /// <summary>
    /// Registers persistence (EF Core with Npgsql), caching, security, email, file storage and
    /// integrations, binding and validating their configuration.
    /// </summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        var connectionString = config.GetConnectionString("Restock")
            ?? throw new InvalidOperationException(
                "Connection string 'Restock' is missing. Set it with: dotnet user-secrets set \"ConnectionStrings:Restock\" \"Host=...\"");

        services.AddDbContext<RestockDbContext>(options => options.UseNpgsql(connectionString, npgsql =>
        {
            // Registers each PostgreSQL enum type with both Npgsql and EF Core.
            npgsql.MapEnum<CompanyType>("company_type");
            npgsql.MapEnum<CompanyStatus>("company_status");
            npgsql.MapEnum<PartnershipStatus>("partnership_status");
            npgsql.MapEnum<RevokeReason>("revoke_reason");
            npgsql.MapEnum<AccountTokenPurpose>("account_token_purpose");
            npgsql.MapEnum<UnitOfMeasure>("unit_of_measure");
            npgsql.MapEnum<CartStatus>("cart_status");
            npgsql.MapEnum<OrderStatus>("order_status");
            npgsql.MapEnum<PaymentStatus>("payment_status");
            npgsql.MapEnum<PaymentMethod>("payment_method");
            npgsql.MapEnum<WaybillStatus>("waybill_status");
            npgsql.MapEnum<IntegrationProvider>("integration_provider");
            npgsql.MapEnum<SyncEntity>("sync_entity");
            npgsql.MapEnum<SyncStatus>("sync_status");
            npgsql.MapEnum<Language>("ui_language");
        }));
        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<RestockDbContext>());

        services.AddOptions<JwtOptions>()
            .Bind(config.GetSection(JwtOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();   // a missing signing key fails at startup, not on the first login

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IPasswordHasher, BCryptPasswordHasher>();
        services.AddSingleton<ITokenService, TokenService>();

        services.AddScoped<IInventoryLocking, PostgresInventoryLocking>();
        services.AddScoped<IOrderNumberGenerator, PostgresOrderNumberGenerator>();
        services.AddSingleton<IProductSearch, PostgresProductSearch>();

        // Redis when configured; process memory otherwise (single instance, lost on restart).
        // Everything above IDistributedCache - catalog cache, idempotency keys - is the same either way.
        if (config.GetConnectionString("Redis") is { Length: > 0 } redis)
        {
            services.AddStackExchangeRedisCache(o =>
            {
                o.Configuration = redis;
                o.InstanceName = "restock:";
            });
        }
        else
        {
            services.AddDistributedMemoryCache();
        }
        services.AddSingleton<IAppCache, AppCache>();
        services.AddSingleton<IIdempotencyStore, DistributedIdempotencyStore>();
        // Email: queued, then sent in the background by Resend (or written to the log without an API key).
        var email = config.GetSection(EmailOptions.SectionName).Get<EmailOptions>() ?? new EmailOptions();
        services.AddOptions<EmailOptions>().Bind(config.GetSection(EmailOptions.SectionName));
        services.AddSingleton<EmailQueue>();
        services.TryAddSingleton<IEmailSender, QueuedEmailSender>();
        services.AddHostedService<EmailDispatcher>();
        if (!string.IsNullOrWhiteSpace(email.Resend.ApiKey))
        {
            services.AddHttpClient<IEmailTransport, ResendEmailTransport>(client => ResendEmailTransport.Configure(client, email))
                .AddStandardResilienceHandler();   // retries 429/5xx/timeouts; safe thanks to the idempotency key
        }
        else
        {
            services.AddScoped<IEmailTransport, LoggingEmailTransport>();
        }

        // File storage: RustFS / any S3-compatible service when configured.
        var storage = config.GetSection(StorageOptions.SectionName).Get<StorageOptions>() ?? new StorageOptions();
        services.AddOptions<StorageOptions>().Bind(config.GetSection(StorageOptions.SectionName));
        if (storage.IsConfigured) services.AddSingleton<IFileStorage, S3FileStorage>();
        else services.AddSingleton<IFileStorage, UnconfiguredFileStorage>();

        // External systems. Credentials are encrypted at rest; the key is required at startup.
        services.AddOptions<IntegrationsOptions>()
            .Bind(config.GetSection(IntegrationsOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<ICredentialProtector, AesGcmCredentialProtector>();
        services.AddSingleton<ISyncQueue, ChannelSyncQueue>();
        if (config.GetValue<bool>($"{IntegrationsOptions.SectionName}:{nameof(IntegrationsOptions.UseSimulators)}"))
        {
            services.AddSingleton<IErpConnector, SimulatedErpConnector>();
            services.AddSingleton<IWaybillGateway, SimulatedRsGeGateway>();   // keeps state: one instance
        }
        services.TryAddSingleton<IWaybillGateway, UnconfiguredRsGeGateway>();
        // Real connectors register here as they are written, e.g.:
        // services.AddHttpClient<IErpConnector, FinaConnector>(...).AddStandardResilienceHandler();

        services.AddHealthChecks()
            .AddDbContextCheck<RestockDbContext>("database")
            .AddCheck<CacheHealthCheck>("cache")
            .AddCheck<StorageHealthCheck>("storage");

        return services;
    }
}
