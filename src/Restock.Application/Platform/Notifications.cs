using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Restock.Application.Abstractions;
using Restock.Application.Common;
using Restock.Domain.Entities;

namespace Restock.Application.Platform;

/// <summary>An in-app notification.</summary>
/// <param name="Id">The notification ID.</param>
/// <param name="Type">A stable type, for example <c>order.placed</c>; see <see cref="NotificationTypes"/>. Clients choose the icon and link target by it.</param>
/// <param name="Title">A one-line summary.</param>
/// <param name="Body">Optional details.</param>
/// <param name="Payload">IDs the client needs to link to the subject, for example <c>{"orderId": "..."}</c>.</param>
/// <param name="IsRead">Whether the user has read it.</param>
/// <param name="CreatedAt">When it was created.</param>
public sealed record NotificationDto(Guid Id, string Type, string Title, string? Body, JsonElement Payload, bool IsRead, DateTimeOffset CreatedAt);

/// <summary>Stable notification types; the frontend picks the icon and the link target by these.</summary>
public static class NotificationTypes
{
    public const string CompanyApproved = "company.approved";
    public const string CompanyRejected = "company.rejected";
    public const string CompanySuspended = "company.suspended";
    public const string PartnershipRequested = "partnership.requested";
    public const string PartnershipApproved = "partnership.approved";
    public const string PartnershipRejected = "partnership.rejected";
    public const string PartnershipSuspended = "partnership.suspended";
    public const string OrderPlaced = "order.placed";
    public const string OrderStatusChanged = "order.status_changed";
    public const string PaymentRecorded = "payment.recorded";
    public const string PaymentOverdue = "payment.overdue";
    public const string WaybillActivated = "waybill.activated";
    public const string SyncFailed = "integration.sync_failed";
}

/// <summary>
/// Adds in-app notifications to the current unit of work, so they are saved - or rolled back -
/// together with the change they announce. Recipients are a company's active users who hold
/// the given permission, e.g. everyone who may approve orders. Each recipient's copy is written
/// in that recipient's language.
/// </summary>
internal interface INotifier
{
    Task NotifyAsync(Guid companyId, string permission, string type, NotificationText text, object? payload, CancellationToken ct);
}

/// <inheritdoc cref="INotifier"/>
internal sealed class Notifier(IApplicationDbContext db, TimeProvider clock) : INotifier
{
    public async Task NotifyAsync(Guid companyId, string permission, string type, NotificationText text, object? payload, CancellationToken ct)
    {
        var recipients = await db.Users
            .Where(u => u.CompanyId == companyId && u.IsActive && u.DeletedAt == null
                        && u.UserRoles.Any(ur => ur.Role.Permissions.Any(p => p.Code == permission)))
            .Select(u => new { u.Id, u.PreferredLanguage })
            .ToListAsync(ct);

        var now = clock.GetUtcNow().UtcDateTime;
        var json = JsonSerializer.Serialize(payload ?? new { }, StoredJson.Options);
        foreach (var recipient in recipients)
        {
            db.Notifications.Add(new Notification
            {
                Id = Guid.CreateVersion7(), UserId = recipient.Id, Type = type,
                Title = text.Title.In(recipient.PreferredLanguage),
                Body = text.Body?.In(recipient.PreferredLanguage),
                Payload = json, CreatedAt = now,
            });
        }
    }
}

/// <summary>The caller's own in-app notifications.</summary>
public interface INotificationService
{
    /// <summary>Lists the caller's notifications, newest first.</summary>
    Task<PagedResult<NotificationDto>> ListAsync(bool unreadOnly, PageRequest page, CancellationToken ct = default);

    /// <summary>Counts the caller's unread notifications.</summary>
    Task<int> UnreadCountAsync(CancellationToken ct = default);

    /// <summary>Marks one of the caller's notifications as read.</summary>
    Task<Result> MarkReadAsync(Guid id, CancellationToken ct = default);

    /// <summary>Marks all of the caller's notifications as read. Returns how many changed.</summary>
    Task<int> MarkAllReadAsync(CancellationToken ct = default);
}

/// <inheritdoc cref="INotificationService"/>
internal sealed class NotificationService(IApplicationDbContext db, ICurrentUser user, TimeProvider clock) : INotificationService
{
    public async Task<PagedResult<NotificationDto>> ListAsync(bool unreadOnly, PageRequest page, CancellationToken ct = default)
    {
        var query = Mine().AsNoTracking();
        if (unreadOnly) query = query.Where(n => n.ReadAt == null);
        var rows = await query.OrderByDescending(n => n.CreatedAt).ToPagedAsync(page, ct);
        return rows.Map(n => new NotificationDto(
            n.Id, n.Type, n.Title, n.Body, JsonDocument.Parse(n.Payload).RootElement.Clone(),
            n.ReadAt is not null, new DateTimeOffset(n.CreatedAt, TimeSpan.Zero)));
    }

    /// <summary>What the bell icon polls; served by ix_notifications_unread.</summary>
    public Task<int> UnreadCountAsync(CancellationToken ct = default) => Mine().CountAsync(n => n.ReadAt == null, ct);

    public async Task<Result> MarkReadAsync(Guid id, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var updated = await Mine().Where(n => n.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, n => n.ReadAt ?? now), ct);
        return updated > 0 ? Result.Success() : CommonErrors.NotFound("notification");
    }

    public Task<int> MarkAllReadAsync(CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return Mine().Where(n => n.ReadAt == null).ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, (DateTime?)now), ct);
    }

    private IQueryable<Notification> Mine() => db.Notifications.Where(n => n.UserId == user.UserId);
}
