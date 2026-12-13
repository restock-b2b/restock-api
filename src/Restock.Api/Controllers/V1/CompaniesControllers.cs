using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Restock.Api.Auth;
using Restock.Api.Common;
using Restock.Application.Common;
using Restock.Application.Companies;

namespace Restock.Api.Controllers.V1;

/// <summary>Your own company, other companies' public profiles, and distributors to partner with.</summary>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}")]
[Authorize]
public sealed class CompaniesController(ICompanyService companies) : ApiControllerBase
{
    /// <summary>Gets the caller's company profile.</summary>
    [HttpGet("companies/me")]
    public async Task<ActionResult<CompanyProfile>> GetMine(CancellationToken ct) => Ok(await companies.GetMineAsync(ct));

    /// <summary>Updates the caller's company profile.</summary>
    /// <remarks>The tax ID and company type are fixed at registration and cannot be changed here.</remarks>
    [HttpPut("companies/me")]
    [HasPermission("company.manage")]
    public async Task<ActionResult<CompanyProfile>> UpdateMine(UpdateCompanyCommand command, CancellationToken ct) =>
        OkOrProblem(await companies.UpdateMineAsync(command, ct));

    /// <summary>Uploads the company logo.</summary>
    /// <remarks>
    /// Accepts JPEG, PNG or WebP up to 5 MB; the format is detected from the file content, and SVG is
    /// refused. Replaces the previous logo, which is deleted from storage.
    /// </remarks>
    /// <param name="file">The image file, as a <c>multipart/form-data</c> field named <c>file</c>.</param>
    /// <response code="400">The file is empty, too large, or not a supported image format.</response>
    /// <response code="502">File storage is not configured.</response>
    [HttpPut("companies/me/logo")]
    [HasPermission("company.manage")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(UploadLimits.RequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = UploadLimits.RequestBytes)]
    public async Task<ActionResult<CompanyProfile>> UploadLogo(IFormFile file, CancellationToken ct)
    {
        await using var stream = file.OpenReadStream();
        return OkOrProblem(await companies.UploadLogoAsync(stream, ct));
    }

    /// <summary>Gets another company's public profile.</summary>
    /// <remarks>Only active companies are visible.</remarks>
    /// <response code="404">No active company with this ID exists.</response>
    [HttpGet("companies/{id:guid}")]
    public async Task<ActionResult<PublicCompany>> GetPublic(Guid id, CancellationToken ct) =>
        OkOrProblem(await companies.GetPublicAsync(id, ct));

    /// <summary>Lists active distributors the caller could partner with.</summary>
    /// <remarks>Each entry includes the status of the caller's partnership with that distributor, if any.</remarks>
    /// <param name="q">Optional case-insensitive filter on the distributor's name.</param>
    [HttpGet("distributors")]
    [HasPermission("partners.request")]
    public async Task<ActionResult<PagedResult<DistributorCard>>> Distributors([FromQuery] string? q, [FromQuery] PageRequest paging, CancellationToken ct) =>
        Ok(await companies.ListDistributorsAsync(q, paging, ct));
}

/// <summary>Platform moderation: the approval queue for newly registered companies.</summary>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/admin/companies")]
[HasPermission("companies.approve")]
public sealed class AdminCompaniesController(ICompanyService companies) : ApiControllerBase
{
    /// <summary>Lists all companies for moderation.</summary>
    /// <remarks>Pending registrations come first (the approval queue), then the newest companies.</remarks>
    [HttpGet]
    public async Task<ActionResult<PagedResult<CompanyAdminRow>>> List([FromQuery] CompanyAdminFilter filter, [FromQuery] PageRequest paging, CancellationToken ct) =>
        Ok(await companies.ListForAdminAsync(filter, paging, ct));

    /// <summary>Approves a pending registration.</summary>
    /// <remarks>The company can start trading immediately. Its administrators are notified.</remarks>
    /// <response code="409">The company is not pending.</response>
    [HttpPost("{id:guid}/approve")]
    public async Task<ActionResult<CompanyProfile>> Approve(Guid id, CancellationToken ct) => OkOrProblem(await companies.ApproveAsync(id, ct));

    /// <summary>Rejects a pending registration.</summary>
    /// <remarks>Ends the sessions of the company's users. The optional reason is shown to the company.</remarks>
    /// <response code="409">The company is not pending.</response>
    [HttpPost("{id:guid}/reject")]
    public async Task<ActionResult<CompanyProfile>> Reject(Guid id, ReasonCommand body, CancellationToken ct) =>
        OkOrProblem(await companies.RejectAsync(id, body.Reason, ct));

    /// <summary>Suspends an active company.</summary>
    /// <remarks>
    /// Trading stops, every session of the company's users is ended, and their access tokens are
    /// rejected from the next request on. The optional reason is shown to the company.
    /// </remarks>
    /// <response code="409">The company is not active.</response>
    [HttpPost("{id:guid}/suspend")]
    public async Task<ActionResult<CompanyProfile>> Suspend(Guid id, ReasonCommand body, CancellationToken ct) =>
        OkOrProblem(await companies.SuspendAsync(id, body.Reason, ct));

    /// <summary>Reactivates a suspended company.</summary>
    /// <response code="409">The company is not suspended.</response>
    [HttpPost("{id:guid}/reactivate")]
    public async Task<ActionResult<CompanyProfile>> Reactivate(Guid id, CancellationToken ct) => OkOrProblem(await companies.ReactivateAsync(id, ct));
}

/// <summary>Staff of your company: invitations, roles, deactivation.</summary>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}")]
[HasPermission("users.manage")]
public sealed class UsersController(IStaffService staff) : ApiControllerBase
{
    /// <summary>Lists the staff of the caller's company.</summary>
    /// <remarks>Each member's status is <c>active</c>, <c>disabled</c>, or <c>invited</c> (not yet accepted).</remarks>
    [HttpGet("users")]
    public async Task<ActionResult<IReadOnlyList<StaffMember>>> List(CancellationToken ct) => Ok(await staff.ListAsync(ct));

    /// <summary>Gets one staff member.</summary>
    /// <response code="404">No such user in the caller's company.</response>
    [HttpGet("users/{id:guid}")]
    public async Task<ActionResult<StaffMember>> Get(Guid id, CancellationToken ct) => OkOrProblem(await staff.GetAsync(id, ct));

    /// <summary>Invites a colleague to the caller's company.</summary>
    /// <remarks>
    /// The invitee receives an email link to set their password; it is valid for 7 days. Only roles
    /// that match the company's type can be granted.
    /// </remarks>
    /// <response code="201">The user was created in the <c>invited</c> state.</response>
    /// <response code="400">A requested role cannot be granted by this type of company.</response>
    /// <response code="409">The email address is already registered.</response>
    [HttpPost("users")]
    [ProducesResponseType<StaffMember>(StatusCodes.Status201Created)]
    public async Task<ActionResult<StaffMember>> Invite(InviteStaffCommand command, CancellationToken ct)
    {
        var result = await staff.InviteAsync(command, ct);
        return result.IsSuccess
            ? CreatedAtAction(nameof(Get), new { id = result.Value.Id, version = "1.0" }, result.Value)
            : Problem(result.Error);
    }

    /// <summary>Updates a staff member's name, phone and active flag.</summary>
    /// <remarks>
    /// Deactivating a user ends all of their sessions. Users cannot deactivate themselves, and the
    /// company's last administrator cannot be deactivated.
    /// </remarks>
    /// <response code="409">The caller tried to deactivate themselves, or the change would leave the company without an administrator.</response>
    [HttpPut("users/{id:guid}")]
    public async Task<ActionResult<StaffMember>> Update(Guid id, UpdateStaffCommand command, CancellationToken ct) =>
        OkOrProblem(await staff.UpdateAsync(id, command, ct));

    /// <summary>Replaces a staff member's roles.</summary>
    /// <remarks>The company must always keep at least one active administrator, and users cannot remove their own administrator role.</remarks>
    /// <response code="400">A requested role cannot be granted by this type of company.</response>
    /// <response code="409">The caller tried to remove their own administrator role, or the change would leave the company without an administrator.</response>
    [HttpPut("users/{id:guid}/roles")]
    public async Task<ActionResult<StaffMember>> SetRoles(Guid id, SetRolesCommand command, CancellationToken ct) =>
        OkOrProblem(await staff.SetRolesAsync(id, command, ct));

    /// <summary>Removes a staff member.</summary>
    /// <remarks>
    /// A soft delete: orders the user placed keep pointing at them. All of their sessions are ended.
    /// Users cannot remove themselves, and the last administrator cannot be removed.
    /// </remarks>
    /// <response code="204">The user was removed.</response>
    /// <response code="409">The caller tried to remove themselves, or the user is the last administrator.</response>
    [HttpDelete("users/{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) => NoContentOrProblem(await staff.DeleteAsync(id, ct));

    /// <summary>Lists the roles the caller can grant within their company.</summary>
    [HttpGet("roles")]
    public async Task<ActionResult<IReadOnlyList<RoleInfo>>> Roles(CancellationToken ct) => Ok(await staff.AssignableRolesAsync(ct));
}

/// <summary>Delivery addresses of your company.</summary>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/addresses")]
[Authorize]
public sealed class AddressesController(IAddressService addresses) : ApiControllerBase
{
    /// <summary>Lists the company's active addresses.</summary>
    /// <remarks>The default delivery address comes first.</remarks>
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<AddressDto>>> List(CancellationToken ct) => Ok(await addresses.ListAsync(ct));

    /// <summary>Adds an address.</summary>
    /// <remarks>The company's first address always becomes the default.</remarks>
    [HttpPost]
    [HasPermission("company.manage")]
    [ProducesResponseType<AddressDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<AddressDto>> Create(AddressCommand command, CancellationToken ct)
    {
        var result = await addresses.CreateAsync(command, ct);
        return result.IsSuccess ? StatusCode(StatusCodes.Status201Created, result.Value) : Problem(result.Error);
    }

    /// <summary>Updates an address.</summary>
    [HttpPut("{id:guid}")]
    [HasPermission("company.manage")]
    public async Task<ActionResult<AddressDto>> Update(Guid id, AddressCommand command, CancellationToken ct) =>
        OkOrProblem(await addresses.UpdateAsync(id, command, ct));

    /// <summary>Makes an address the default delivery address.</summary>
    /// <remarks>A company has exactly one default; the previous default is cleared.</remarks>
    [HttpPut("{id:guid}/default")]
    [HasPermission("company.manage")]
    public async Task<ActionResult<AddressDto>> MakeDefault(Guid id, CancellationToken ct) => OkOrProblem(await addresses.MakeDefaultAsync(id, ct));

    /// <summary>Deactivates an address.</summary>
    /// <remarks>Past orders keep referencing it, so the row is deactivated rather than deleted.</remarks>
    /// <response code="204">The address was deactivated.</response>
    [HttpDelete("{id:guid}")]
    [HasPermission("company.manage")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) => NoContentOrProblem(await addresses.DeleteAsync(id, ct));
}
