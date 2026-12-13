using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Restock.Api.Auth;
using Restock.Api.Common;
using Restock.Application.Common;
using Restock.Application.Companies;
using Restock.Application.Partnerships;

namespace Restock.Api.Controllers.V1;

/// <summary>Trading relationships: a retailer requests, the distributor approves and sets the terms.</summary>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/partnerships")]
[Authorize]
public sealed class PartnershipsController(IPartnershipService partnerships) : ApiControllerBase
{
    /// <summary>Lists the caller's partnerships.</summary>
    /// <remarks><c>role=buyer</c> or <c>role=seller</c> narrows to one side. Pending requests come first.</remarks>
    [HttpGet]
    public async Task<ActionResult<PagedResult<PartnershipDto>>> List([FromQuery] PartnershipFilter filter, [FromQuery] PageRequest paging, CancellationToken ct) =>
        Ok(await partnerships.ListAsync(filter, paging, ct));

    /// <summary>Gets a partnership and its commercial terms.</summary>
    /// <response code="404">The partnership does not exist or the caller is not a party to it.</response>
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<PartnershipDto>> Get(Guid id, CancellationToken ct) => OkOrProblem(await partnerships.GetAsync(id, ct));

    /// <summary>Requests a partnership with a distributor (retailer).</summary>
    /// <remarks>A request to a distributor that previously rejected the caller reopens that request.</remarks>
    /// <response code="201">The request was sent; the distributor is notified.</response>
    /// <response code="409">A partnership with this distributor already exists.</response>
    [HttpPost]
    [HasPermission("partners.request")]
    [Authorize(Policy = Policies.ActiveCompany)]
    [ProducesResponseType<PartnershipDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<PartnershipDto>> Create(RequestPartnershipCommand command, CancellationToken ct)
    {
        var result = await partnerships.RequestAsync(command, ct);
        return result.IsSuccess
            ? CreatedAtAction(nameof(Get), new { id = result.Value.Id, version = "1.0" }, result.Value)
            : Problem(result.Error);
    }

    /// <summary>Approves a partnership request and sets its commercial terms (distributor).</summary>
    /// <remarks>
    /// Also lifts a suspension. Terms: price list (the distributor's default list when omitted), credit
    /// limit, payment term in days, and discount percentage.
    /// </remarks>
    /// <response code="409">The partnership is neither pending nor suspended.</response>
    [HttpPost("{id:guid}/approve")]
    [HasPermission("partners.approve")]
    [Authorize(Policy = Policies.ActiveCompany)]
    public async Task<ActionResult<PartnershipDto>> Approve(Guid id, PartnershipTermsCommand terms, CancellationToken ct) =>
        OkOrProblem(await partnerships.ApproveAsync(id, terms, ct));

    /// <summary>Rejects a partnership request (distributor).</summary>
    /// <remarks>The optional reason is shown to the retailer, who may request again later.</remarks>
    /// <response code="409">The partnership is not pending.</response>
    [HttpPost("{id:guid}/reject")]
    [HasPermission("partners.approve")]
    public async Task<ActionResult<PartnershipDto>> Reject(Guid id, ReasonCommand body, CancellationToken ct) =>
        OkOrProblem(await partnerships.RejectAsync(id, body.Reason, ct));

    /// <summary>Suspends an approved partnership (distributor).</summary>
    /// <remarks>The retailer can no longer order; history is kept. Approving again lifts the suspension.</remarks>
    /// <response code="409">The partnership is not approved.</response>
    [HttpPost("{id:guid}/suspend")]
    [HasPermission("partners.approve")]
    public async Task<ActionResult<PartnershipDto>> Suspend(Guid id, ReasonCommand body, CancellationToken ct) =>
        OkOrProblem(await partnerships.SuspendAsync(id, body.Reason, ct));

    /// <summary>Changes the commercial terms of a partnership (distributor).</summary>
    /// <remarks>Applies to future orders and catalog prices immediately; existing orders are unaffected.</remarks>
    /// <response code="409">The partnership is neither approved nor suspended.</response>
    [HttpPut("{id:guid}/terms")]
    [HasPermission("partners.approve")]
    public async Task<ActionResult<PartnershipDto>> UpdateTerms(Guid id, PartnershipTermsCommand terms, CancellationToken ct) =>
        OkOrProblem(await partnerships.UpdateTermsAsync(id, terms, ct));
}
