using System.Text.Json;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Restock.Application.Abstractions;
using Restock.Application.Common;
using Restock.Domain.Entities;
using Restock.Domain.Enums;

namespace Restock.Application.Integrations;

/// <summary>A connection to an external system.</summary>
/// <remarks>Credentials are write-only: the API reports which fields are set, never their values.</remarks>
/// <param name="Id">The connection ID.</param>
/// <param name="Provider">The external system.</param>
/// <param name="BaseUrl">The system's API address, if it needs one.</param>
/// <param name="Settings">Provider-specific, non-secret settings, as a JSON object.</param>
/// <param name="IsActive">Whether the connection is used.</param>
/// <param name="CredentialFields">The names of the credential fields that are set, for example <c>serviceUser</c>.</param>
/// <param name="LastSyncAt">When a sync over this connection last finished, if ever.</param>
/// <param name="CreatedAt">When the connection was created.</param>
public sealed record IntegrationDto(
    Guid Id, IntegrationProvider Provider, string? BaseUrl, JsonElement Settings, bool IsActive,
    IReadOnlyList<string> CredentialFields, DateTimeOffset? LastSyncAt, DateTimeOffset CreatedAt);

/// <summary>Creates or updates a connection to an external system.</summary>
/// <param name="Provider">The external system. A company has at most one connection per provider.</param>
/// <param name="BaseUrl">The system's API address, if it needs one; an absolute HTTP(S) URL.</param>
/// <param name="Credentials">
/// Secret fields, for example <c>serviceUser</c> and <c>servicePassword</c> for RS.ge. Required when
/// creating; omit on update to keep the stored ones. At most 10 fields.
/// </param>
/// <param name="Settings">Optional provider-specific, non-secret settings, as a JSON object.</param>
/// <param name="IsActive">Whether the connection is used.</param>
public sealed record IntegrationCommand(
    IntegrationProvider Provider, string? BaseUrl, IReadOnlyDictionary<string, string>? Credentials,
    JsonElement? Settings, bool IsActive = true);

/// <summary>Starts a sync.</summary>
/// <param name="Entity"><c>products</c>, <c>stock</c> or <c>prices</c>.</param>
public sealed record StartSyncCommand(SyncEntity Entity);

/// <summary>One run of an ERP sync.</summary>
/// <param name="Id">The run ID.</param>
/// <param name="ConnectionId">The connection the run uses.</param>
/// <param name="Entity">What the run imports.</param>
/// <param name="Status">The run's status; <c>running</c> until it finishes.</param>
/// <param name="StartedAt">When the run was queued.</param>
/// <param name="FinishedAt">When it finished, if it has.</param>
/// <param name="RecordsProcessed">Records imported successfully.</param>
/// <param name="RecordsFailed">Records that could not be imported.</param>
/// <param name="ErrorMessage">Why the run failed, if it did.</param>
public sealed record SyncRunDto(
    Guid Id, Guid ConnectionId, SyncEntity Entity, SyncStatus Status, DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt, int RecordsProcessed, int RecordsFailed, string? ErrorMessage);

/// <summary>Validates <see cref="IntegrationCommand"/>.</summary>
public sealed class IntegrationValidator : AbstractValidator<IntegrationCommand>
{
    public IntegrationValidator()
    {
        RuleFor(x => x.Provider).IsInEnum();
        RuleFor(x => x.BaseUrl).HttpUrl().MaximumLength(500);
        RuleFor(x => x.Credentials).Must(c => c is null || c.Count <= 10 && c.All(kv => kv.Key.Length <= 50 && kv.Value.Length <= 500))
            .WithMessage("At most 10 credential fields, keys up to 50 and values up to 500 characters.");
        RuleFor(x => x.Settings).Must(s => s is null || s.Value.ValueKind == JsonValueKind.Object)
            .WithMessage("Settings must be a JSON object.");
    }
}

/// <summary>Errors of integration connections and syncs.</summary>
public static class IntegrationErrors
{
    public static readonly Error NotFound = CommonErrors.NotFound("integration");
    public static readonly Error RunNotFound = CommonErrors.NotFound("sync_run");

    public static readonly Error AlreadyConnected =
        new("integration.already_connected", "You already have a connection to this system. Edit it instead.", ErrorType.Conflict);
    public static readonly Error CredentialsRequired =
        new("integration.credentials_required", "Credentials are required for a new connection.", ErrorType.Validation);
    public static readonly Error NotAnErp =
        new("integration.not_an_erp", "RS.ge is used for waybills; it has nothing to synchronise.", ErrorType.Validation);
    public static readonly Error NotADistributor =
        new("integration.not_a_distributor", "Only distributors synchronise products, stock and prices.", ErrorType.Forbidden);
    public static readonly Error Inactive =
        new("integration.inactive", "This connection is switched off.", ErrorType.Conflict);
    public static readonly Error SyncAlreadyRunning =
        new("integration.sync_running", "A sync of this kind is already running for this connection.", ErrorType.Conflict);

    public static Error NoConnector(IntegrationProvider provider) =>
        new("integration.no_connector", $"Restock cannot talk to {provider} yet.", ErrorType.ExternalService);
}

/// <summary>The caller's connections to RS.ge and ERP systems, and their sync runs.</summary>
public interface IIntegrationService
{
    /// <summary>Lists the caller's connections. Credentials are never returned.</summary>
    Task<IReadOnlyList<IntegrationDto>> ListAsync(CancellationToken ct = default);

    /// <summary>Creates a connection; its credentials are encrypted before they are stored.</summary>
    Task<Result<IntegrationDto>> CreateAsync(IntegrationCommand command, CancellationToken ct = default);

    /// <summary>Updates a connection. Credentials are replaced only when the command contains them.</summary>
    Task<Result<IntegrationDto>> UpdateAsync(Guid id, IntegrationCommand command, CancellationToken ct = default);

    /// <summary>Deletes a connection.</summary>
    Task<Result> DeleteAsync(Guid id, CancellationToken ct = default);

    /// <summary>Checks whether the remote system accepts the stored credentials.</summary>
    Task<Result<ConnectionTestResult>> TestAsync(Guid id, CancellationToken ct = default);

    /// <summary>Queues a sync run. The run executes in the background (see <see cref="IErpSyncService"/>).</summary>
    Task<Result<SyncRunDto>> StartSyncAsync(Guid id, StartSyncCommand command, CancellationToken ct = default);

    /// <summary>Lists a connection's sync runs, newest first.</summary>
    Task<Result<PagedResult<SyncRunDto>>> ListRunsAsync(Guid id, PageRequest page, CancellationToken ct = default);

    /// <summary>Gets one sync run of the caller's company.</summary>
    Task<Result<SyncRunDto>> GetRunAsync(Guid runId, CancellationToken ct = default);
}

/// <inheritdoc cref="IIntegrationService"/>
internal sealed class IntegrationService(
    IApplicationDbContext db,
    ICurrentUser user,
    ICredentialProtector protector,
    ErpConnectors connectors,
    ISyncQueue queue,
    IValidator<IntegrationCommand> validator,
    TimeProvider clock) : IIntegrationService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<IntegrationDto>> ListAsync(CancellationToken ct = default) =>
        (await Mine().AsNoTracking().OrderBy(c => c.Provider).ToListAsync(ct)).Select(ToDto).ToList();

    public async Task<Result<IntegrationDto>> CreateAsync(IntegrationCommand command, CancellationToken ct = default)
    {
        if (await validator.CheckAsync(command, ct) is { } invalid) return invalid;
        if (command.Credentials is not { Count: > 0 }) return IntegrationErrors.CredentialsRequired;

        var connection = new IntegrationConnection
        {
            Id = Guid.CreateVersion7(),
            CompanyId = user.CompanyId,
            Provider = command.Provider,
            CreatedAt = clock.GetUtcNow().UtcDateTime,
        };
        Apply(connection, command);
        db.IntegrationConnections.Add(connection);
        db.Audit(user, clock, "create", "integration", connection.Id, new { command.Provider, command.BaseUrl });   // never the secrets
        try { await db.SaveChangesAsync(ct); }
        catch (UniqueConstraintViolationException) { return IntegrationErrors.AlreadyConnected; }
        return ToDto(connection);
    }

    public async Task<Result<IntegrationDto>> UpdateAsync(Guid id, IntegrationCommand command, CancellationToken ct = default)
    {
        if (await validator.CheckAsync(command, ct) is { } invalid) return invalid;
        var connection = await Mine().SingleOrDefaultAsync(c => c.Id == id, ct);
        if (connection is null) return IntegrationErrors.NotFound;

        Apply(connection, command with { Provider = connection.Provider });   // the provider is fixed once created
        db.Audit(user, clock, "update", "integration", id, new { command.BaseUrl, credentialsChanged = command.Credentials is not null });
        await db.SaveChangesAsync(ct);
        return ToDto(connection);
    }

    public async Task<Result> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var connection = await Mine().SingleOrDefaultAsync(c => c.Id == id, ct);
        if (connection is null) return IntegrationErrors.NotFound;
        db.IntegrationConnections.Remove(connection);   // run history cascades
        db.Audit(user, clock, "delete", "integration", id);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    public async Task<Result<ConnectionTestResult>> TestAsync(Guid id, CancellationToken ct = default)
    {
        var connection = await Mine().AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
        if (connection is null) return IntegrationErrors.NotFound;
        if (connection.Provider == IntegrationProvider.RsGe)
            return new ConnectionTestResult(true, "RS.ge credentials are stored. They are checked on the first waybill.");

        var connector = connectors.For(connection.Provider);
        if (connector is null) return IntegrationErrors.NoConnector(connection.Provider);
        return await connector.TestAsync(ErpConnections.Open(connection, protector), ct);
    }

    public async Task<Result<SyncRunDto>> StartSyncAsync(Guid id, StartSyncCommand command, CancellationToken ct = default)
    {
        if (user.CompanyType is not (CompanyType.Distributor or CompanyType.Both)) return IntegrationErrors.NotADistributor;
        var connection = await Mine().AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
        if (connection is null) return IntegrationErrors.NotFound;
        if (connection.Provider == IntegrationProvider.RsGe) return IntegrationErrors.NotAnErp;
        if (!connection.IsActive) return IntegrationErrors.Inactive;
        if (connectors.For(connection.Provider) is null) return IntegrationErrors.NoConnector(connection.Provider);
        if (command.Entity is not (SyncEntity.Products or SyncEntity.Stock or SyncEntity.Prices))
            return new ValidationError(new Dictionary<string, string[]> { ["Entity"] = ["Choose products, stock or prices."] });

        var busy = await db.IntegrationSyncRuns.AnyAsync(r => r.ConnectionId == id && r.Entity == command.Entity && r.Status == SyncStatus.Running, ct);
        if (busy) return IntegrationErrors.SyncAlreadyRunning;

        var run = new IntegrationSyncRun
        {
            Id = Guid.CreateVersion7(), ConnectionId = id, Entity = command.Entity,
            Status = SyncStatus.Running, StartedAt = clock.GetUtcNow().UtcDateTime,
        };
        db.IntegrationSyncRuns.Add(run);
        db.Audit(user, clock, "start_sync", "integration", id, command);
        await db.SaveChangesAsync(ct);

        await queue.EnqueueAsync(run.Id, ct);   // the background worker takes it from here
        return ToRunDto(run);
    }

    public async Task<Result<PagedResult<SyncRunDto>>> ListRunsAsync(Guid id, PageRequest page, CancellationToken ct = default)
    {
        if (!await Mine().AnyAsync(c => c.Id == id, ct)) return IntegrationErrors.NotFound;
        var rows = await db.IntegrationSyncRuns.AsNoTracking().Where(r => r.ConnectionId == id)
            .OrderByDescending(r => r.StartedAt).ToPagedAsync(page, ct);
        return rows.Map(ToRunDto);
    }

    public async Task<Result<SyncRunDto>> GetRunAsync(Guid runId, CancellationToken ct = default)
    {
        var run = await db.IntegrationSyncRuns.AsNoTracking()
            .SingleOrDefaultAsync(r => r.Id == runId && r.Connection.CompanyId == user.CompanyId, ct);
        return run is null ? IntegrationErrors.RunNotFound : ToRunDto(run);
    }

    // ----------------------------------------------------------------- helpers
    private IQueryable<IntegrationConnection> Mine() => db.IntegrationConnections.Where(c => c.CompanyId == user.CompanyId);

    private void Apply(IntegrationConnection c, IntegrationCommand command)
    {
        c.BaseUrl = command.BaseUrl;
        c.IsActive = command.IsActive;
        c.Settings = command.Settings is { } s ? s.GetRawText() : c.Settings ?? "{}";
        if (command.Credentials is { } credentials)
            c.CredentialsEncrypted = protector.Protect(JsonSerializer.Serialize(credentials, Json));
    }

    private IntegrationDto ToDto(IntegrationConnection c) => new(
        c.Id, c.Provider, c.BaseUrl, JsonDocument.Parse(c.Settings).RootElement.Clone(), c.IsActive,
        ErpConnections.Open(c, protector).Credentials.Keys.Order().ToList(),
        c.LastSyncAt is { } at ? new DateTimeOffset(at, TimeSpan.Zero) : null,
        new DateTimeOffset(c.CreatedAt, TimeSpan.Zero));

    internal static SyncRunDto ToRunDto(IntegrationSyncRun r) => new(
        r.Id, r.ConnectionId, r.Entity, r.Status, new DateTimeOffset(r.StartedAt, TimeSpan.Zero),
        r.FinishedAt is { } f ? new DateTimeOffset(f, TimeSpan.Zero) : null, r.RecordsProcessed, r.RecordsFailed, r.ErrorMessage);
}

/// <summary>Picks the connector that speaks a provider's language.</summary>
internal sealed class ErpConnectors(IEnumerable<IErpConnector> all)
{
    public IErpConnector? For(IntegrationProvider provider) => all.FirstOrDefault(c => c.Supports(provider));
}

/// <summary>Converts stored connections to their decrypted, in-memory form.</summary>
internal static class ErpConnections
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Decrypts a stored connection for use in memory.</summary>
    public static ErpConnection Open(IntegrationConnection c, ICredentialProtector protector) => new(
        c.CompanyId, c.Provider, c.BaseUrl,
        JsonSerializer.Deserialize<Dictionary<string, string>>(protector.Unprotect(c.CredentialsEncrypted), Json) ?? [],
        JsonDocument.Parse(string.IsNullOrEmpty(c.Settings) ? "{}" : c.Settings).RootElement.Clone());
}
