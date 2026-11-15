using System.Text.Json;
using Restock.Application.Abstractions;
using Restock.Domain.Entities;

namespace Restock.Application.Common;

/// <summary>Writes the audit log.</summary>
internal static class AuditExtensions
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Adds an audit_logs row to the current unit of work, so it is saved - or rolled back -
    /// together with the change it describes.
    /// </summary>
    public static void Audit(this IApplicationDbContext db, ICurrentUser? user, TimeProvider clock,
        string action, string entityType, Guid entityId, object? changes = null)
    {
        db.AuditLogs.Add(new AuditLog
        {
            Id = Guid.CreateVersion7(),
            ActorId = user?.UserId,
            CompanyId = user?.CompanyId,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            Changes = changes is null ? null : JsonSerializer.Serialize(changes, Json),
            IpAddress = user?.IpAddress,
            UserAgent = user?.UserAgent,
            CreatedAt = clock.GetUtcNow().UtcDateTime,
        });
    }
}
