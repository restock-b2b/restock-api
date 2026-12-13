using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Restock.Api.Auth;
using Restock.Api.Common;
using Restock.Application.Common;
using Restock.Application.Platform;

namespace Restock.Api.Controllers.V1;

/// <summary>Your in-app notifications.</summary>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/notifications")]
[Authorize]
public sealed class NotificationsController(INotificationService notifications) : ApiControllerBase
{
    /// <summary>Lists the caller's notifications, newest first.</summary>
    /// <param name="unreadOnly">Return only unread notifications.</param>
    [HttpGet]
    public async Task<ActionResult<PagedResult<NotificationDto>>> List([FromQuery] bool unreadOnly, [FromQuery] PageRequest paging, CancellationToken ct) =>
        Ok(await notifications.ListAsync(unreadOnly, paging, ct));

    /// <summary>The number of unread notifications.</summary>
    /// <param name="Count">Unread notifications of the caller.</param>
    public sealed record UnreadCount(int Count);

    /// <summary>Gets the number of unread notifications.</summary>
    /// <remarks>Inexpensive (served by a partial index on unread rows), so it is safe to poll.</remarks>
    [HttpGet("unread-count")]
    public async Task<ActionResult<UnreadCount>> Unread(CancellationToken ct) => Ok(new UnreadCount(await notifications.UnreadCountAsync(ct)));

    /// <summary>Marks a notification as read.</summary>
    /// <response code="204">The notification is marked as read.</response>
    /// <response code="404">No such notification belongs to the caller.</response>
    [HttpPost("{id:guid}/read")]
    public async Task<IActionResult> MarkRead(Guid id, CancellationToken ct) => NoContentOrProblem(await notifications.MarkReadAsync(id, ct));

    /// <summary>Marks all of the caller's notifications as read.</summary>
    [HttpPost("read-all")]
    public async Task<ActionResult<UnreadCount>> MarkAllRead(CancellationToken ct)
    {
        await notifications.MarkAllReadAsync(ct);
        return Ok(new UnreadCount(0));
    }
}

/// <summary>Dashboard figures. Sales are grouped by Georgian business day (UTC+4).</summary>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/reports")]
[HasPermission("orders.read.own")]
public sealed class ReportsController(IReportService reports) : ApiControllerBase
{
    /// <summary>Gets order count and turnover per day or month.</summary>
    /// <remarks>
    /// <c>role=seller</c> (default) reports sales, <c>role=buyer</c> purchases. Defaults to the last 30
    /// days. Days are Georgian business days (UTC+4).
    /// </remarks>
    [HttpGet("sales-summary")]
    public async Task<ActionResult<SalesSummary>> Sales([FromQuery] ReportQuery query, CancellationToken ct) =>
        Ok(await reports.SalesSummaryAsync(query, ct));

    /// <summary>Lists the best-selling products by net turnover.</summary>
    /// <param name="query">The period and side to report on.</param>
    /// <param name="limit">The number of products to return, from 1 to 100. Defaults to 10.</param>
    [HttpGet("top-products")]
    public async Task<ActionResult<IReadOnlyList<TopProduct>>> TopProducts([FromQuery] ReportQuery query, [FromQuery] int limit = 10, CancellationToken ct = default) =>
        Ok(await reports.TopProductsAsync(query, limit, ct));

    /// <summary>Gets what each customer owes the caller, grouped by age.</summary>
    /// <remarks>Buckets: not yet due, 1-30, 31-60, 61-90, and more than 90 days overdue.</remarks>
    [HttpGet("receivables")]
    [HasPermission("payments.record")]
    public async Task<ActionResult<Receivables>> Receivables(CancellationToken ct) => Ok(await reports.ReceivablesAsync(ct));
}

/// <summary>Who changed what. Company admins see their own company; the platform sees everything.</summary>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/audit-logs")]
[HasPermission("audit.read")]
public sealed class AuditLogsController(IAuditService audit) : ApiControllerBase
{
    /// <summary>Lists audit log entries, newest first.</summary>
    /// <remarks>
    /// Each entry records who made a change, to which entity, and from which IP address. Company
    /// administrators see their own company's entries; platform administrators see all of them.
    /// </remarks>
    [HttpGet]
    public async Task<ActionResult<PagedResult<AuditEntry>>> List([FromQuery] AuditFilter filter, [FromQuery] PageRequest paging, CancellationToken ct) =>
        Ok(await audit.ListAsync(filter, paging, ct));
}
