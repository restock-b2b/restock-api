using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Restock.Domain.Entities;

namespace Restock.Application.Abstractions;

/// <summary>
/// The database as Application code sees it. Implemented by RestockDbContext in Infrastructure.
///
/// Design choice: this exposes EF Core's DbSet directly instead of wrapping every table in a
/// repository. DbSet already is a repository and unit of work; a repository layer on top of it
/// mostly re-declares LINQ. What this interface does hide is the provider: Application code
/// never sees Npgsql, connection strings, or PostgreSQL error codes.
/// </summary>
public interface IApplicationDbContext
{
    DbSet<AccountToken> AccountTokens { get; }
    DbSet<Address> Addresses { get; }
    DbSet<AuditLog> AuditLogs { get; }
    DbSet<Brand> Brands { get; }
    DbSet<Cart> Carts { get; }
    DbSet<CartItem> CartItems { get; }
    DbSet<Category> Categories { get; }
    DbSet<Company> Companies { get; }
    DbSet<IntegrationConnection> IntegrationConnections { get; }
    DbSet<IntegrationSyncRun> IntegrationSyncRuns { get; }
    DbSet<Inventory> Inventories { get; }
    DbSet<Notification> Notifications { get; }
    DbSet<Order> Orders { get; }
    DbSet<OrderItem> OrderItems { get; }
    DbSet<OrderStatusHistory> OrderStatusHistories { get; }
    DbSet<Partnership> Partnerships { get; }
    DbSet<Payment> Payments { get; }
    DbSet<Permission> Permissions { get; }
    DbSet<PriceList> PriceLists { get; }
    DbSet<PriceListItem> PriceListItems { get; }
    DbSet<Product> Products { get; }
    DbSet<ProductImage> ProductImages { get; }
    DbSet<RefreshToken> RefreshTokens { get; }
    DbSet<Role> Roles { get; }
    DbSet<User> Users { get; }
    DbSet<UserRole> UserRoles { get; }
    DbSet<Warehouse> Warehouses { get; }
    DbSet<Waybill> Waybills { get; }
    DbSet<WaybillItem> WaybillItems { get; }

    DatabaseFacade Database { get; }
    ChangeTracker ChangeTracker { get; }

    /// <exception cref="Common.UniqueConstraintViolationException">A unique constraint rejected the write.</exception>
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
