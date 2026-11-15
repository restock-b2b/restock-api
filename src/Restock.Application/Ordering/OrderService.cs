using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Restock.Application.Abstractions;
using Restock.Application.Catalog;
using Restock.Application.Common;
using Restock.Application.Companies;
using Restock.Application.Platform;
using Restock.Domain.Entities;
using Restock.Domain.Enums;
using Restock.Domain.Ordering;

namespace Restock.Application.Ordering;

/// <summary>
/// Orders as both parties see them: reading, status transitions with their stock effects, and
/// payments. Legal transitions are defined by <see cref="OrderWorkflow"/>; every change is
/// version-checked, so concurrent edits fail with a conflict instead of overwriting each other.
/// </summary>
public interface IOrderService
{
    /// <summary>Lists orders the caller's company is a party to (all orders for platform administrators).</summary>
    Task<PagedResult<OrderSummary>> ListAsync(OrderFilter filter, PageRequest page, CancellationToken ct = default);

    /// <summary>Gets an order with the actions the caller may take on it now.</summary>
    Task<Result<OrderDetail>> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>Gets the status history of an order, oldest first.</summary>
    Task<Result<IReadOnlyList<OrderHistoryEntry>>> HistoryAsync(Guid id, CancellationToken ct = default);

    /// <summary>The distributor accepts a placed order.</summary>
    Task<Result<OrderDetail>> ConfirmAsync(Guid id, string? note, CancellationToken ct = default);

    /// <summary>The distributor declines a placed order, releasing its reserved stock.</summary>
    Task<Result<OrderDetail>> RejectAsync(Guid id, string? reason, CancellationToken ct = default);

    /// <summary>Either party cancels, within the limits of the workflow, releasing the reserved stock.</summary>
    Task<Result<OrderDetail>> CancelAsync(Guid id, string? reason, CancellationToken ct = default);

    /// <summary>
    /// Moves an order through fulfilment: <c>preparing</c>, <c>shipped</c> (consumes the reserved
    /// stock) or <c>delivered</c> (sets the due date).
    /// </summary>
    Task<Result<OrderDetail>> AdvanceAsync(Guid id, AdvanceOrderCommand command, CancellationToken ct = default);

    /// <summary>Lists the payments recorded against an order.</summary>
    Task<Result<IReadOnlyList<PaymentDto>>> ListPaymentsAsync(Guid id, CancellationToken ct = default);

    /// <summary>The distributor records a payment, up to the balance due, and the payment status is recalculated.</summary>
    Task<Result<OrderDetail>> RecordPaymentAsync(Guid id, RecordPaymentCommand command, CancellationToken ct = default);
}

/// <inheritdoc cref="IOrderService"/>
internal sealed class OrderService(
    IApplicationDbContext db,
    ICurrentUser user,
    IInventoryLocking locking,
    IValidator<RecordPaymentCommand> paymentValidator,
    INotifier notifier,
    CatalogCache catalogCache,
    TimeProvider clock) : IOrderService
{
    private static readonly OrderStatus[] FulfilmentSteps = [OrderStatus.Preparing, OrderStatus.Shipped, OrderStatus.Delivered];

    // ------------------------------------------------------------------- read
    public Task<PagedResult<OrderSummary>> ListAsync(OrderFilter filter, PageRequest page, CancellationToken ct = default)
    {
        var me = user.CompanyId;
        var query = filter.Role?.ToLowerInvariant() switch
        {
            "buyer" => db.Orders.Where(o => o.RetailerId == me),
            "seller" => db.Orders.Where(o => o.DistributorId == me),
            _ => Visible(),
        };
        if (filter.Status is { } status) query = query.Where(o => o.Status == status);
        if (filter.From is { } from) query = query.Where(o => o.PlacedAt >= from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        if (filter.To is { } to) query = query.Where(o => o.PlacedAt < to.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        if (!string.IsNullOrWhiteSpace(filter.Q)) query = query.Where(o => o.OrderNumber.Contains(filter.Q.Trim().ToUpper()));

        var today = Today();
        return query.AsNoTracking()
            .OrderByDescending(o => o.PlacedAt).ThenByDescending(o => o.CreatedAt)
            .Select(o => new OrderSummary(
                o.Id, o.OrderNumber, o.Status, o.PaymentStatus,
                new CompanyRef(o.RetailerId, o.Retailer.BrandName ?? o.Retailer.LegalName),
                new CompanyRef(o.DistributorId, o.Distributor.BrandName ?? o.Distributor.LegalName),
                o.Currency, o.Total, o.OrderItems.Count,
                o.PlacedAt == null ? null : new DateTimeOffset(o.PlacedAt.Value, TimeSpan.Zero),
                o.DueDate,
                o.DueDate < today && o.PaymentStatus != PaymentStatus.Paid && o.PaymentStatus != PaymentStatus.Refunded))
            .ToPagedAsync(page, ct);
    }

    public async Task<Result<OrderDetail>> GetAsync(Guid id, CancellationToken ct = default)
    {
        var o = await Visible().AsNoTracking()
            .Include(x => x.Retailer).Include(x => x.Distributor)
            .Include(x => x.DeliveryAddress).Include(x => x.Warehouse)
            .Include(x => x.OrderItems)
            .SingleOrDefaultAsync(x => x.Id == id, ct);
        if (o is null) return OrderErrors.NotFound;

        var paid = await db.Payments.Where(p => p.OrderId == id).SumAsync(p => (decimal?)p.Amount, ct) ?? 0;
        var party = PartyOf(o);
        var balance = Math.Max(0, o.Total - paid);
        return new OrderDetail(
            o.Id, o.OrderNumber, o.Status, o.PaymentStatus,
            party switch { OrderParty.Distributor => "seller", OrderParty.Retailer => "buyer", _ => "observer" },
            new CompanyRef(o.RetailerId, o.Retailer.BrandName ?? o.Retailer.LegalName),
            new CompanyRef(o.DistributorId, o.Distributor.BrandName ?? o.Distributor.LegalName),
            o.DeliveryAddress is null ? null : AddressService.ToDto(o.DeliveryAddress),
            o.Warehouse?.Name,
            o.Currency, o.Subtotal, o.DiscountTotal, o.VatTotal, o.Total, paid, balance,
            o.PaymentTermDays, o.DueDate, o.DueDate < Today() && balance > 0,
            o.RequestedDeliveryDate, o.CustomerNote,
            party == OrderParty.Distributor ? o.InternalNote : null,   // never shown to the buyer
            o.CancelReason,
            Utc(o.PlacedAt), Utc(o.ConfirmedAt), Utc(o.ShippedAt), Utc(o.DeliveredAt), Utc(o.CancelledAt),
            o.OrderItems.OrderBy(i => i.ProductName).Select(i => new OrderLineDto(
                i.ProductId, i.Sku, i.ProductName, i.Barcode, i.Unit, i.Quantity, i.UnitPrice,
                i.DiscountPercent, i.VatRate, i.LineNet, i.LineVat, i.LineTotal)).ToList(),
            party is { } p ? OrderWorkflow.NextFor(o.Status, p).Where(to => MayPerform(p, to)).ToList() : []);
    }

    public async Task<Result<IReadOnlyList<OrderHistoryEntry>>> HistoryAsync(Guid id, CancellationToken ct = default)
    {
        if (!await Visible().AnyAsync(o => o.Id == id, ct)) return OrderErrors.NotFound;
        return await db.OrderStatusHistories.AsNoTracking().Where(h => h.OrderId == id).OrderBy(h => h.CreatedAt)
            .Select(h => new OrderHistoryEntry(
                h.FromStatus, h.ToStatus,
                h.ChangedByUser == null ? null : h.ChangedByUser.FirstName + " " + h.ChangedByUser.LastName,
                h.Note, new DateTimeOffset(h.CreatedAt, TimeSpan.Zero)))
            .ToListAsync(ct);
    }

    // ------------------------------------------------------------ transitions
    public Task<Result<OrderDetail>> ConfirmAsync(Guid id, string? note, CancellationToken ct = default) =>
        TransitionAsync(id, OrderStatus.Confirmed, note, ct);

    public Task<Result<OrderDetail>> RejectAsync(Guid id, string? reason, CancellationToken ct = default) =>
        TransitionAsync(id, OrderStatus.Rejected, reason, ct);

    public Task<Result<OrderDetail>> CancelAsync(Guid id, string? reason, CancellationToken ct = default) =>
        TransitionAsync(id, OrderStatus.Cancelled, reason, ct);

    public async Task<Result<OrderDetail>> AdvanceAsync(Guid id, AdvanceOrderCommand command, CancellationToken ct = default)
    {
        if (!FulfilmentSteps.Contains(command.Status))
            return new ValidationError(new Dictionary<string, string[]>
            {
                ["Status"] = ["Use preparing, shipped or delivered. Confirm, reject and cancel have their own endpoints."],
            });
        return await TransitionAsync(id, command.Status, command.Note, ct);
    }

    private async Task<Result<OrderDetail>> TransitionAsync(Guid id, OrderStatus to, string? note, CancellationToken ct)
    {
        var order = await Visible().Include(o => o.OrderItems).SingleOrDefaultAsync(o => o.Id == id, ct);
        if (order is null) return OrderErrors.NotFound;
        if (PartyOf(order) is not { } party) return CommonErrors.Forbidden;
        // Never possible for this side, or not permitted for this user: 403. Possible but not now: 409.
        if (!OrderWorkflow.IsEverAllowed(to, party) || !MayPerform(party, to)) return CommonErrors.Forbidden;
        if (!OrderWorkflow.IsAllowed(order.Status, to, party)) return OrderErrors.InvalidTransition(order.Status, to);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (order.WarehouseId is { } warehouseId && (OrderWorkflow.ReleasesReservation(to) || OrderWorkflow.ConsumesStock(to)))
        {
            var lines = order.OrderItems.Where(i => i.ProductId != null)
                .GroupBy(i => i.ProductId!.Value).ToDictionary(g => g.Key, g => g.Sum(i => i.Quantity));
            var rows = await locking.LockAsync(order.DistributorId, lines.Keys.ToList(), warehouseId, ct);
            foreach (var row in rows)
            {
                var qty = lines[row.ProductId];
                row.QuantityReserved = Math.Max(0, row.QuantityReserved - qty);
                if (OrderWorkflow.ConsumesStock(to)) row.QuantityOnHand = Math.Max(0, row.QuantityOnHand - qty);   // goods left the building
            }
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var from = order.Status;
        order.Status = to;
        switch (to)
        {
            case OrderStatus.Confirmed: order.ConfirmedAt = now; break;
            case OrderStatus.Shipped: order.ShippedAt = now; break;
            case OrderStatus.Delivered:
                order.DeliveredAt = now;
                order.DueDate = DateOnly.FromDateTime(now).AddDays(order.PaymentTermDays);   // the payment clock starts at delivery
                break;
            case OrderStatus.Cancelled or OrderStatus.Rejected:
                order.CancelledAt = now;
                order.CancelReason = note;
                break;
        }
        order.OrderStatusHistories.Add(new OrderStatusHistory
        {
            Id = Guid.CreateVersion7(), FromStatus = from, ToStatus = to, ChangedBy = user.UserId, Note = note, CreatedAt = now,
        });
        db.Audit(user, clock, to.ToString().ToLowerInvariant(), "order", order.Id, new { from, to, note });
        // Tell the other side: the shop when the distributor acts, the distributor when the shop cancels.
        var (recipient, permission) = party == OrderParty.Distributor
            ? (order.RetailerId, "orders.read.own")
            : (order.DistributorId, "orders.approve");
        await notifier.NotifyAsync(recipient, permission, NotificationTypes.OrderStatusChanged,
            $"Order {order.OrderNumber} is {to.ToString().ToLowerInvariant()}", note, new { orderId = order.Id, status = to }, ct);

        try { await db.SaveChangesAsync(ct); }
        catch (ConcurrencyConflictException) { return CommonErrors.ConcurrentUpdate; }   // rollback releases the stock changes too
        await tx.CommitAsync(ct);
        if (OrderWorkflow.ReleasesReservation(to) || OrderWorkflow.ConsumesStock(to))
            await catalogCache.InvalidateDistributorAsync(order.DistributorId, ct);
        return await GetAsync(id, ct);
    }

    // --------------------------------------------------------------- payments
    public async Task<Result<IReadOnlyList<PaymentDto>>> ListPaymentsAsync(Guid id, CancellationToken ct = default)
    {
        if (!await Visible().AnyAsync(o => o.Id == id, ct)) return OrderErrors.NotFound;
        return await db.Payments.AsNoTracking().Where(p => p.OrderId == id).OrderBy(p => p.PaidAt)
            .Select(p => new PaymentDto(
                p.Id, p.Amount, p.Method, p.Reference, new DateTimeOffset(p.PaidAt, TimeSpan.Zero),
                p.RecordedByUser == null ? null : p.RecordedByUser.FirstName + " " + p.RecordedByUser.LastName, p.Note))
            .ToListAsync(ct);
    }

    public async Task<Result<OrderDetail>> RecordPaymentAsync(Guid id, RecordPaymentCommand command, CancellationToken ct = default)
    {
        if (await paymentValidator.CheckAsync(command, ct) is { } invalid) return invalid;
        var order = await Visible().SingleOrDefaultAsync(o => o.Id == id, ct);
        if (order is null) return OrderErrors.NotFound;
        if (PartyOf(order) != OrderParty.Distributor || !user.HasPermission("payments.record")) return CommonErrors.Forbidden;
        if (!OrderWorkflow.Open.Contains(order.Status)) return OrderErrors.NotPayable;

        var paid = await db.Payments.Where(p => p.OrderId == id).SumAsync(p => (decimal?)p.Amount, ct) ?? 0;
        var balance = order.Total - paid;
        if (command.Amount > balance) return OrderErrors.PaymentExceedsBalance(Math.Max(0, balance));

        var now = clock.GetUtcNow().UtcDateTime;
        db.Payments.Add(new Payment
        {
            Id = Guid.CreateVersion7(),
            OrderId = id,
            Amount = command.Amount,
            Method = command.Method,
            Reference = command.Reference,
            PaidAt = command.PaidAt?.UtcDateTime ?? now,
            RecordedBy = user.UserId,
            Note = command.Note,
        });
        order.PaymentStatus = paid + command.Amount >= order.Total ? PaymentStatus.Paid
            : order.PaymentStatus == PaymentStatus.Overdue ? PaymentStatus.Overdue   // still late until fully paid
            : PaymentStatus.PartiallyPaid;
        // Always write the order row, so its version check stops two payments racing past the balance.
        order.UpdatedAt = now;
        db.Audit(user, clock, "record_payment", "order", id, command);
        await notifier.NotifyAsync(order.RetailerId, "orders.read.own", NotificationTypes.PaymentRecorded,
            $"Payment of {command.Amount:0.00} GEL received for {order.OrderNumber}", null, new { orderId = id }, ct);

        try { await db.SaveChangesAsync(ct); }
        catch (ConcurrencyConflictException) { return CommonErrors.ConcurrentUpdate; }
        return await GetAsync(id, ct);
    }

    // ---------------------------------------------------------------- helpers
    /// <summary>Orders the caller is a party to; platform administrators see all of them, read-only.</summary>
    private IQueryable<Order> Visible() => user.HasPermission("orders.read.all")
        ? db.Orders
        : db.Orders.Where(o => o.RetailerId == user.CompanyId || o.DistributorId == user.CompanyId);

    private OrderParty? PartyOf(Order o) =>
        o.DistributorId == user.CompanyId ? OrderParty.Distributor
        : o.RetailerId == user.CompanyId ? OrderParty.Retailer
        : null;

    /// <summary>Which permission each move needs, on top of the workflow allowing it.</summary>
    private bool MayPerform(OrderParty party, OrderStatus to) => party switch
    {
        OrderParty.Retailer => user.HasPermission("orders.create"),
        _ => to is OrderStatus.Preparing or OrderStatus.Shipped or OrderStatus.Delivered
            ? user.HasPermission("orders.fulfil")
            : user.HasPermission("orders.approve"),
    };

    private DateOnly Today() => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    private static DateTimeOffset? Utc(DateTime? value) => value is { } v ? new DateTimeOffset(v, TimeSpan.Zero) : null;
}
