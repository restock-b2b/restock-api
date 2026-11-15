using Restock.Domain.Enums;

namespace Restock.Domain.Ordering;

/// <summary>Which side of an order is acting.</summary>
public enum OrderParty { Retailer, Distributor }

/// <summary>
/// The order lifecycle: which status changes are legal, and which side may make each one.
///
///   placed ─┬─▶ confirmed ─┬─▶ preparing ─▶ shipped ─▶ delivered
///           │              └──────────────▶ shipped
///           ├─▶ rejected   (distributor, before confirming)
///           └─▶ cancelled  (retailer before confirmation; distributor up to shipping)
///
/// Pure rules with no dependencies, so they are unit-tested directly.
/// </summary>
public static class OrderWorkflow
{
    private static readonly Dictionary<(OrderStatus From, OrderStatus To), OrderParty> Transitions = new()
    {
        [(OrderStatus.Placed, OrderStatus.Confirmed)] = OrderParty.Distributor,
        [(OrderStatus.Placed, OrderStatus.Rejected)] = OrderParty.Distributor,
        [(OrderStatus.Placed, OrderStatus.Cancelled)] = OrderParty.Retailer,
        [(OrderStatus.Confirmed, OrderStatus.Preparing)] = OrderParty.Distributor,
        [(OrderStatus.Confirmed, OrderStatus.Shipped)] = OrderParty.Distributor,
        [(OrderStatus.Confirmed, OrderStatus.Cancelled)] = OrderParty.Distributor,   // e.g. stock found damaged
        [(OrderStatus.Preparing, OrderStatus.Shipped)] = OrderParty.Distributor,
        [(OrderStatus.Preparing, OrderStatus.Cancelled)] = OrderParty.Distributor,
        [(OrderStatus.Shipped, OrderStatus.Delivered)] = OrderParty.Distributor,
    };

    public static bool IsAllowed(OrderStatus from, OrderStatus to, OrderParty party) =>
        Transitions.TryGetValue((from, to), out var allowed) && allowed == party;

    /// <summary>
    /// Whether this party can ever move an order to this status, from any state. A retailer can
    /// never confirm: that is a permission problem (403), not a state problem (409).
    /// </summary>
    public static bool IsEverAllowed(OrderStatus to, OrderParty party) =>
        Transitions.Any(t => t.Key.To == to && t.Value == party);

    /// <summary>The statuses this party may move an order to next - drives the buttons in the UI.</summary>
    public static IReadOnlyList<OrderStatus> NextFor(OrderStatus from, OrderParty party) =>
        Transitions.Where(t => t.Key.From == from && t.Value == party).Select(t => t.Key.To).ToList();

    /// <summary>Leaving the order flow before shipping gives the reserved stock back.</summary>
    public static bool ReleasesReservation(OrderStatus to) => to is OrderStatus.Cancelled or OrderStatus.Rejected;

    /// <summary>Shipping is when goods physically leave: reserved stock becomes removed stock.</summary>
    public static bool ConsumesStock(OrderStatus to) => to == OrderStatus.Shipped;

    /// <summary>Orders that still represent money owed or goods in flight.</summary>
    public static readonly OrderStatus[] Open =
        [OrderStatus.Placed, OrderStatus.Confirmed, OrderStatus.Preparing, OrderStatus.Shipped, OrderStatus.Delivered];
}
