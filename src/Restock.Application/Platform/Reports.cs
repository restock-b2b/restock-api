using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Restock.Application.Abstractions;
using Restock.Application.Common;
using Restock.Domain.Entities;
using Restock.Domain.Enums;
using Restock.Domain.Ordering;

namespace Restock.Application.Platform;

// ======================================================================= reports

/// <summary>The period and side a report covers.</summary>
/// <param name="Role"><c>seller</c> (the caller's sales; the default) or <c>buyer</c> (the caller's purchases).</param>
/// <param name="From">The first day, in Georgian local time. Defaults to the 30-day period ending on <paramref name="To"/>.</param>
/// <param name="To">The last day, in Georgian local time. Defaults to today. The range is capped at 366 days.</param>
/// <param name="GroupBy"><c>day</c> (the default) or <c>month</c>.</param>
public sealed record ReportQuery(string? Role, DateOnly? From, DateOnly? To, string? GroupBy);

/// <summary>Sales of one day or month.</summary>
/// <param name="Period">The day (<c>yyyy-MM-dd</c>) or month (<c>yyyy-MM</c>).</param>
/// <param name="Orders">The number of orders placed.</param>
/// <param name="Net">Turnover after discounts, net of VAT.</param>
/// <param name="Vat">The VAT on that turnover.</param>
/// <param name="Gross">Turnover including VAT.</param>
public sealed record SalesPoint(string Period, int Orders, decimal Net, decimal Vat, decimal Gross);
/// <summary>Sales over a period, in total and per day or month.</summary>
/// <param name="From">The first day covered.</param>
/// <param name="To">The last day covered.</param>
/// <param name="Orders">The number of orders placed in the period.</param>
/// <param name="Net">Turnover after discounts, net of VAT.</param>
/// <param name="Vat">The VAT on that turnover.</param>
/// <param name="Gross">Turnover including VAT.</param>
/// <param name="Points">The figures per day or month, in chronological order. Periods without orders are omitted.</param>
public sealed record SalesSummary(DateOnly From, DateOnly To, int Orders, decimal Net, decimal Vat, decimal Gross, IReadOnlyList<SalesPoint> Points);

/// <summary>A product's sales over a period.</summary>
/// <param name="ProductId">The product ID; <see langword="null"/> if the product row no longer exists.</param>
/// <param name="Sku">The SKU, as recorded on the orders.</param>
/// <param name="Name">The product name, as recorded on the orders.</param>
/// <param name="Quantity">The total quantity ordered.</param>
/// <param name="Net">Turnover after discounts, net of VAT.</param>
/// <param name="Orders">The number of orders that included the product.</param>
public sealed record TopProduct(Guid? ProductId, string Sku, string Name, decimal Quantity, decimal Net, int Orders);

/// <summary>What one customer owes, grouped by how far past due it is.</summary>
/// <param name="Retailer">The customer.</param>
/// <param name="OpenInvoices">The number of orders with a balance outstanding.</param>
/// <param name="Outstanding">The total balance outstanding.</param>
/// <param name="NotDue">The part not yet due, including orders not yet delivered.</param>
/// <param name="Days1To30">The part 1 to 30 days overdue.</param>
/// <param name="Days31To60">The part 31 to 60 days overdue.</param>
/// <param name="Days61To90">The part 61 to 90 days overdue.</param>
/// <param name="Over90">The part more than 90 days overdue.</param>
public sealed record ReceivableRow(
    CompanyRef Retailer, int OpenInvoices, decimal Outstanding,
    decimal NotDue, decimal Days1To30, decimal Days31To60, decimal Days61To90, decimal Over90);

/// <summary>The receivables report.</summary>
/// <param name="Rows">One row per customer with a balance outstanding.</param>
/// <param name="Total">The sum over all customers.</param>
public sealed record Receivables(IReadOnlyList<ReceivableRow> Rows, ReceivableRow Total);

/// <summary>Dashboard figures for the caller's company. Read-only.</summary>
public interface IReportService
{
    /// <summary>Order count and turnover per Georgian business day or month.</summary>
    Task<SalesSummary> SalesSummaryAsync(ReportQuery query, CancellationToken ct = default);

    /// <summary>The best-selling products by net turnover.</summary>
    /// <param name="query">The period and side to report on.</param>
    /// <param name="limit">The number of products to return, from 1 to 100.</param>
    /// <param name="ct">A cancellation token.</param>
    Task<IReadOnlyList<TopProduct>> TopProductsAsync(ReportQuery query, int limit, CancellationToken ct = default);

    /// <summary>What each customer owes the caller, grouped by age.</summary>
    Task<Receivables> ReceivablesAsync(CancellationToken ct = default);
}

/// <inheritdoc cref="IReportService"/>
internal sealed class ReportService(IApplicationDbContext db, ICurrentUser user, TimeProvider clock) : IReportService
{
    /// <summary>Georgia has kept UTC+4 all year since 2005, so a fixed offset gives the local business day.</summary>
    private const int GeorgiaUtcOffsetHours = 4;

    public async Task<SalesSummary> SalesSummaryAsync(ReportQuery query, CancellationToken ct = default)
    {
        var (from, to) = Range(query);
        var byMonth = string.Equals(query.GroupBy, "month", StringComparison.OrdinalIgnoreCase);

        var rows = await Orders(query.Role, from, to)
            .Select(o => new { Local = o.PlacedAt!.Value.AddHours(GeorgiaUtcOffsetHours), o.Subtotal, o.VatTotal, o.Total })
            .GroupBy(o => new { o.Local.Year, o.Local.Month, Day = byMonth ? 1 : o.Local.Day })
            .Select(g => new { g.Key.Year, g.Key.Month, g.Key.Day, Orders = g.Count(), Net = g.Sum(x => x.Subtotal), Vat = g.Sum(x => x.VatTotal), Gross = g.Sum(x => x.Total) })
            .ToListAsync(ct);

        var points = rows
            .OrderBy(r => r.Year).ThenBy(r => r.Month).ThenBy(r => r.Day)
            .Select(r => new SalesPoint(byMonth ? $"{r.Year:0000}-{r.Month:00}" : $"{r.Year:0000}-{r.Month:00}-{r.Day:00}", r.Orders, r.Net, r.Vat, r.Gross))
            .ToList();
        return new SalesSummary(from, to, points.Sum(p => p.Orders), points.Sum(p => p.Net), points.Sum(p => p.Vat), points.Sum(p => p.Gross), points);
    }

    public async Task<IReadOnlyList<TopProduct>> TopProductsAsync(ReportQuery query, int limit, CancellationToken ct = default)
    {
        var (from, to) = Range(query);
        var orderIds = Orders(query.Role, from, to).Select(o => o.Id);
        // Aggregate and sort in SQL on an anonymous shape; EF cannot ORDER BY a member of a record
        // that was built through its constructor, so the record is made afterwards.
        var rows = await db.OrderItems.AsNoTracking()
            .Where(i => orderIds.Contains(i.OrderId))
            .GroupBy(i => new { i.ProductId, i.Sku, i.ProductName })
            .Select(g => new { g.Key.ProductId, g.Key.Sku, g.Key.ProductName, Quantity = g.Sum(i => i.Quantity), Net = g.Sum(i => i.LineNet), Orders = g.Select(i => i.OrderId).Distinct().Count() })
            .OrderByDescending(t => t.Net)
            .Take(Math.Clamp(limit, 1, 100))
            .ToListAsync(ct);
        return rows.Select(r => new TopProduct(r.ProductId, r.Sku, r.ProductName, r.Quantity, r.Net, r.Orders)).ToList();
    }

    public async Task<Receivables> ReceivablesAsync(CancellationToken ct = default)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var open = await db.Orders.AsNoTracking()
            .Where(o => o.DistributorId == user.CompanyId && OrderWorkflow.Open.Contains(o.Status)
                        && o.PaymentStatus != PaymentStatus.Paid && o.PaymentStatus != PaymentStatus.Refunded)
            .Select(o => new
            {
                o.RetailerId,
                Retailer = o.Retailer.BrandName ?? o.Retailer.LegalName,
                o.DueDate,
                Owed = o.Total - (o.Payments.Sum(p => (decimal?)p.Amount) ?? 0),
            })
            .ToListAsync(ct);

        // Ageing happens in memory: it is over open invoices only, a naturally small set.
        var rows = open
            .GroupBy(o => (o.RetailerId, o.Retailer))
            .Select(g =>
            {
                decimal Bucket(int min, int max) => g
                    .Where(o => o.DueDate is { } due && today.DayNumber - due.DayNumber is var late && late >= min && late <= max)
                    .Sum(o => o.Owed);
                return new ReceivableRow(
                    new CompanyRef(g.Key.RetailerId, g.Key.Retailer), g.Count(), g.Sum(o => o.Owed),
                    g.Where(o => o.DueDate is null || o.DueDate >= today).Sum(o => o.Owed),   // not delivered yet, or not yet due
                    Bucket(1, 30), Bucket(31, 60), Bucket(61, 90), Bucket(91, int.MaxValue));
            })
            .OrderByDescending(r => r.Outstanding)
            .ToList();

        var total = new ReceivableRow(new CompanyRef(user.CompanyId, "Total"), rows.Sum(r => r.OpenInvoices), rows.Sum(r => r.Outstanding),
            rows.Sum(r => r.NotDue), rows.Sum(r => r.Days1To30), rows.Sum(r => r.Days31To60), rows.Sum(r => r.Days61To90), rows.Sum(r => r.Over90));
        return new Receivables(rows, total);
    }

    /// <summary>Orders that count as business done: placed and not cancelled or rejected.</summary>
    private IQueryable<Order> Orders(string? role, DateOnly from, DateOnly to)
    {
        var start = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-GeorgiaUtcOffsetHours);
        var end = to.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-GeorgiaUtcOffsetHours);
        var mine = string.Equals(role, "buyer", StringComparison.OrdinalIgnoreCase)
            ? db.Orders.Where(o => o.RetailerId == user.CompanyId)
            : db.Orders.Where(o => o.DistributorId == user.CompanyId);
        return mine.AsNoTracking().Where(o => OrderWorkflow.Open.Contains(o.Status) && o.PlacedAt >= start && o.PlacedAt < end);
    }

    private (DateOnly From, DateOnly To) Range(ReportQuery q)
    {
        var to = q.To ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime.AddHours(GeorgiaUtcOffsetHours));
        var from = q.From ?? to.AddDays(-29);
        if (from > to) (from, to) = (to, from);
        if (to.DayNumber - from.DayNumber > 366) from = to.AddDays(-366);   // a report, not a data export
        return (from, to);
    }
}

// ======================================================================= audit log

/// <summary>Filters for the audit log.</summary>
/// <param name="EntityType">Only entries about this kind of entity, for example <c>order</c>.</param>
/// <param name="EntityId">Only entries about this entity.</param>
/// <param name="ActorId">Only changes made by this user.</param>
/// <param name="From">Only entries on or after this day (UTC).</param>
/// <param name="To">Only entries on or before this day (UTC).</param>
public sealed record AuditFilter(string? EntityType, Guid? EntityId, Guid? ActorId, DateOnly? From, DateOnly? To);

/// <summary>One change, as recorded in the audit log.</summary>
/// <param name="Id">The entry ID.</param>
/// <param name="Action">What was done, for example <c>create</c>, <c>approve</c> or <c>adjust</c>.</param>
/// <param name="EntityType">The kind of entity changed, for example <c>product</c>.</param>
/// <param name="EntityId">The entity changed, if it has an ID.</param>
/// <param name="Actor">The email of the user who made the change; <see langword="null"/> for system changes.</param>
/// <param name="Company">The actor's company, if any.</param>
/// <param name="Changes">The details of the change, as JSON.</param>
/// <param name="IpAddress">The client IP address the change came from, if known.</param>
/// <param name="At">When the change was made.</param>
public sealed record AuditEntry(
    Guid Id, string Action, string EntityType, Guid? EntityId, string? Actor, string? Company,
    JsonElement? Changes, string? IpAddress, DateTimeOffset At);

/// <summary>Reads the audit log.</summary>
public interface IAuditService
{
    /// <summary>
    /// Lists audit entries, newest first. Platform administrators see every entry; everyone else
    /// sees their own company's.
    /// </summary>
    Task<PagedResult<AuditEntry>> ListAsync(AuditFilter filter, PageRequest page, CancellationToken ct = default);
}

/// <inheritdoc cref="IAuditService"/>
internal sealed class AuditService(IApplicationDbContext db, ICurrentUser user) : IAuditService
{
    public async Task<PagedResult<AuditEntry>> ListAsync(AuditFilter filter, PageRequest page, CancellationToken ct = default)
    {
        // The platform sees everything; a company admin sees their own company's trail.
        var query = user.CompanyType == CompanyType.Platform
            ? db.AuditLogs.AsNoTracking()
            : db.AuditLogs.AsNoTracking().Where(a => a.CompanyId == user.CompanyId);
        if (!string.IsNullOrWhiteSpace(filter.EntityType)) query = query.Where(a => a.EntityType == filter.EntityType);
        if (filter.EntityId is { } entityId) query = query.Where(a => a.EntityId == entityId);
        if (filter.ActorId is { } actorId) query = query.Where(a => a.ActorId == actorId);
        if (filter.From is { } from) query = query.Where(a => a.CreatedAt >= from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        if (filter.To is { } to) query = query.Where(a => a.CreatedAt < to.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));

        var rows = await query.OrderByDescending(a => a.CreatedAt)
            .Select(a => new
            {
                a.Id, a.Action, a.EntityType, a.EntityId,
                Actor = a.Actor == null ? null : a.Actor.Email,
                Company = a.Company == null ? null : a.Company.BrandName ?? a.Company.LegalName,
                a.Changes, a.IpAddress, a.CreatedAt,
            })
            .ToPagedAsync(page, ct);

        return rows.Map(a => new AuditEntry(
            a.Id, a.Action, a.EntityType, a.EntityId, a.Actor, a.Company,
            a.Changes is null ? null : JsonDocument.Parse(a.Changes).RootElement.Clone(),
            a.IpAddress?.ToString(), new DateTimeOffset(a.CreatedAt, TimeSpan.Zero)));
    }
}

// ======================================================================= overdue invoices

/// <summary>Detects unpaid orders past their due date. Run periodically by a background job.</summary>
public interface IOverdueInvoices
{
    /// <summary>Marks delivered, unpaid orders past their due date as overdue and tells both sides. Returns how many.</summary>
    Task<int> MarkOverdueAsync(CancellationToken ct = default);
}

/// <inheritdoc cref="IOverdueInvoices"/>
internal sealed class OverdueInvoices(IApplicationDbContext db, INotifier notifier, TimeProvider clock) : IOverdueInvoices
{
    public async Task<int> MarkOverdueAsync(CancellationToken ct = default)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var due = await db.Orders
            .Where(o => o.Status == OrderStatus.Delivered && o.DueDate < today
                        && (o.PaymentStatus == PaymentStatus.Unpaid || o.PaymentStatus == PaymentStatus.PartiallyPaid))
            .ToListAsync(ct);

        foreach (var order in due)
        {
            order.PaymentStatus = PaymentStatus.Overdue;
            var payload = new { orderId = order.Id };
            await notifier.NotifyAsync(order.DistributorId, "payments.record", NotificationTypes.PaymentOverdue,
                $"Order {order.OrderNumber} is overdue", $"Due {order.DueDate:yyyy-MM-dd}, {order.Total:0.00} GEL", payload, ct);
            await notifier.NotifyAsync(order.RetailerId, "orders.read.own", NotificationTypes.PaymentOverdue,
                $"Payment for {order.OrderNumber} is overdue", $"It was due {order.DueDate:yyyy-MM-dd}.", payload, ct);
        }

        // A payment recorded at the same moment wins: its version check makes this save fail,
        // and the order is picked up again on the next run if it is still unpaid.
        try { await db.SaveChangesAsync(ct); }
        catch (ConcurrencyConflictException) { return 0; }
        return due.Count;
    }
}
