using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Restock.Application.Abstractions;
using Restock.Application.Catalog;
using Restock.Application.Common;
using Restock.Application.Companies;
using Restock.Application.Platform;
using Restock.Domain.Entities;
using Restock.Domain.Enums;
using Restock.Domain.Ordering;
using Restock.Domain.Pricing;

namespace Restock.Application.Ordering;

/// <summary>
/// One cart per distributor (an order cannot mix suppliers), owned by the user who built it.
/// The cart is a draft: nothing is reserved until checkout.
/// </summary>
public interface ICartService
{
    /// <summary>Gets all of the caller's active carts, priced at current prices.</summary>
    Task<IReadOnlyList<CartDto>> GetAllAsync(CancellationToken ct = default);

    /// <summary>Gets the cart for one distributor with any issues that would block checkout. Empty if none exists.</summary>
    Task<Result<CartDto>> GetAsync(Guid distributorId, CancellationToken ct = default);

    /// <summary>Adds a quantity of a product to the cart, creating the cart if needed.</summary>
    Task<Result<CartDto>> AddItemAsync(Guid distributorId, CartItemCommand command, CancellationToken ct = default);

    /// <summary>Sets the quantity of a line; zero or less removes it.</summary>
    Task<Result<CartDto>> SetQuantityAsync(Guid distributorId, Guid productId, decimal quantity, CancellationToken ct = default);

    /// <summary>Removes a line. Removing a line that is not in the cart is not an error.</summary>
    Task<Result<CartDto>> RemoveItemAsync(Guid distributorId, Guid productId, CancellationToken ct = default);

    /// <summary>Deletes the cart and its lines.</summary>
    Task<Result> ClearAsync(Guid distributorId, CancellationToken ct = default);

    /// <summary>
    /// Turns the cart into an order in one transaction: claims the cart, locks stock, picks a
    /// warehouse, re-prices, checks credit, reserves stock and notifies the distributor.
    /// </summary>
    /// <param name="distributorId">The distributor whose cart is checked out.</param>
    /// <param name="command">Delivery details.</param>
    /// <param name="idempotencyKey">
    /// An optional client-supplied key. A repeat with the same key, by the same user, within 24
    /// hours returns the order already created.
    /// </param>
    /// <param name="ct">A cancellation token.</param>
    Task<Result<OrderDetail>> CheckoutAsync(Guid distributorId, CheckoutCommand command, string? idempotencyKey, CancellationToken ct = default);
}

/// <inheritdoc cref="ICartService"/>
internal sealed class CartService(
    IApplicationDbContext db,
    ICurrentUser user,
    PriceResolver prices,
    IInventoryLocking locking,
    IOrderNumberGenerator orderNumbers,
    IIdempotencyStore idempotency,
    IOrderService orders,
    IValidator<CheckoutCommand> checkoutValidator,
    INotifier notifier,
    CatalogCache catalogCache,
    TimeProvider clock,
    ILogger<CartService> log) : ICartService
{
    private static readonly TimeSpan IdempotencyWindow = TimeSpan.FromHours(24);

    // ------------------------------------------------------------------- read
    public async Task<IReadOnlyList<CartDto>> GetAllAsync(CancellationToken ct = default)
    {
        var carts = await ActiveCarts().AsNoTracking()
            .Include(c => c.Distributor)
            .Include(c => c.CartItems).ThenInclude(i => i.Product)
            .OrderBy(c => c.CreatedAt)
            .ToListAsync(ct);
        var terms = await prices.GetTermsAsync(user.CompanyId, null, ct);

        var result = new List<CartDto>();
        foreach (var cart in carts)
            result.Add(await BuildAsync(cart.Distributor, cart.CartItems, terms.GetValueOrDefault(cart.DistributorId), ct));
        return result;
    }

    public async Task<Result<CartDto>> GetAsync(Guid distributorId, CancellationToken ct = default)
    {
        var terms = await prices.GetTermsAsync(user.CompanyId, distributorId, ct);
        var cart = await ActiveCarts().AsNoTracking()
            .Include(c => c.Distributor)
            .Include(c => c.CartItems).ThenInclude(i => i.Product)
            .SingleOrDefaultAsync(c => c.DistributorId == distributorId, ct);

        if (cart is not null) return await BuildAsync(cart.Distributor, cart.CartItems, terms, ct);
        if (terms is null) return CatalogErrors.NotAPartner;
        var distributor = await db.Companies.AsNoTracking().SingleAsync(c => c.Id == distributorId, ct);
        return await BuildAsync(distributor, [], terms, ct);
    }

    // ------------------------------------------------------------------ write
    public async Task<Result<CartDto>> AddItemAsync(Guid distributorId, CartItemCommand command, CancellationToken ct = default)
    {
        var cart = await ActiveCarts().Include(c => c.CartItems).SingleOrDefaultAsync(c => c.DistributorId == distributorId, ct);
        var existing = cart?.CartItems.SingleOrDefault(i => i.ProductId == command.ProductId);
        return await SetLineAsync(distributorId, command.ProductId, (existing?.Quantity ?? 0) + command.Quantity, cart, ct);
    }

    public async Task<Result<CartDto>> SetQuantityAsync(Guid distributorId, Guid productId, decimal quantity, CancellationToken ct = default)
    {
        if (quantity <= 0) return await RemoveItemAsync(distributorId, productId, ct);
        var cart = await ActiveCarts().Include(c => c.CartItems).SingleOrDefaultAsync(c => c.DistributorId == distributorId, ct);
        return await SetLineAsync(distributorId, productId, quantity, cart, ct);
    }

    public async Task<Result<CartDto>> RemoveItemAsync(Guid distributorId, Guid productId, CancellationToken ct = default)
    {
        await db.CartItems
            .Where(i => i.ProductId == productId && i.Cart.DistributorId == distributorId
                        && i.Cart.CreatedBy == user.UserId && i.Cart.Status == CartStatus.Active)
            .ExecuteDeleteAsync(ct);
        return await GetAsync(distributorId, ct);
    }

    public async Task<Result> ClearAsync(Guid distributorId, CancellationToken ct = default)
    {
        await ActiveCarts().Where(c => c.DistributorId == distributorId).ExecuteDeleteAsync(ct);   // items cascade
        return Result.Success();
    }

    private async Task<Result<CartDto>> SetLineAsync(Guid distributorId, Guid productId, decimal quantity, Cart? cart, CancellationToken ct)
    {
        var terms = await prices.GetTermsAsync(user.CompanyId, distributorId, ct);
        if (terms is null) return OrderErrors.PartnershipNotActive;

        var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(p =>
            p.Id == productId && p.DistributorId == distributorId && p.IsActive && p.DeletedAt == null, ct);
        if (product is null) return CatalogErrors.ProductNotFound;
        if (QuantityProblem(product, quantity) is { } problem) return OrderErrors.InvalidQuantity(problem);

        var tiers = await prices.GetTiersAsync(terms.PriceListId is { } l ? [l] : [], [productId], ct);
        if (PriceMath.ResolveUnitPrice(PriceResolver.TiersFor(tiers, terms, productId), quantity) is not { } unitPrice)
            return CatalogErrors.NoPrice;

        var now = clock.GetUtcNow().UtcDateTime;
        if (cart is null)
        {
            cart = new Cart
            {
                Id = Guid.CreateVersion7(), RetailerId = user.CompanyId, DistributorId = distributorId,
                CreatedBy = user.UserId, Status = CartStatus.Active, CreatedAt = now,
            };
            db.Carts.Add(cart);
        }

        var line = cart.CartItems.SingleOrDefault(i => i.ProductId == productId);
        if (line is null)
        {
            line = new CartItem { Id = Guid.CreateVersion7(), ProductId = productId, AddedAt = now };
            cart.CartItems.Add(line);
        }
        line.Quantity = quantity;
        line.UnitPrice = unitPrice;   // snapshot, only used to tell the shop the price has changed since
        cart.UpdatedAt = now;

        try { await db.SaveChangesAsync(ct); }
        catch (UniqueConstraintViolationException)
        {
            // Two tabs created the cart at the same moment (ux_carts_active): use the one that won.
            db.ChangeTracker.Clear();
            var winner = await ActiveCarts().Include(c => c.CartItems).SingleAsync(c => c.DistributorId == distributorId, ct);
            return await SetLineAsync(distributorId, productId, quantity, winner, ct);
        }
        return await GetAsync(distributorId, ct);
    }

    // --------------------------------------------------------------- checkout
    public async Task<Result<OrderDetail>> CheckoutAsync(Guid distributorId, CheckoutCommand command, string? idempotencyKey, CancellationToken ct = default)
    {
        // A retried request (double click, flaky network) gets the order it already created.
        var replayKey = string.IsNullOrWhiteSpace(idempotencyKey) ? null : $"checkout:{user.UserId}:{idempotencyKey}";
        if (replayKey is not null && await idempotency.GetAsync(replayKey, ct) is { } previous)
            return await orders.GetAsync(previous, ct);

        if (await checkoutValidator.CheckAsync(command, ct) is { } invalid) return invalid;

        var companyStatus = await db.Companies.Where(c => c.Id == user.CompanyId).Select(c => c.Status).SingleAsync(ct);
        if (companyStatus != CompanyStatus.Active) return CompanyErrors.NotActive;

        var terms = await prices.GetTermsAsync(user.CompanyId, distributorId, ct);
        if (terms is null) return OrderErrors.PartnershipNotActive;

        var addressOk = await db.Addresses.AnyAsync(a => a.Id == command.DeliveryAddressId && a.CompanyId == user.CompanyId && a.IsActive, ct);
        if (!addressOk) return OrderErrors.AddressNotFound;

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // 1. Claim the cart. A second checkout of the same cart blocks on this row, then matches nothing.
        var cartId = await ActiveCarts().Where(c => c.DistributorId == distributorId).Select(c => (Guid?)c.Id).SingleOrDefaultAsync(ct);
        if (cartId is null) return OrderErrors.CartEmpty;
        var claimed = await db.Carts.Where(c => c.Id == cartId && c.Status == CartStatus.Active)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, CartStatus.Converted), ct);
        if (claimed == 0) return OrderErrors.CartAlreadyCheckedOut;

        var items = await db.CartItems.AsNoTracking().Include(i => i.Product).Where(i => i.CartId == cartId).ToListAsync(ct);
        if (items.Count == 0) return OrderErrors.CartEmpty;

        var broken = items.Where(i => !i.Product.IsActive || i.Product.DeletedAt != null || QuantityProblem(i.Product, i.Quantity) != null)
            .Select(i => i.Product.Name).ToList();
        if (broken.Count > 0) return OrderErrors.CartHasIssues(broken);

        // 2. Lock stock rows, then pick one warehouse that can supply every line.
        var productIds = items.Select(i => i.ProductId).ToList();
        var stock = await locking.LockAsync(distributorId, productIds, null, ct);
        var warehouseId = PickWarehouse(stock, items);
        if (warehouseId is null)
            return OrderErrors.InsufficientStock(items
                .Where(i => stock.Where(s => s.ProductId == i.ProductId).Select(s => s.QuantityAvailable ?? 0).DefaultIfEmpty(0).Max() < i.Quantity)
                .Select(i => $"{i.Product.Name} (wanted {i.Quantity:0.###})"));

        // 3. Price every line now - the cart's snapshot is not the authority.
        var tiers = await prices.GetTiersAsync(terms.PriceListId is { } l ? [l] : [], productIds, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var order = new Order
        {
            Id = Guid.CreateVersion7(),
            OrderNumber = await orderNumbers.NextAsync(ct),
            RetailerId = user.CompanyId,
            DistributorId = distributorId,
            PlacedBy = user.UserId,
            DeliveryAddressId = command.DeliveryAddressId,
            WarehouseId = warehouseId,
            Status = OrderStatus.Placed,
            PaymentStatus = PaymentStatus.Unpaid,
            Currency = "GEL",
            PaymentTermDays = terms.PaymentTermDays,
            RequestedDeliveryDate = command.RequestedDeliveryDate,
            CustomerNote = command.Note,
            PlacedAt = now,
        };

        var unpriced = new List<string>();
        foreach (var item in items)
        {
            if (PriceMath.ResolveUnitPrice(PriceResolver.TiersFor(tiers, terms, item.ProductId), item.Quantity) is not { } unitPrice)
            {
                unpriced.Add(item.Product.Name);
                continue;
            }
            var vatRate = PriceMath.EffectiveVatRate(item.Product.VatRate, terms.DistributorIsVatPayer);
            var line = PriceMath.CalculateLine(item.Quantity, unitPrice, terms.DiscountPercent, vatRate);
            order.OrderItems.Add(new OrderItem
            {
                Id = Guid.CreateVersion7(),
                ProductId = item.ProductId,
                ProductName = item.Product.Name,   // snapshots: editing the product later cannot change this order
                Sku = item.Product.Sku,
                Barcode = item.Product.Barcode,
                Unit = item.Product.Unit,
                Quantity = item.Quantity,
                UnitPrice = unitPrice,
                DiscountPercent = terms.DiscountPercent,
                VatRate = vatRate,
                LineNet = line.Net,
                LineVat = line.Vat,
                LineTotal = line.Total,
            });
            order.DiscountTotal += line.Discount;
            order.Subtotal += line.Net;
            order.VatTotal += line.Vat;
            order.Total += line.Total;
        }
        if (unpriced.Count > 0) return OrderErrors.CartHasIssues(unpriced);

        // 4. Credit: everything still owed to this distributor, plus this order, within the limit.
        if (terms.PaymentTermDays > 0)
        {
            var outstanding = await OutstandingAsync(distributorId, ct);
            if (outstanding + order.Total > terms.CreditLimit)
                return OrderErrors.CreditLimitExceeded(Math.Max(0, terms.CreditLimit - outstanding));
        }

        // 5. Reserve and record.
        foreach (var item in items)
            stock.Single(s => s.WarehouseId == warehouseId && s.ProductId == item.ProductId).QuantityReserved += item.Quantity;

        order.OrderStatusHistories.Add(new OrderStatusHistory
        {
            Id = Guid.CreateVersion7(), FromStatus = null, ToStatus = OrderStatus.Placed,
            ChangedBy = user.UserId, CreatedAt = now,
        });
        db.Orders.Add(order);
        db.Audit(user, clock, "place", "order", order.Id, new { order.OrderNumber, order.Total });
        var shopName = await db.Companies.Where(c => c.Id == user.CompanyId).Select(c => c.BrandName ?? c.LegalName).SingleAsync(ct);
        await notifier.NotifyAsync(distributorId, "orders.approve", NotificationTypes.OrderPlaced,
            $"New order {order.OrderNumber} from {shopName}", $"{order.Total:0.00} GEL, {order.OrderItems.Count} line(s)",
            new { orderId = order.Id }, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await catalogCache.InvalidateDistributorAsync(distributorId, ct);   // availability changed

        if (replayKey is not null) await idempotency.SetAsync(replayKey, order.Id, IdempotencyWindow, ct);
        log.LogInformation("Order {OrderNumber} placed by {CompanyId} with {DistributorId}: {Total} GEL",
            order.OrderNumber, user.CompanyId, distributorId, order.Total);
        return await orders.GetAsync(order.Id, ct);
    }

    // ---------------------------------------------------------------- helpers
    private IQueryable<Cart> ActiveCarts() =>
        db.Carts.Where(c => c.CreatedBy == user.UserId && c.RetailerId == user.CompanyId && c.Status == CartStatus.Active);

    /// <summary>The warehouse that can supply every line; most stock wins, so small depots are not emptied first.</summary>
    private static Guid? PickWarehouse(List<Inventory> stock, List<CartItem> items) =>
        stock.GroupBy(s => s.WarehouseId)
            .Where(w => items.All(i => w.Any(s => s.ProductId == i.ProductId && (s.QuantityAvailable ?? 0) >= i.Quantity)))
            .OrderByDescending(w => w.Sum(s => s.QuantityAvailable ?? 0))
            .ThenBy(w => w.Key)
            .Select(w => (Guid?)w.Key)
            .FirstOrDefault();

    private Task<decimal> OutstandingAsync(Guid distributorId, CancellationToken ct) =>
        db.Orders
            .Where(o => o.RetailerId == user.CompanyId && o.DistributorId == distributorId
                        && OrderWorkflow.Open.Contains(o.Status)
                        && o.PaymentStatus != PaymentStatus.Paid && o.PaymentStatus != PaymentStatus.Refunded)
            .SumAsync(o => o.Total - (o.Payments.Sum(p => (decimal?)p.Amount) ?? 0), ct);

    private static string? QuantityProblem(Product product, decimal quantity)
    {
        if (quantity <= 0) return "Quantity must be greater than zero.";
        if (PriceMath.IsCountable(product.Unit) && quantity != decimal.Truncate(quantity))
            return $"{product.Name} is sold in whole {product.Unit.ToString().ToLowerInvariant()}.";
        if (quantity < product.MinOrderQty)
            return $"The minimum order for {product.Name} is {product.MinOrderQty:0.###}.";
        return null;
    }

    private async Task<CartDto> BuildAsync(Company distributor, IEnumerable<CartItem> cartItems, PartnerTerms? terms, CancellationToken ct)
    {
        var items = cartItems.OrderBy(i => i.AddedAt).ToList();
        var productIds = items.Select(i => i.ProductId).ToList();
        var available = await db.Inventories.AsNoTracking()
            .Where(i => productIds.Contains(i.ProductId) && i.Warehouse.IsActive && i.Warehouse.DistributorId == distributor.Id)
            .GroupBy(i => i.ProductId)
            .Select(g => new { ProductId = g.Key, Qty = g.Sum(i => i.QuantityAvailable) ?? 0 })
            .ToDictionaryAsync(x => x.ProductId, x => x.Qty, ct);
        var tiers = terms?.PriceListId is { } listId
            ? await prices.GetTiersAsync([listId], productIds, ct)
            : [];

        var lines = new List<CartLine>();
        var issues = new List<CartIssue>();
        decimal subtotal = 0, discount = 0, vat = 0, total = 0;
        if (terms is null) issues.Add(new CartIssue("partnership_not_active", "Your partnership with this distributor is not active.", true));

        foreach (var item in items)
        {
            var p = item.Product;
            var stock = available.GetValueOrDefault(item.ProductId);
            var unitPrice = terms is null ? null : PriceMath.ResolveUnitPrice(PriceResolver.TiersFor(tiers, terms, item.ProductId), item.Quantity);
            var vatRate = PriceMath.EffectiveVatRate(p.VatRate, terms?.DistributorIsVatPayer ?? true);
            var discountPercent = terms?.DiscountPercent ?? 0;

            CartIssue? issue =
                !p.IsActive || p.DeletedAt != null ? new("unavailable", "No longer sold.", true)
                : QuantityProblem(p, item.Quantity) is { } q ? new("invalid_quantity", q, true)
                : unitPrice is null ? new("no_price", "No price for this quantity.", true)
                : stock < item.Quantity ? new("insufficient_stock", $"Only {stock:0.###} available.", true)
                : unitPrice != item.UnitPrice ? new("price_changed", $"Price changed from {item.UnitPrice:0.00} to {unitPrice:0.00}.", false)
                : null;
            if (issue is not null) issues.Add(issue with { Message = $"{p.Name}: {issue.Message}" });

            var amounts = unitPrice is { } price ? PriceMath.CalculateLine(item.Quantity, price, discountPercent, vatRate) : default;
            subtotal += amounts.Net; discount += amounts.Discount; vat += amounts.Vat; total += amounts.Total;
            lines.Add(new CartLine(
                item.ProductId, p.Sku, p.Name, null, p.Unit, item.Quantity, p.MinOrderQty, p.UnitsPerCase,
                unitPrice, discountPercent, vatRate, amounts.Net, amounts.Vat, amounts.Total, stock, issue));
        }

        return new CartDto(
            new CompanyRef(distributor.Id, distributor.BrandName ?? distributor.LegalName),
            lines, subtotal, discount, vat, total, issues,
            CanCheckout: lines.Count > 0 && !issues.Any(i => i.Blocking));
    }
}
