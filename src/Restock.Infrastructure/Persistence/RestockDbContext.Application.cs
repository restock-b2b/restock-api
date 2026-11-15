using Microsoft.EntityFrameworkCore;
using Npgsql;
using Restock.Application.Abstractions;
using Restock.Application.Common;

namespace Restock.Infrastructure.Persistence;

// The scaffolded half of this class (RestockDbContext.cs) declares the DbSets; this half
// connects it to the Application layer.
public partial class RestockDbContext : IApplicationDbContext
{
    /// <summary>
    /// Translates provider exceptions into Application ones (<see cref="ConcurrencyConflictException"/>,
    /// <see cref="UniqueConstraintViolationException"/>), so Application code never depends on Npgsql.
    /// </summary>
    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        AssignMissingIds();
        try
        {
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ConcurrencyConflictException(ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg)
        {
            throw new UniqueConstraintViolationException(pg.ConstraintName, ex);
        }
    }

    /// <summary>Safety net: a new row whose Guid key was left empty gets a UUIDv7 instead of colliding on Guid.Empty.</summary>
    private void AssignMissingIds()
    {
        ChangeTracker.DetectChanges();
        foreach (var entry in ChangeTracker.Entries().Where(e => e.State == EntityState.Added))
        {
            if (entry.Metadata.FindPrimaryKey()?.Properties is [var key] && key.ClrType == typeof(Guid)
                && entry.Property(key.Name).CurrentValue is Guid id && id == Guid.Empty)
                entry.Property(key.Name).CurrentValue = Guid.CreateVersion7();
        }
    }
}
