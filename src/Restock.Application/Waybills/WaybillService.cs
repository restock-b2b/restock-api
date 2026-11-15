using System.Text.Json;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Restock.Application.Abstractions;
using Restock.Application.Common;
using Restock.Application.Integrations;
using Restock.Application.Platform;
using Restock.Domain.Entities;
using Restock.Domain.Enums;

namespace Restock.Application.Waybills;

/// <summary>
/// RS.ge waybill types Restock issues. Codes follow the RS.ge waybill service; confirm them
/// against the official documentation when the real client is written (stage 5).
/// </summary>
public static class RsWaybillTypes
{
    public const short Transportation = 2;          // delivered by vehicle: driver and car are required
    public const short WithoutTransportation = 3;   // the buyer collects
    public const short Distribution = 4;            // distribution route

    public static bool IsKnown(short type) => type is Transportation or WithoutTransportation or Distribution;
}

/// <summary>Issues an RS.ge waybill for an order.</summary>
/// <param name="Type">The RS.ge waybill type; see <see cref="RsWaybillTypes"/>. Defaults to 2 (delivery by vehicle).</param>
/// <param name="DriverName">The driver's full name. Required for type 2.</param>
/// <param name="DriverTaxId">The driver's 11-digit personal number. Required for type 2.</param>
/// <param name="CarNumber">The vehicle's registration number, such as <c>AA-123-BB</c>. Required for type 2.</param>
/// <param name="TransportCost">The cost of transport, if charged; 0 otherwise.</param>
/// <param name="StartAddress">Where the goods leave from. Defaults to the order's warehouse, or the distributor's legal address.</param>
/// <param name="EndAddress">Where the goods go. Defaults to the order's delivery address.</param>
/// <param name="Comment">An optional comment sent to RS.ge, up to 500 characters.</param>
public sealed record CreateWaybillCommand(
    short? Type, string? DriverName, string? DriverTaxId, string? CarNumber, decimal TransportCost,
    string? StartAddress, string? EndAddress, string? Comment);

/// <summary>A line of a waybill.</summary>
/// <param name="Name">The product name.</param>
/// <param name="Unit">The unit label, for example <c>pcs</c>.</param>
/// <param name="Barcode">The barcode, if any.</param>
/// <param name="Quantity">The quantity shipped.</param>
/// <param name="UnitPrice">The unit price.</param>
/// <param name="Amount">The line amount.</param>
public sealed record WaybillItemDto(string Name, string Unit, string? Barcode, decimal Quantity, decimal UnitPrice, decimal Amount);

/// <summary>An RS.ge waybill.</summary>
/// <param name="Id">The waybill ID.</param>
/// <param name="OrderId">The order the waybill covers.</param>
/// <param name="OrderNumber">The order's number.</param>
/// <param name="Status">The waybill's lifecycle status.</param>
/// <param name="Type">The RS.ge waybill type.</param>
/// <param name="RsWaybillId">RS.ge's internal ID, once registered.</param>
/// <param name="WaybillNumber">The official waybill number, assigned by RS.ge on activation.</param>
/// <param name="SellerTaxId">The distributor's tax ID.</param>
/// <param name="BuyerTaxId">The retailer's tax ID.</param>
/// <param name="StartAddress">Where the goods leave from.</param>
/// <param name="EndAddress">Where the goods go.</param>
/// <param name="DriverName">The driver's name, if any.</param>
/// <param name="DriverTaxId">The driver's personal number, if any.</param>
/// <param name="CarNumber">The vehicle's registration number, if any, without dashes.</param>
/// <param name="TransportCost">The cost of transport.</param>
/// <param name="ActivatedAt">When the waybill was activated.</param>
/// <param name="ClosedAt">When it was closed.</param>
/// <param name="ErrorMessage">RS.ge's reason for the last refusal, if any.</param>
/// <param name="CreatedAt">When the waybill was created.</param>
/// <param name="Items">The lines, by name.</param>
public sealed record WaybillDto(
    Guid Id, Guid OrderId, string OrderNumber, WaybillStatus Status, short? Type, long? RsWaybillId, string? WaybillNumber,
    string SellerTaxId, string BuyerTaxId, string? StartAddress, string? EndAddress,
    string? DriverName, string? DriverTaxId, string? CarNumber, decimal TransportCost,
    DateTimeOffset? ActivatedAt, DateTimeOffset? ClosedAt, string? ErrorMessage, DateTimeOffset CreatedAt,
    IReadOnlyList<WaybillItemDto> Items);

/// <summary>Filters for the waybill list.</summary>
/// <param name="Status">Only waybills in this status.</param>
/// <param name="OrderId">Only waybills of this order.</param>
public sealed record WaybillFilter(WaybillStatus? Status, Guid? OrderId);

/// <summary>Validates <see cref="CreateWaybillCommand"/>.</summary>
public sealed class CreateWaybillValidator : AbstractValidator<CreateWaybillCommand>
{
    public CreateWaybillValidator()
    {
        RuleFor(x => x.Type).Must(t => t is null || RsWaybillTypes.IsKnown(t.Value)).WithMessage("Unknown waybill type.");
        RuleFor(x => x.TransportCost).Money();
        RuleFor(x => x.StartAddress).MaximumLength(500);
        RuleFor(x => x.EndAddress).MaximumLength(500);
        RuleFor(x => x.Comment).MaximumLength(500);
        When(x => (x.Type ?? RsWaybillTypes.Transportation) == RsWaybillTypes.Transportation, () =>
        {
            RuleFor(x => x.DriverName).NotEmpty().MaximumLength(150);
            RuleFor(x => x.DriverTaxId).NotEmpty().Matches("^[0-9]{11}$").WithMessage("The driver's personal number has 11 digits.");
            RuleFor(x => x.CarNumber).NotEmpty().Matches("^[A-Z]{2}-?[0-9]{3}-?[A-Z]{2}$").WithMessage("Car number looks like AA-123-BB.");
        });
    }
}

/// <summary>Errors of waybills, including refusals by RS.ge.</summary>
public static class WaybillErrors
{
    public static readonly Error NotFound = CommonErrors.NotFound("waybill");
    public static readonly Error OrderNotFound = CommonErrors.NotFound("order");

    public static readonly Error NoRsConnection =
        new("waybill.no_rs_connection", "Connect your RS.ge service user under Integrations first.", ErrorType.Conflict);
    public static readonly Error OrderNotReady =
        new("waybill.order_not_ready", "A waybill can be issued once the order is confirmed and until it is delivered.", ErrorType.Conflict);
    public static readonly Error AlreadyExists =
        new("waybill.already_exists", "This order already has a waybill. Cancel it before issuing another.", ErrorType.Conflict);

    public static Error InvalidState(WaybillStatus status, string action) =>
        new("waybill.invalid_state", $"A {status.ToString().ToLowerInvariant()} waybill cannot be {action}.", ErrorType.Conflict);

    public static Error Rejected(string? code, string? message) =>
        new("waybill.rs_rejected", $"RS.ge refused: {message ?? "no reason given"}{(code is null ? "" : $" (code {code})")}", ErrorType.ExternalService);
}

/// <summary>
/// RS.ge waybills for the caller's orders, as their distributor. Every exchange with RS.ge is
/// stored on the waybill, whatever its outcome.
/// </summary>
public interface IWaybillService
{
    /// <summary>Lists the caller's waybills, newest first.</summary>
    Task<PagedResult<WaybillDto>> ListAsync(WaybillFilter filter, PageRequest page, CancellationToken ct = default);

    /// <summary>Gets one of the caller's waybills.</summary>
    Task<Result<WaybillDto>> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// Saves a waybill for the order, then registers it at RS.ge. The local row is written first,
    /// so two simultaneous requests cannot both reach RS.ge.
    /// </summary>
    Task<Result<WaybillDto>> CreateAsync(Guid orderId, CreateWaybillCommand command, CancellationToken ct = default);

    /// <summary>Activates the waybill at RS.ge and notifies the retailer.</summary>
    Task<Result<WaybillDto>> ActivateAsync(Guid id, CancellationToken ct = default);

    /// <summary>Closes an active waybill at RS.ge.</summary>
    Task<Result<WaybillDto>> CloseAsync(Guid id, CancellationToken ct = default);

    /// <summary>Cancels a waybill: locally if RS.ge never accepted it, otherwise at RS.ge.</summary>
    Task<Result<WaybillDto>> CancelAsync(Guid id, CancellationToken ct = default);
}

/// <inheritdoc cref="IWaybillService"/>
internal sealed class WaybillService(
    IApplicationDbContext db,
    ICurrentUser user,
    IWaybillGateway gateway,
    ICredentialProtector protector,
    INotifier notifier,
    IValidator<CreateWaybillCommand> validator,
    TimeProvider clock,
    ILogger<WaybillService> log) : IWaybillService
{
    private static readonly OrderStatus[] Issuable = [OrderStatus.Confirmed, OrderStatus.Preparing, OrderStatus.Shipped];

    public async Task<PagedResult<WaybillDto>> ListAsync(WaybillFilter filter, PageRequest page, CancellationToken ct = default)
    {
        var query = Mine().AsNoTracking();
        if (filter.Status is { } status) query = query.Where(w => w.Status == status);
        if (filter.OrderId is { } orderId) query = query.Where(w => w.OrderId == orderId);
        var rows = await query.Include(w => w.Order).Include(w => w.WaybillItems)
            .OrderByDescending(w => w.CreatedAt).ToPagedAsync(page, ct);
        return rows.Map(ToDto);
    }

    public async Task<Result<WaybillDto>> GetAsync(Guid id, CancellationToken ct = default)
    {
        var waybill = await Mine().AsNoTracking().Include(w => w.Order).Include(w => w.WaybillItems).SingleOrDefaultAsync(w => w.Id == id, ct);
        return waybill is null ? WaybillErrors.NotFound : ToDto(waybill);
    }

    // ----------------------------------------------------------------- create
    public async Task<Result<WaybillDto>> CreateAsync(Guid orderId, CreateWaybillCommand command, CancellationToken ct = default)
    {
        if (await validator.CheckAsync(command, ct) is { } invalid) return invalid;

        var order = await db.Orders
            .Include(o => o.OrderItems).Include(o => o.Retailer).Include(o => o.Distributor)
            .Include(o => o.DeliveryAddress).Include(o => o.Warehouse)
            .SingleOrDefaultAsync(o => o.Id == orderId && o.DistributorId == user.CompanyId, ct);
        if (order is null) return WaybillErrors.OrderNotFound;
        if (!Issuable.Contains(order.Status)) return WaybillErrors.OrderNotReady;
        if (await CredentialsAsync(ct) is not { } credentials) return WaybillErrors.NoRsConnection;

        var live = await db.Waybills.AnyAsync(w => w.OrderId == orderId
            && w.Status != WaybillStatus.Cancelled && w.Status != WaybillStatus.Failed, ct);
        if (live) return WaybillErrors.AlreadyExists;

        var now = clock.GetUtcNow().UtcDateTime;
        var type = command.Type ?? RsWaybillTypes.Transportation;
        var waybill = new Waybill
        {
            Id = Guid.CreateVersion7(),
            OrderId = orderId,
            Status = WaybillStatus.Draft,
            WaybillType = type,
            SellerTaxId = order.Distributor.TaxId,
            BuyerTaxId = order.Retailer.TaxId,
            StartAddress = command.StartAddress ?? Join(order.Warehouse?.Address, order.Warehouse?.City) ?? order.Distributor.LegalAddress,
            EndAddress = command.EndAddress ?? Join(order.DeliveryAddress?.Line1, order.DeliveryAddress?.City),
            DriverName = command.DriverName,
            DriverTaxId = command.DriverTaxId,
            CarNumber = command.CarNumber?.Replace("-", ""),
            TransportCost = command.TransportCost,
            CreatedAt = now,
        };
        foreach (var item in order.OrderItems)
        {
            waybill.WaybillItems.Add(new WaybillItem
            {
                Id = Guid.CreateVersion7(), OrderItemId = item.Id, Name = item.ProductName,
                Unit = item.Unit.ToString().ToLowerInvariant(), Barcode = item.Barcode,
                Quantity = item.Quantity, UnitPrice = item.UnitPrice, Amount = item.LineTotal,
            });
        }

        // Step 1: claim the order in our database BEFORE talking to RS.ge. The version check on the
        // order row lets only one of two simultaneous requests through, so RS.ge is called once.
        db.Waybills.Add(waybill);
        order.UpdatedAt = now;
        db.Audit(user, clock, "create", "waybill", waybill.Id, new { orderId, type });
        try { await db.SaveChangesAsync(ct); }
        catch (ConcurrencyConflictException) { return WaybillErrors.AlreadyExists; }

        // Step 2: register it at RS.ge. Whatever happens, the exchange is stored on the waybill.
        var document = new WaybillDocument(
            type, waybill.SellerTaxId, waybill.BuyerTaxId, order.Retailer.LegalName,
            waybill.StartAddress ?? "", waybill.EndAddress ?? "", waybill.DriverTaxId, waybill.DriverName, waybill.CarNumber,
            waybill.TransportCost, clock.GetUtcNow(), command.Comment,
            order.OrderItems.Select(i => new WaybillLine(i.ProductName, i.Unit, i.Barcode, i.Quantity, i.UnitPrice, i.LineTotal)).ToList());
        var result = await gateway.SaveAsync(credentials, document, ct);

        Record(waybill, result);
        if (result.Ok)
        {
            waybill.Status = WaybillStatus.Created;
            waybill.RsWaybillId = result.WaybillId;
        }
        else
        {
            waybill.Status = WaybillStatus.Failed;   // does not block a corrected new attempt
            log.LogWarning("RS.ge rejected waybill for order {OrderId}: {Code} {Message}", orderId, result.ErrorCode, result.ErrorMessage);
        }
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (UniqueConstraintViolationException)
        {
            // RS.ge answered with an id another waybill already holds. Its answer is not trustworthy,
            // so record the attempt as failed - with the payloads - rather than lose it in a 500.
            waybill.RsWaybillId = null;
            waybill.Status = WaybillStatus.Failed;
            waybill.ErrorMessage = $"RS.ge returned waybill id {result.WaybillId}, which is already recorded on another waybill.";
            await db.SaveChangesAsync(ct);
            log.LogError("RS.ge returned duplicate waybill id {RsId} for order {OrderId}", result.WaybillId, orderId);
            return WaybillErrors.Rejected("duplicate_id", waybill.ErrorMessage);
        }
        return result.Ok ? (await GetAsync(waybill.Id, ct)).Value : WaybillErrors.Rejected(result.ErrorCode, result.ErrorMessage);
    }

    // -------------------------------------------------------------- lifecycle
    /// <summary>Goods are leaving: RS.ge assigns the official waybill number.</summary>
    public Task<Result<WaybillDto>> ActivateAsync(Guid id, CancellationToken ct = default) =>
        ExecuteAsync(id, [WaybillStatus.Created], "activated", gateway.ActivateAsync, async (w, r) =>
        {
            w.Status = WaybillStatus.Activated;
            w.WaybillNumber = r.WaybillNumber;
            w.ActivatedAt = clock.GetUtcNow().UtcDateTime;
            await notifier.NotifyAsync(w.Order.RetailerId, "orders.read.own", NotificationTypes.WaybillActivated,
                $"Waybill {r.WaybillNumber} issued for {w.Order.OrderNumber}", "The goods are on their way.",
                new { orderId = w.OrderId, waybillNumber = r.WaybillNumber }, ct);
        }, ct);

    /// <summary>The goods arrived.</summary>
    public Task<Result<WaybillDto>> CloseAsync(Guid id, CancellationToken ct = default) =>
        ExecuteAsync(id, [WaybillStatus.Activated], "closed", gateway.CloseAsync, (w, _) =>
        {
            w.Status = WaybillStatus.Closed;
            w.ClosedAt = clock.GetUtcNow().UtcDateTime;
            return Task.CompletedTask;
        }, ct);

    public async Task<Result<WaybillDto>> CancelAsync(Guid id, CancellationToken ct = default)
    {
        var waybill = await Mine().Include(w => w.Order).SingleOrDefaultAsync(w => w.Id == id, ct);
        if (waybill is null) return WaybillErrors.NotFound;

        // Never registered at RS.ge (a draft, or rejected by it): cancel locally.
        if (waybill.Status is WaybillStatus.Draft or WaybillStatus.Failed)
        {
            waybill.Status = WaybillStatus.Cancelled;
            db.Audit(user, clock, "cancelled", "waybill", id, new { locally = true });
            await db.SaveChangesAsync(ct);
            return (await GetAsync(id, ct)).Value;
        }
        return await ExecuteAsync(id, [WaybillStatus.Created, WaybillStatus.Activated], "cancelled", gateway.CancelAsync, (w, _) =>
        {
            w.Status = WaybillStatus.Cancelled;
            return Task.CompletedTask;
        }, ct);
    }

    private async Task<Result<WaybillDto>> ExecuteAsync(
        Guid id, WaybillStatus[] allowed, string action,
        Func<RsCredentials, long, CancellationToken, Task<GatewayResult>> call,
        Func<Waybill, GatewayResult, Task> onSuccess, CancellationToken ct)
    {
        var waybill = await Mine().Include(w => w.Order).SingleOrDefaultAsync(w => w.Id == id, ct);
        if (waybill is null) return WaybillErrors.NotFound;
        if (!allowed.Contains(waybill.Status) || waybill.RsWaybillId is not { } rsId) return WaybillErrors.InvalidState(waybill.Status, action);
        if (await CredentialsAsync(ct) is not { } credentials) return WaybillErrors.NoRsConnection;

        var result = await call(credentials, rsId, ct);
        Record(waybill, result);
        if (result.Ok) await onSuccess(waybill, result);   // on failure the status stays, with RS.ge's reason recorded
        db.Audit(user, clock, action, "waybill", id, new { result.Ok, result.ErrorCode });
        await db.SaveChangesAsync(ct);
        return result.Ok ? (await GetAsync(id, ct)).Value : WaybillErrors.Rejected(result.ErrorCode, result.ErrorMessage);
    }

    // ----------------------------------------------------------------- helpers
    private IQueryable<Waybill> Mine() => db.Waybills.Where(w => w.Order.DistributorId == user.CompanyId);

    private async Task<RsCredentials?> CredentialsAsync(CancellationToken ct)
    {
        var connection = await db.IntegrationConnections.AsNoTracking().SingleOrDefaultAsync(c =>
            c.CompanyId == user.CompanyId && c.Provider == IntegrationProvider.RsGe && c.IsActive, ct);
        if (connection is null) return null;
        var values = ErpConnections.Open(connection, protector).Credentials;
        return values.TryGetValue("serviceUser", out var su) && values.TryGetValue("servicePassword", out var sp)
            ? new RsCredentials(su, sp)
            : null;
    }

    private static void Record(Waybill w, GatewayResult r)
    {
        w.RequestPayload = r.RequestPayload;
        w.ResponsePayload = r.ResponsePayload;
        w.ErrorMessage = r.Ok ? null : $"{r.ErrorCode}: {r.ErrorMessage}";
    }

    private static string? Join(params string?[] parts) =>
        parts.Where(p => !string.IsNullOrWhiteSpace(p)).ToList() is { Count: > 0 } list ? string.Join(", ", list) : null;

    private static WaybillDto ToDto(Waybill w) => new(
        w.Id, w.OrderId, w.Order.OrderNumber, w.Status, w.WaybillType, w.RsWaybillId, w.WaybillNumber,
        w.SellerTaxId, w.BuyerTaxId, w.StartAddress, w.EndAddress, w.DriverName, w.DriverTaxId, w.CarNumber, w.TransportCost,
        Utc(w.ActivatedAt), Utc(w.ClosedAt), w.ErrorMessage, new DateTimeOffset(w.CreatedAt, TimeSpan.Zero),
        w.WaybillItems.OrderBy(i => i.Name).Select(i => new WaybillItemDto(i.Name, i.Unit, i.Barcode, i.Quantity, i.UnitPrice, i.Amount)).ToList());

    private static DateTimeOffset? Utc(DateTime? v) => v is { } x ? new DateTimeOffset(x, TimeSpan.Zero) : null;
}
