using FluentValidation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Restock.Application.Auth;
using Restock.Application.Bootstrap;
using Restock.Application.Catalog;
using Restock.Application.Common;
using Restock.Application.Companies;
using Restock.Application.Integrations;
using Restock.Application.Ordering;
using Restock.Application.Partnerships;
using Restock.Application.Platform;
using Restock.Application.Waybills;

namespace Restock.Application;

/// <summary>Registers the Application layer.</summary>
public static class DependencyInjection
{
    /// <summary>
    /// Registers the application services, validators and options. Options are validated at
    /// startup, so a missing or invalid setting stops the application before it serves requests.
    /// </summary>
    public static IServiceCollection AddApplication(this IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<AuthOptions>()
            .Bind(config.GetSection(AuthOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<AppOptions>().Bind(config.GetSection(AppOptions.SectionName));
        services.AddOptions<PlatformAdminOptions>().Bind(config.GetSection(PlatformAdminOptions.SectionName));

        services.AddValidatorsFromAssembly(typeof(DependencyInjection).Assembly, includeInternalTypes: true);

        services.AddScoped<SecurityStamps>();
        services.AddScoped<ISecurityStampValidator>(sp => sp.GetRequiredService<SecurityStamps>());
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IAccountService, AccountService>();
        services.AddScoped<INotifier, Notifier>();
        services.AddScoped<INotificationService, NotificationService>();
        services.AddScoped<IReportService, ReportService>();
        services.AddScoped<IAuditService, AuditService>();
        services.AddScoped<IOverdueInvoices, OverdueInvoices>();
        services.AddScoped<IPlatformBootstrapper, PlatformBootstrapper>();
        services.AddScoped<ICompanyService, CompanyService>();
        services.AddScoped<IStaffService, StaffService>();
        services.AddScoped<IAddressService, AddressService>();
        services.AddScoped<IPartnershipService, PartnershipService>();
        services.AddScoped<ICategoryService, CategoryService>();
        services.AddScoped<IProductService, ProductService>();
        services.AddScoped<IPriceListService, PriceListService>();
        services.AddScoped<IInventoryService, InventoryService>();
        services.AddScoped<ICatalogService, CatalogService>();
        services.AddScoped<PriceResolver>();
        services.AddScoped<CatalogCache>();
        services.AddScoped<ICartService, CartService>();
        services.AddScoped<IOrderService, OrderService>();
        services.AddScoped<ErpConnectors>();
        services.AddScoped<IIntegrationService, IntegrationService>();
        services.AddScoped<IErpSyncService, ErpSyncService>();
        services.AddScoped<IWaybillService, WaybillService>();

        return services;
    }
}
