using Microsoft.EntityFrameworkCore;
using Restock.Application.Abstractions;
using Restock.Domain.Entities;

namespace Restock.Application.Auth;

/// <summary>
/// Validates the security stamp carried by an access token, so that revoking a user's access takes
/// effect on their next request rather than when their access token expires.
/// </summary>
public interface ISecurityStampValidator
{
    /// <summary>
    /// Whether <paramref name="stamp"/> is the user's current security stamp. Returns
    /// <see langword="false"/> for a deleted or unknown user.
    /// </summary>
    Task<bool> IsCurrentAsync(Guid userId, Guid stamp, CancellationToken ct = default);
}

/// <summary>
/// Reads and rotates security stamps. Rotating a user's stamp invalidates every access token issued
/// to them before the rotation.
/// </summary>
/// <remarks>
/// The current stamp is checked on every authenticated request, so it is cached (see
/// <see cref="Ttl"/>). Rotation removes the cached value once the change is committed, so the next
/// request sees the new stamp. The TTL bounds the one remaining gap: a request that read the old
/// stamp just before the commit and cached it just after the removal.
/// </remarks>
internal sealed class SecurityStamps(IApplicationDbContext db, IAppCache cache) : ISecurityStampValidator
{
    /// <summary>How long a stamp may be served from the cache.</summary>
    internal static readonly TimeSpan Ttl = TimeSpan.FromMinutes(1);

    internal static string CacheKey(Guid userId) => $"auth:sstamp:{userId:N}";

    public async Task<bool> IsCurrentAsync(Guid userId, Guid stamp, CancellationToken ct = default)
    {
        // Guid.Empty stands for "no such user": it is cached too, and no issued token carries it.
        var current = await cache.GetOrCreateAsync(CacheKey(userId), c =>
            db.Users.AsNoTracking()
                .Where(u => u.Id == userId && u.DeletedAt == null)
                .Select(u => u.SecurityStamp)
                .SingleOrDefaultAsync(c), Ttl, ct);
        return current != Guid.Empty && current == stamp;
    }

    /// <summary>
    /// Gives the selected users a new security stamp, in the current transaction if there is one.
    /// Call <see cref="ForgetAsync"/> with the returned IDs after the transaction commits.
    /// </summary>
    /// <returns>The IDs of the users whose stamp was rotated.</returns>
    public async Task<IReadOnlyList<Guid>> RotateAsync(IQueryable<User> users, CancellationToken ct)
    {
        var ids = await users.Select(u => u.Id).ToListAsync(ct);
        if (ids.Count > 0)
            await db.Users.Where(u => ids.Contains(u.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.SecurityStamp, Guid.NewGuid()), ct);
        return ids;
    }

    /// <summary>Removes cached stamps, so the next request reads the current one from the database.</summary>
    public async Task ForgetAsync(IEnumerable<Guid> userIds, CancellationToken ct)
    {
        foreach (var id in userIds) await cache.RemoveAsync(CacheKey(id), ct);
    }
}
