using FluentValidation;
using Restock.Application.Common;
using Restock.Application.Companies;
using Restock.Domain.Enums;

namespace Restock.Application.Ordering;

// ================================================================ cart

/// <summary>A problem with a cart or one of its lines.</summary>
/// <remarks>
/// Blocking issues prevent checkout. <c>price_changed</c> is informational only: checkout always
/// charges the current price.
/// </remarks>
/// <param name="Code">
/// A stable code: <c>partnership_not_active</c>, <c>unavailable</c>, <c>invalid_quantity</c>,
/// <c>no_price</c>, <c>insufficient_stock</c> or <c>price_changed</c>.
/// </param>
/// <param name="Message">A human-readable description, prefixed with the product name for line issues.</param>
/// <param name="Blocking">Whether the issue prevents checkout.</param>
public sealed record CartIssue(string Code, string Message, bool Blocking);

/// <summary>A line of a cart, priced at the current price.</summary>
/// <param name="ProductId">The product ID.</param>
/// <param name="Sku">The distributor's SKU.</param>
/// <param name="Name">The product name.</param>
/// <param name="ImageUrl">Reserved for the product image; currently always <see langword="null"/>.</param>
/// <param name="Unit">The unit the product is sold in.</param>
/// <param name="Quantity">The quantity in the cart.</param>
/// <param name="MinOrderQty">The smallest quantity that may be ordered.</param>
/// <param name="UnitsPerCase">How many units one case holds.</param>
/// <param name="UnitPrice">The current tier price, net of VAT, before the discount; <see langword="null"/> if unpriced.</param>
/// <param name="DiscountPercent">The caller's partnership discount, in percent.</param>
/// <param name="VatRate">The VAT rate that applies, in percent.</param>
/// <param name="LineNet">The line amount after the discount, net of VAT.</param>
/// <param name="LineVat">The VAT on the line.</param>
/// <param name="LineTotal">The line amount payable: net plus VAT.</param>
/// <param name="AvailableQty">Available stock across the distributor's active warehouses.</param>
/// <param name="Issue">The line's problem, if any.</param>
public sealed record CartLine(
    Guid ProductId, string Sku, string Name, string? ImageUrl, UnitOfMeasure Unit,
    decimal Quantity, decimal MinOrderQty, int UnitsPerCase,
    decimal? UnitPrice, decimal DiscountPercent, decimal VatRate,
    decimal LineNet, decimal LineVat, decimal LineTotal,
    decimal AvailableQty, CartIssue? Issue);

/// <summary>A cart: the draft of an order to one distributor.</summary>
/// <param name="Distributor">The distributor the cart orders from.</param>
/// <param name="Lines">The lines, in the order they were added.</param>
/// <param name="Subtotal">The sum of the line amounts after discounts, net of VAT.</param>
/// <param name="DiscountTotal">The total partnership discount.</param>
/// <param name="VatTotal">The total VAT.</param>
/// <param name="Total">The amount payable.</param>
/// <param name="Issues">Every problem with the cart and its lines.</param>
/// <param name="CanCheckout">Whether the cart has lines and no blocking issues.</param>
public sealed record CartDto(
    CompanyRef Distributor, IReadOnlyList<CartLine> Lines,
    decimal Subtotal, decimal DiscountTotal, decimal VatTotal, decimal Total,
    IReadOnlyList<CartIssue> Issues, bool CanCheckout);

/// <summary>Adds a product to a cart.</summary>
/// <param name="ProductId">One of the distributor's active products.</param>
/// <param name="Quantity">The quantity to add to what is already in the cart.</param>
public sealed record CartItemCommand(Guid ProductId, decimal Quantity);

/// <summary>Sets the quantity of a cart line.</summary>
/// <param name="Quantity">The new quantity. Zero removes the line.</param>
public sealed record QuantityCommand(decimal Quantity);

/// <summary>Places an order from a cart.</summary>
/// <param name="DeliveryAddressId">One of the caller's active addresses.</param>
/// <param name="RequestedDeliveryDate">An optional preferred delivery date; today or later.</param>
/// <param name="Note">An optional note to the distributor, up to 2,000 characters.</param>
public sealed record CheckoutCommand(Guid DeliveryAddressId, DateOnly? RequestedDeliveryDate, string? Note);

/// <summary>Validates <see cref="CheckoutCommand"/>.</summary>
public sealed class CheckoutValidator : AbstractValidator<CheckoutCommand>
{
    public CheckoutValidator(TimeProvider clock)
    {
        RuleFor(x => x.DeliveryAddressId).NotEmpty();
        RuleFor(x => x.RequestedDeliveryDate)
            .GreaterThanOrEqualTo(_ => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime))
            .WithMessage("The delivery date cannot be in the past.");
        RuleFor(x => x.Note).MaximumLength(2000);
    }
}

// ================================================================ orders

/// <summary>Filters for the order list.</summary>
/// <param name="Role"><c>buyer</c> for orders the caller placed, <c>seller</c> for orders it received; both when omitted.</param>
/// <param name="Status">Only orders in this status.</param>
/// <param name="From">Only orders placed on or after this day (UTC).</param>
/// <param name="To">Only orders placed on or before this day (UTC).</param>
/// <param name="Q">Matches part of the order number, for example <c>000123</c>.</param>
public sealed record OrderFilter(string? Role, OrderStatus? Status, DateOnly? From, DateOnly? To, string? Q);

/// <summary>An order in a list.</summary>
/// <param name="Id">The order ID.</param>
/// <param name="OrderNumber">The human-readable order number, for example <c>RS-2026-000123</c>.</param>
/// <param name="Status">The fulfilment status.</param>
/// <param name="PaymentStatus">The payment status.</param>
/// <param name="Retailer">The buying company.</param>
/// <param name="Distributor">The selling company.</param>
/// <param name="Currency">The ISO 4217 currency code; currently always <c>GEL</c>.</param>
/// <param name="Total">The amount payable, VAT included.</param>
/// <param name="ItemCount">The number of lines.</param>
/// <param name="PlacedAt">When the order was placed.</param>
/// <param name="DueDate">When payment is due; set on delivery.</param>
/// <param name="IsOverdue">Whether the due date has passed and the order is not fully paid.</param>
public sealed record OrderSummary(
    Guid Id, string OrderNumber, OrderStatus Status, PaymentStatus PaymentStatus,
    CompanyRef Retailer, CompanyRef Distributor, string Currency, decimal Total, int ItemCount,
    DateTimeOffset? PlacedAt, DateOnly? DueDate, bool IsOverdue);

/// <summary>A line of an order: a snapshot taken at checkout.</summary>
/// <remarks>Editing or deleting the product later does not change the line.</remarks>
/// <param name="ProductId">The product ID; <see langword="null"/> if the product row no longer exists.</param>
/// <param name="Sku">The SKU at checkout.</param>
/// <param name="ProductName">The product name at checkout.</param>
/// <param name="Barcode">The barcode at checkout, if any.</param>
/// <param name="Unit">The unit at checkout.</param>
/// <param name="Quantity">The ordered quantity.</param>
/// <param name="UnitPrice">The tier price at checkout, net of VAT, before the discount.</param>
/// <param name="DiscountPercent">The partnership discount at checkout, in percent.</param>
/// <param name="VatRate">The VAT rate applied, in percent.</param>
/// <param name="LineNet">The line amount after the discount, net of VAT.</param>
/// <param name="LineVat">The VAT on the line.</param>
/// <param name="LineTotal">The line amount payable: net plus VAT.</param>
public sealed record OrderLineDto(
    Guid? ProductId, string Sku, string ProductName, string? Barcode, UnitOfMeasure Unit,
    decimal Quantity, decimal UnitPrice, decimal DiscountPercent, decimal VatRate,
    decimal LineNet, decimal LineVat, decimal LineTotal);

/// <summary>An order with its lines, amounts and lifecycle timestamps.</summary>
/// <param name="Id">The order ID.</param>
/// <param name="OrderNumber">The human-readable order number, for example <c>RS-2026-000123</c>.</param>
/// <param name="Status">The fulfilment status.</param>
/// <param name="PaymentStatus">The payment status.</param>
/// <param name="Side">The caller's side of the order: <c>buyer</c>, <c>seller</c>, or <c>observer</c> (a platform administrator).</param>
/// <param name="Retailer">The buying company.</param>
/// <param name="Distributor">The selling company.</param>
/// <param name="DeliveryAddress">Where the order is delivered.</param>
/// <param name="Warehouse">The warehouse the order ships from.</param>
/// <param name="Currency">The ISO 4217 currency code; currently always <c>GEL</c>.</param>
/// <param name="Subtotal">The sum of the line amounts after discounts, net of VAT.</param>
/// <param name="DiscountTotal">The total partnership discount.</param>
/// <param name="VatTotal">The total VAT.</param>
/// <param name="Total">The amount payable.</param>
/// <param name="AmountPaid">The sum of the payments recorded.</param>
/// <param name="BalanceDue">What is still owed; never negative.</param>
/// <param name="PaymentTermDays">Days to pay after delivery, from the partnership terms at checkout.</param>
/// <param name="DueDate">When payment is due; set on delivery.</param>
/// <param name="IsOverdue">Whether the due date has passed with a balance outstanding.</param>
/// <param name="RequestedDeliveryDate">The retailer's preferred delivery date, if any.</param>
/// <param name="CustomerNote">The retailer's note to the distributor, if any.</param>
/// <param name="InternalNote">The distributor's internal note. Always <see langword="null"/> for the buyer.</param>
/// <param name="CancelReason">Why the order was cancelled or rejected, if it was.</param>
/// <param name="PlacedAt">When the order was placed.</param>
/// <param name="ConfirmedAt">When the distributor confirmed it.</param>
/// <param name="ShippedAt">When it shipped.</param>
/// <param name="DeliveredAt">When it was delivered.</param>
/// <param name="CancelledAt">When it was cancelled or rejected.</param>
/// <param name="Items">The lines, by product name.</param>
/// <param name="AvailableActions">The statuses the caller may move the order to now. Clients should offer exactly these actions.</param>
public sealed record OrderDetail(
    Guid Id, string OrderNumber, OrderStatus Status, PaymentStatus PaymentStatus, string Side,
    CompanyRef Retailer, CompanyRef Distributor, AddressDto? DeliveryAddress, string? Warehouse,
    string Currency, decimal Subtotal, decimal DiscountTotal, decimal VatTotal, decimal Total,
    decimal AmountPaid, decimal BalanceDue, short PaymentTermDays, DateOnly? DueDate, bool IsOverdue,
    DateOnly? RequestedDeliveryDate, string? CustomerNote, string? InternalNote, string? CancelReason,
    DateTimeOffset? PlacedAt, DateTimeOffset? ConfirmedAt, DateTimeOffset? ShippedAt,
    DateTimeOffset? DeliveredAt, DateTimeOffset? CancelledAt,
    IReadOnlyList<OrderLineDto> Items, IReadOnlyList<OrderStatus> AvailableActions);

/// <summary>One status change of an order.</summary>
/// <param name="From">The previous status; <see langword="null"/> for the entry that placed the order.</param>
/// <param name="To">The new status.</param>
/// <param name="ChangedBy">The full name of the user who made the change, if known.</param>
/// <param name="Note">The note or reason given with the change, if any.</param>
/// <param name="At">When the change was made.</param>
public sealed record OrderHistoryEntry(OrderStatus? From, OrderStatus To, string? ChangedBy, string? Note, DateTimeOffset At);

/// <summary>A request body that carries an optional note.</summary>
/// <param name="Note">Recorded in the order history; for rejections and cancellations, shown to the other party as the reason.</param>
public sealed record ReasonNote(string? Note);

/// <summary>Moves an order to the next fulfilment step.</summary>
/// <param name="Status"><c>preparing</c>, <c>shipped</c> or <c>delivered</c>.</param>
/// <param name="Note">An optional note for the order history.</param>
public sealed record AdvanceOrderCommand(OrderStatus Status, string? Note);

/// <summary>A payment recorded against an order.</summary>
/// <param name="Id">The payment ID.</param>
/// <param name="Amount">The amount received.</param>
/// <param name="Method">How the payment was made.</param>
/// <param name="Reference">An external reference such as a bank transaction ID, if any.</param>
/// <param name="PaidAt">When the money was received.</param>
/// <param name="RecordedBy">The full name of the user who recorded the payment, if known.</param>
/// <param name="Note">A note, if any.</param>
public sealed record PaymentDto(Guid Id, decimal Amount, PaymentMethod Method, string? Reference, DateTimeOffset PaidAt, string? RecordedBy, string? Note);

/// <summary>Records a payment received for an order.</summary>
/// <param name="Amount">The amount received; positive, at most 2 decimal places, and not more than the balance due.</param>
/// <param name="Method">How the payment was made.</param>
/// <param name="Reference">An optional external reference, up to 100 characters.</param>
/// <param name="PaidAt">When the money was received. Defaults to now.</param>
/// <param name="Note">An optional note, up to 1,000 characters.</param>
public sealed record RecordPaymentCommand(decimal Amount, PaymentMethod Method, string? Reference, DateTimeOffset? PaidAt, string? Note);

/// <summary>Validates <see cref="RecordPaymentCommand"/>.</summary>
public sealed class RecordPaymentValidator : AbstractValidator<RecordPaymentCommand>
{
    public RecordPaymentValidator()
    {
        RuleFor(x => x.Amount).GreaterThan(0).PrecisionScale(14, 2, ignoreTrailingZeros: true);
        RuleFor(x => x.Method).IsInEnum();
        RuleFor(x => x.Reference).MaximumLength(100);
        RuleFor(x => x.Note).MaximumLength(1000);
    }
}

// ================================================================ errors

/// <summary>Errors of carts, checkout, order transitions and payments.</summary>
public static class OrderErrors
{
    public static readonly Error NotFound = CommonErrors.NotFound("order");

    public static readonly Error CartEmpty =
        new("cart.empty", "The cart is empty.", ErrorType.Conflict);
    public static readonly Error CartAlreadyCheckedOut =
        new("cart.already_checked_out", "This cart was just turned into an order.", ErrorType.Conflict);
    public static Error CartHasIssues(IEnumerable<string> products) =>
        new("cart.has_issues", $"Fix these lines before checking out: {string.Join(", ", products)}.", ErrorType.Conflict);
    public static readonly Error PartnershipNotActive =
        new("cart.partnership_not_active", "You have no approved partnership with this distributor.", ErrorType.Forbidden);
    public static readonly Error AddressNotFound = CommonErrors.NotFound("address");

    public static Error InvalidQuantity(string reason) =>
        new("cart.invalid_quantity", reason, ErrorType.Validation);

    public static Error InsufficientStock(IEnumerable<string> lines) =>
        new("order.insufficient_stock",
            $"Not enough stock in any single warehouse for: {string.Join("; ", lines)}.", ErrorType.Conflict);

    public static Error CreditLimitExceeded(decimal available) =>
        new("order.credit_limit_exceeded",
            $"This order exceeds your credit with the distributor. Available credit: {available:0.00} GEL.", ErrorType.Conflict);

    public static Error InvalidTransition(OrderStatus from, OrderStatus to) =>
        new("order.invalid_transition",
            $"An order that is {from.ToString().ToLowerInvariant()} cannot be moved to {to.ToString().ToLowerInvariant()}.",
            ErrorType.Conflict);

    public static Error PaymentExceedsBalance(decimal balance) =>
        new("payment.exceeds_balance", $"The amount is more than the {balance:0.00} GEL still owed.", ErrorType.Conflict);

    public static readonly Error NotPayable =
        new("payment.order_not_payable", "Payments cannot be recorded on a cancelled or rejected order.", ErrorType.Conflict);
}
