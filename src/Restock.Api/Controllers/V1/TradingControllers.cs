using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Restock.Api.Auth;
using Restock.Api.Common;
using Restock.Application.Catalog;
using Restock.Application.Common;
using Restock.Application.Ordering;

namespace Restock.Api.Controllers.V1;

/// <summary>
/// The buying side: products of your approved distributors, priced for you. Responses differ per
/// company, so they must never be cached under a shared key.
/// </summary>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/catalog")]
[HasPermission("products.read")]
[Authorize(Policy = Policies.ActiveCompany)]
public sealed class CatalogController(ICatalogService catalog, ICategoryService taxonomy) : ApiControllerBase
{
    /// <summary>Lists the distributors the caller may order from, with the caller's commercial terms.</summary>
    /// <remarks>Only distributors with an approved partnership are included.</remarks>
    [HttpGet("distributors")]
    public async Task<ActionResult<IReadOnlyList<CatalogDistributor>>> Distributors(CancellationToken ct) => Ok(await catalog.ListDistributorsAsync(ct));

    /// <summary>Gets the tree of active categories.</summary>
    [HttpGet("categories")]
    public async Task<ActionResult<IReadOnlyList<CategoryNode>>> Categories(CancellationToken ct) => Ok(await taxonomy.GetTreeAsync(false, ct));

    /// <summary>Lists brands.</summary>
    /// <param name="q">Optional case-insensitive filter on the name or slug.</param>
    [HttpGet("brands")]
    public async Task<ActionResult<IReadOnlyList<BrandDto>>> Brands([FromQuery] string? q, CancellationToken ct) => Ok(await taxonomy.ListBrandsAsync(q, ct));

    /// <summary>Searches the products of the caller's approved distributors, priced for the caller.</summary>
    /// <remarks>
    /// Filters: <c>distributorId</c>, <c>categoryId</c> (includes subcategories), <c>brandId</c>,
    /// <c>q</c> (prefix full-text search over Georgian and English names, or an exact SKU or barcode),
    /// <c>inStock</c>. Sort: <c>name</c> (default), <c>name_desc</c>, <c>newest</c>.
    /// Prices reflect the caller's partnership terms, so results are cached per company.
    /// </remarks>
    [HttpGet("products")]
    public async Task<ActionResult<PagedResult<CatalogProduct>>> Products([FromQuery] CatalogQuery query, [FromQuery] PageRequest paging, CancellationToken ct) =>
        Ok(await catalog.SearchAsync(query, paging, ct));

    /// <summary>Gets a catalog product with its images and every price tier.</summary>
    /// <response code="404">The product does not exist or is not available to the caller.</response>
    [HttpGet("products/{id:guid}")]
    public async Task<ActionResult<CatalogProductDetail>> Product(Guid id, CancellationToken ct) => OkOrProblem(await catalog.GetAsync(id, ct));

    /// <summary>Calculates the exact price of a product for a quantity.</summary>
    /// <remarks>Returns the applicable tier price, the partnership discount, VAT and the line totals.</remarks>
    /// <param name="id">The product ID.</param>
    /// <param name="quantity">The quantity to price.</param>
    /// <response code="404">The product does not exist or is not available to the caller.</response>
    [HttpGet("products/{id:guid}/price")]
    [HasPermission("prices.read")]
    public async Task<ActionResult<PriceQuote>> Price(Guid id, [FromQuery] decimal quantity, CancellationToken ct) =>
        OkOrProblem(await catalog.QuoteAsync(id, quantity, ct));
}

/// <summary>Carts: one per distributor. Nothing is reserved until checkout.</summary>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/carts")]
[HasPermission("orders.create")]
[Authorize(Policy = Policies.ActiveCompany)]
public sealed class CartsController(ICartService carts) : ApiControllerBase
{
    /// <summary>Lists the caller's active carts, one per distributor.</summary>
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<CartDto>>> All(CancellationToken ct) => Ok(await carts.GetAllAsync(ct));

    /// <summary>Gets the cart for one distributor, with live prices and stock.</summary>
    /// <remarks>
    /// Lists any issues that would block checkout: inactive products, invalid quantities, missing
    /// prices, insufficient stock. A price change since the item was added is reported but does not
    /// block checkout. An empty cart is returned if none exists yet.
    /// </remarks>
    /// <response code="403">The caller has no approved partnership with this distributor.</response>
    [HttpGet("{distributorId:guid}")]
    public async Task<ActionResult<CartDto>> Get(Guid distributorId, CancellationToken ct) => OkOrProblem(await carts.GetAsync(distributorId, ct));

    /// <summary>Adds a product to the cart.</summary>
    /// <remarks>
    /// Adds to the quantity already in the cart. The resulting quantity must meet the product's
    /// minimum order quantity, and countable units must be whole numbers.
    /// </remarks>
    /// <response code="400">The quantity is invalid for this product.</response>
    /// <response code="403">The caller has no approved partnership with this distributor.</response>
    /// <response code="409">The product has no price for this quantity.</response>
    [HttpPost("{distributorId:guid}/items")]
    public async Task<ActionResult<CartDto>> Add(Guid distributorId, CartItemCommand command, CancellationToken ct) =>
        OkOrProblem(await carts.AddItemAsync(distributorId, command, ct));

    /// <summary>Sets the quantity of a cart line.</summary>
    /// <remarks>A quantity of zero removes the line.</remarks>
    /// <response code="400">The quantity is invalid for this product.</response>
    [HttpPut("{distributorId:guid}/items/{productId:guid}")]
    public async Task<ActionResult<CartDto>> Set(Guid distributorId, Guid productId, QuantityCommand body, CancellationToken ct) =>
        OkOrProblem(await carts.SetQuantityAsync(distributorId, productId, body.Quantity, ct));

    /// <summary>Removes a line from the cart.</summary>
    /// <remarks>Returns the updated cart. Removing a line that is not in the cart is not an error.</remarks>
    [HttpDelete("{distributorId:guid}/items/{productId:guid}")]
    public async Task<ActionResult<CartDto>> Remove(Guid distributorId, Guid productId, CancellationToken ct) =>
        OkOrProblem(await carts.RemoveItemAsync(distributorId, productId, ct));

    /// <summary>Empties the cart.</summary>
    /// <response code="204">The cart was emptied.</response>
    [HttpDelete("{distributorId:guid}")]
    public async Task<IActionResult> Clear(Guid distributorId, CancellationToken ct) => NoContentOrProblem(await carts.ClearAsync(distributorId, ct));

    /// <summary>Checks the cart before checkout, without side effects.</summary>
    /// <remarks>
    /// Re-prices every line and reports the same issues as <c>GET /carts/{distributorId}</c>, for a
    /// "review your order" screen. Checkout additionally enforces the credit limit and requires one
    /// warehouse that can supply every line, so a cart that validates can still be refused at checkout.
    /// </remarks>
    [HttpPost("{distributorId:guid}/validate")]
    public async Task<ActionResult<CartDto>> Validate(Guid distributorId, CancellationToken ct) => OkOrProblem(await carts.GetAsync(distributorId, ct));

    /// <summary>Places an order from the cart.</summary>
    /// <remarks>
    /// In one transaction: locks the stock rows, picks a single warehouse that can supply every line,
    /// re-prices every line, checks the credit limit, reserves the stock, and creates the order.
    /// Send an <c>Idempotency-Key</c> header (any unique string per attempt): a retry with the same key
    /// within 24 hours returns the order already created instead of placing a second one.
    /// </remarks>
    /// <param name="distributorId">The distributor whose cart is checked out.</param>
    /// <param name="idempotencyKey">Optional. A unique value per checkout attempt, reused on retries.</param>
    /// <response code="201">The order was placed.</response>
    /// <response code="409">The cart is empty or has blocking issues, stock is insufficient, or the credit limit would be exceeded.</response>
    [HttpPost("{distributorId:guid}/checkout")]
    [ProducesResponseType<OrderDetail>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<OrderDetail>> Checkout(
        Guid distributorId, CheckoutCommand command, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, CancellationToken ct)
    {
        var result = await carts.CheckoutAsync(distributorId, command, idempotencyKey, ct);
        return result.IsSuccess
            ? CreatedAtAction(nameof(OrdersController.Get), "Orders", new { id = result.Value.Id, version = "1.0" }, result.Value)
            : Problem(result.Error);
    }
}

/// <summary>
/// Orders from both sides. role=buyer|seller narrows the list. Each order lists the status changes
/// you may make in availableActions.
/// </summary>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/orders")]
[HasPermission("orders.read.own")]
public sealed class OrdersController(IOrderService orders) : ApiControllerBase
{
    /// <summary>Lists orders the caller's company is a party to.</summary>
    /// <remarks>
    /// <c>role=buyer</c> shows orders the company placed, <c>role=seller</c> orders it received; both
    /// when omitted. <c>q</c> matches the order number. Platform administrators see every order.
    /// </remarks>
    [HttpGet]
    public async Task<ActionResult<PagedResult<OrderSummary>>> List([FromQuery] OrderFilter filter, [FromQuery] PageRequest paging, CancellationToken ct) =>
        Ok(await orders.ListAsync(filter, paging, ct));

    /// <summary>Gets an order.</summary>
    /// <remarks>
    /// <c>availableActions</c> lists the status changes the caller may make now, so clients can show
    /// only valid actions. Internal notes are visible to the distributor only.
    /// </remarks>
    /// <response code="404">The order does not exist or the caller is not a party to it.</response>
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<OrderDetail>> Get(Guid id, CancellationToken ct) => OkOrProblem(await orders.GetAsync(id, ct));

    /// <summary>Gets the status history of an order, oldest first.</summary>
    /// <response code="404">The order does not exist or the caller is not a party to it.</response>
    [HttpGet("{id:guid}/history")]
    public async Task<ActionResult<IReadOnlyList<OrderHistoryEntry>>> History(Guid id, CancellationToken ct) => OkOrProblem(await orders.HistoryAsync(id, ct));

    /// <summary>Confirms a placed order (distributor).</summary>
    /// <remarks>Reserved stock stays reserved until the order ships. The retailer is notified.</remarks>
    /// <response code="403">The caller is not the distributor, or lacks the <c>orders.approve</c> permission.</response>
    /// <response code="409">The order is not in the <c>placed</c> state, or was changed concurrently.</response>
    [HttpPost("{id:guid}/confirm")]
    [Authorize(Policy = Policies.ActiveCompany)]
    public async Task<ActionResult<OrderDetail>> Confirm(Guid id, ReasonNote body, CancellationToken ct) =>
        OkOrProblem(await orders.ConfirmAsync(id, body.Note, ct));

    /// <summary>Rejects a placed order (distributor).</summary>
    /// <remarks>Releases the reserved stock. The optional note is shown to the retailer as the reason.</remarks>
    /// <response code="403">The caller is not the distributor, or lacks the <c>orders.approve</c> permission.</response>
    /// <response code="409">The order is not in the <c>placed</c> state, or was changed concurrently.</response>
    [HttpPost("{id:guid}/reject")]
    [Authorize(Policy = Policies.ActiveCompany)]
    public async Task<ActionResult<OrderDetail>> Reject(Guid id, ReasonNote body, CancellationToken ct) =>
        OkOrProblem(await orders.RejectAsync(id, body.Note, ct));

    /// <summary>Cancels an order.</summary>
    /// <remarks>
    /// A retailer can cancel only before the order is confirmed; a distributor can cancel until it
    /// ships. Releases the reserved stock and notifies the other party.
    /// </remarks>
    /// <response code="409">The order can no longer be cancelled by the caller, or was changed concurrently.</response>
    [HttpPost("{id:guid}/cancel")]
    [Authorize(Policy = Policies.ActiveCompany)]
    public async Task<ActionResult<OrderDetail>> Cancel(Guid id, ReasonNote body, CancellationToken ct) =>
        OkOrProblem(await orders.CancelAsync(id, body.Note, ct));

    /// <summary>Advances an order through fulfilment (distributor).</summary>
    /// <remarks>
    /// Allowed targets: <c>preparing</c>, <c>shipped</c> (the reserved stock leaves the warehouse) and
    /// <c>delivered</c> (the payment term starts, setting the due date). Confirm, reject and cancel
    /// have their own endpoints.
    /// </remarks>
    /// <response code="400">The target status is not a fulfilment step.</response>
    /// <response code="409">The transition is not allowed from the current status, or the order was changed concurrently.</response>
    [HttpPost("{id:guid}/status")]
    [Authorize(Policy = Policies.ActiveCompany)]
    public async Task<ActionResult<OrderDetail>> Advance(Guid id, AdvanceOrderCommand command, CancellationToken ct) =>
        OkOrProblem(await orders.AdvanceAsync(id, command, ct));

    /// <summary>Lists the payments recorded against an order, oldest first.</summary>
    /// <response code="404">The order does not exist or the caller is not a party to it.</response>
    [HttpGet("{id:guid}/payments")]
    public async Task<ActionResult<IReadOnlyList<PaymentDto>>> Payments(Guid id, CancellationToken ct) => OkOrProblem(await orders.ListPaymentsAsync(id, ct));

    /// <summary>Records a payment received for an order (distributor).</summary>
    /// <remarks>
    /// Partial payments are allowed; paying more than the outstanding balance is not. The order's
    /// payment status is recalculated and the retailer is notified.
    /// </remarks>
    /// <response code="409">The amount exceeds the balance, the order is not payable, or a concurrent payment was recorded.</response>
    [HttpPost("{id:guid}/payments")]
    [HasPermission("payments.record")]
    public async Task<ActionResult<OrderDetail>> RecordPayment(Guid id, RecordPaymentCommand command, CancellationToken ct) =>
        OkOrProblem(await orders.RecordPaymentAsync(id, command, ct));
}
