using Asp.Versioning;
using Microsoft.AspNetCore.Mvc;
using Restock.Api.Auth;
using Restock.Api.Common;
using Restock.Application.Abstractions;
using Restock.Application.Common;
using Restock.Application.Integrations;

namespace Restock.Api.Controllers.V1;

/// <summary>
/// Connections to RS.ge and ERP systems (FINA, Optimo). Credentials are encrypted at rest and
/// never returned - only which fields are set.
/// </summary>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/integrations")]
[HasPermission("integrations.manage")]
public sealed class IntegrationsController(IIntegrationService integrations) : ApiControllerBase
{
    /// <summary>Lists the caller's integration connections.</summary>
    /// <remarks>Credentials are never returned; each connection reports only which credential fields are set.</remarks>
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<IntegrationDto>>> List(CancellationToken ct) => Ok(await integrations.ListAsync(ct));

    /// <summary>Creates an integration connection.</summary>
    /// <remarks>Credentials are encrypted with AES-256-GCM before they are stored.</remarks>
    /// <response code="201">The connection was created.</response>
    /// <response code="409">A connection to this provider already exists.</response>
    [HttpPost]
    [ProducesResponseType<IntegrationDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<IntegrationDto>> Create(IntegrationCommand command, CancellationToken ct)
    {
        var result = await integrations.CreateAsync(command, ct);
        return result.IsSuccess ? StatusCode(StatusCodes.Status201Created, result.Value) : Problem(result.Error);
    }

    /// <summary>Updates an integration connection.</summary>
    /// <remarks>Omit <c>credentials</c> to keep the stored ones.</remarks>
    [HttpPut("{id:guid}")]
    public async Task<ActionResult<IntegrationDto>> Update(Guid id, IntegrationCommand command, CancellationToken ct) =>
        OkOrProblem(await integrations.UpdateAsync(id, command, ct));

    /// <summary>Deletes an integration connection.</summary>
    /// <response code="204">The connection was deleted.</response>
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) => NoContentOrProblem(await integrations.DeleteAsync(id, ct));

    /// <summary>Tests whether the remote system accepts the stored credentials.</summary>
    [HttpPost("{id:guid}/test")]
    public async Task<ActionResult<ConnectionTestResult>> Test(Guid id, CancellationToken ct) => OkOrProblem(await integrations.TestAsync(id, ct));

    /// <summary>Starts a sync of products, stock or prices.</summary>
    /// <remarks>
    /// The sync runs in the background. Poll <c>GET /integrations/runs/{runId}</c> until its status is no
    /// longer <c>running</c>. Only one sync of each kind can run per connection at a time.
    /// </remarks>
    /// <response code="202">The sync was queued; the response describes the new run.</response>
    /// <response code="400">The connection is to RS.ge, which has nothing to synchronize, or the kind is not supported.</response>
    /// <response code="403">Only distributors synchronize products, stock and prices.</response>
    /// <response code="409">A sync of this kind is already running for this connection, or the connection is switched off.</response>
    /// <response code="502">Restock has no connector for this provider yet.</response>
    [HttpPost("{id:guid}/sync")]
    [ProducesResponseType<SyncRunDto>(StatusCodes.Status202Accepted)]
    public async Task<ActionResult<SyncRunDto>> Sync(Guid id, StartSyncCommand command, CancellationToken ct)
    {
        var result = await integrations.StartSyncAsync(id, command, ct);
        return result.IsSuccess
            ? AcceptedAtAction(nameof(Run), new { runId = result.Value.Id, version = "1.0" }, result.Value)
            : Problem(result.Error);
    }

    /// <summary>Lists the sync runs of a connection, newest first.</summary>
    [HttpGet("{id:guid}/runs")]
    public async Task<ActionResult<PagedResult<SyncRunDto>>> Runs(Guid id, [FromQuery] PageRequest paging, CancellationToken ct) =>
        OkOrProblem(await integrations.ListRunsAsync(id, paging, ct));

    /// <summary>Gets one sync run, including its counts and any error.</summary>
    /// <param name="runId">The run ID returned when the sync was started.</param>
    [HttpGet("runs/{runId:guid}")]
    public async Task<ActionResult<SyncRunDto>> Run(Guid runId, CancellationToken ct) => OkOrProblem(await integrations.GetRunAsync(runId, ct));
}
