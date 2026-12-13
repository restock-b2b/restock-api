using Asp.Versioning;
using Microsoft.AspNetCore.Mvc;
using Restock.Api.Auth;
using Restock.Api.Common;
using Restock.Application.Common;
using Restock.Application.Waybills;

namespace Restock.Api.Controllers.V1;

/// <summary>
/// RS.ge waybills (zednadebi) for your orders, as a distributor. When RS.ge refuses something the
/// response is 502 with RS.ge's own reason; the full exchange is stored on the waybill.
/// </summary>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}")]
[HasPermission("waybills.create")]
public sealed class WaybillsController(IWaybillService waybills) : ApiControllerBase
{
    /// <summary>Issues an RS.ge waybill for an order.</summary>
    /// <remarks>
    /// The order must be confirmed, preparing or shipped, and must not already have a live waybill.
    /// Waybill type 2 (the default) is delivery by vehicle and requires the driver's personal number and
    /// the car number; type 3 is collection by the buyer; type 4 is a distribution route. The request
    /// and RS.ge's response are stored on the waybill whatever the outcome.
    /// </remarks>
    /// <param name="orderId">The order to issue the waybill for.</param>
    /// <response code="201">RS.ge registered the waybill.</response>
    /// <response code="409">The order is not ready, already has a waybill, or no RS.ge connection is configured.</response>
    /// <response code="502">RS.ge refused the waybill; the response carries its reason.</response>
    [HttpPost("orders/{orderId:guid}/waybill")]
    [ProducesResponseType<WaybillDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<WaybillDto>> Create(Guid orderId, CreateWaybillCommand command, CancellationToken ct)
    {
        var result = await waybills.CreateAsync(orderId, command, ct);
        return result.IsSuccess
            ? CreatedAtAction(nameof(Get), new { id = result.Value.Id, version = "1.0" }, result.Value)
            : Problem(result.Error);
    }

    /// <summary>Lists the caller's waybills, newest first.</summary>
    [HttpGet("waybills")]
    public async Task<ActionResult<PagedResult<WaybillDto>>> List([FromQuery] WaybillFilter filter, [FromQuery] PageRequest paging, CancellationToken ct) =>
        Ok(await waybills.ListAsync(filter, paging, ct));

    /// <summary>Gets a waybill.</summary>
    /// <response code="404">No such waybill belongs to the caller.</response>
    [HttpGet("waybills/{id:guid}")]
    public async Task<ActionResult<WaybillDto>> Get(Guid id, CancellationToken ct) => OkOrProblem(await waybills.GetAsync(id, ct));

    /// <summary>Activates a waybill: the goods are leaving.</summary>
    /// <remarks>RS.ge assigns the official waybill number, and the retailer is notified.</remarks>
    /// <response code="409">The waybill is not in the <c>created</c> state.</response>
    /// <response code="502">RS.ge refused the activation; the response carries its reason.</response>
    [HttpPost("waybills/{id:guid}/activate")]
    public async Task<ActionResult<WaybillDto>> Activate(Guid id, CancellationToken ct) => OkOrProblem(await waybills.ActivateAsync(id, ct));

    /// <summary>Closes a waybill: the goods arrived.</summary>
    /// <response code="409">The waybill is not active.</response>
    /// <response code="502">RS.ge refused to close the waybill; the response carries its reason.</response>
    [HttpPost("waybills/{id:guid}/close")]
    public async Task<ActionResult<WaybillDto>> Close(Guid id, CancellationToken ct) => OkOrProblem(await waybills.CloseAsync(id, ct));

    /// <summary>Cancels a waybill.</summary>
    /// <remarks>
    /// A waybill that never reached RS.ge (a draft, or one RS.ge rejected) is cancelled locally;
    /// otherwise the cancellation is sent to RS.ge.
    /// </remarks>
    /// <response code="409">The waybill is already closed or cancelled.</response>
    /// <response code="502">RS.ge refused the cancellation; the response carries its reason.</response>
    [HttpPost("waybills/{id:guid}/cancel")]
    public async Task<ActionResult<WaybillDto>> Cancel(Guid id, CancellationToken ct) => OkOrProblem(await waybills.CancelAsync(id, ct));
}
