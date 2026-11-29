// Hand-written model configuration that the scaffolder could not produce.
// The PostgreSQL enum types themselves are registered with Npgsql via MapEnum in
// DependencyInjection.AddInfrastructure.
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Restock.Domain.Entities;

namespace Restock.Infrastructure.Persistence;

public partial class RestockDbContext
{
    partial void OnModelCreatingPartial(ModelBuilder modelBuilder)
    {
        // Primary keys are UUIDv7 created in C# (Guid.CreateVersion7), not by the database default.
        // This must be declared: if EF believed the database generates keys, a new child added
        // through a tracked parent's collection (order.OrderStatusHistories.Add(...)) would carry
        // a key and be mistaken for an existing row - EF would UPDATE instead of INSERT.
        // The DEFAULT uuidv7() stays in the schema for rows inserted by hand-written SQL.
        foreach (var entity in modelBuilder.Model.GetEntityTypes())
            if (entity.FindPrimaryKey()?.Properties is [var key] && key.ClrType == typeof(Guid))
                key.ValueGenerated = ValueGenerated.Never;

        // Optimistic concurrency on orders via PostgreSQL's system column xmin, which changes on
        // every update. Two managers acting on the same order: the second save fails cleanly.
        modelBuilder.Entity<Order>().Property<uint>("Version").IsRowVersion();

        // Enum columns cannot be scaffolded (EF has no way to invent the CLR enum).
        modelBuilder.Entity<Company>().Property(x => x.Type).HasColumnName("type");
        modelBuilder.Entity<Company>().Property(x => x.Status).HasColumnName("status");
        modelBuilder.Entity<RefreshToken>().Property(x => x.RevokedReason).HasColumnName("revoked_reason");
        modelBuilder.Entity<AccountToken>().Property(x => x.Purpose).HasColumnName("purpose");
        modelBuilder.Entity<Partnership>().Property(x => x.Status).HasColumnName("status");
        modelBuilder.Entity<Product>().Property(x => x.Unit).HasColumnName("unit");
        modelBuilder.Entity<Cart>().Property(x => x.Status).HasColumnName("status");
        modelBuilder.Entity<Order>().Property(x => x.Status).HasColumnName("status");
        modelBuilder.Entity<Order>().Property(x => x.PaymentStatus).HasColumnName("payment_status");
        modelBuilder.Entity<OrderItem>().Property(x => x.Unit).HasColumnName("unit");
        modelBuilder.Entity<OrderStatusHistory>().Property(x => x.FromStatus).HasColumnName("from_status");
        modelBuilder.Entity<OrderStatusHistory>().Property(x => x.ToStatus).HasColumnName("to_status");
        modelBuilder.Entity<Payment>().Property(x => x.Method).HasColumnName("method");
        modelBuilder.Entity<IntegrationConnection>().Property(x => x.Provider).HasColumnName("provider");
        modelBuilder.Entity<IntegrationSyncRun>().Property(x => x.Entity).HasColumnName("entity");
        modelBuilder.Entity<IntegrationSyncRun>().Property(x => x.Status).HasColumnName("status");
        modelBuilder.Entity<Waybill>().Property(x => x.Status).HasColumnName("status");
        modelBuilder.Entity<User>().Property(x => x.PreferredLanguage).HasColumnName("preferred_language");
    }
}
