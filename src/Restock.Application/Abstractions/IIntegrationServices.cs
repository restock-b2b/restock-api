using System.Text.Json;
using Restock.Domain.Enums;

namespace Restock.Application.Abstractions;

/// <summary>Encrypts integration credentials at rest. The key lives outside the database.</summary>
public interface ICredentialProtector
{
    /// <summary>Encrypts a value for storage.</summary>
    byte[] Protect(string plaintext);

    /// <summary>Decrypts a value produced by <see cref="Protect"/>. Throws if the data was tampered with.</summary>
    string Unprotect(byte[] protectedData);
}

/// <summary>A connection as a connector sees it: credentials already decrypted, in memory only.</summary>
public sealed record ErpConnection(
    Guid CompanyId, IntegrationProvider Provider, string? BaseUrl,
    IReadOnlyDictionary<string, string> Credentials, JsonElement Settings);

/// <summary>The outcome of a connection test.</summary>
/// <param name="Ok">Whether the remote system accepted the credentials.</param>
/// <param name="Message">A human-readable explanation, including the remote system's reason on failure.</param>
public sealed record ConnectionTestResult(bool Ok, string Message);

/// <summary>A product as the ERP describes it. ExternalId is the ERP's own key.</summary>
public sealed record ErpProduct(string ExternalId, string Sku, string Name, string? NameEn, string? Barcode, string? Unit, decimal? VatRate);

/// <summary>A stock level as the ERP reports it.</summary>
/// <param name="ProductExternalId">The ERP's product key.</param>
/// <param name="WarehouseExternalId">The ERP's warehouse key.</param>
/// <param name="WarehouseName">The warehouse name, used when the warehouse is created on first sync.</param>
/// <param name="Quantity">The on-hand quantity.</param>
public sealed record ErpStock(string ProductExternalId, string WarehouseExternalId, string WarehouseName, decimal Quantity);

/// <summary>A price as the ERP reports it.</summary>
/// <param name="ProductExternalId">The ERP's product key.</param>
/// <param name="UnitPrice">The unit price, net of VAT.</param>
public sealed record ErpPrice(string ProductExternalId, decimal UnitPrice);

/// <summary>
/// One ERP product family (FINA, Optimo, ...). Each implementation translates that system's API
/// into these shapes; the sync logic itself is shared and lives in Application.
/// </summary>
public interface IErpConnector
{
    /// <summary>Whether this connector talks to the given provider.</summary>
    bool Supports(IntegrationProvider provider);

    /// <summary>Checks that the remote system is reachable and accepts the credentials.</summary>
    Task<ConnectionTestResult> TestAsync(ErpConnection connection, CancellationToken ct);

    /// <summary>Streams the ERP's product catalog.</summary>
    IAsyncEnumerable<ErpProduct> GetProductsAsync(ErpConnection connection, CancellationToken ct);

    /// <summary>Streams the ERP's stock levels, per product and warehouse.</summary>
    IAsyncEnumerable<ErpStock> GetStockAsync(ErpConnection connection, CancellationToken ct);

    /// <summary>Streams the ERP's prices.</summary>
    IAsyncEnumerable<ErpPrice> GetPricesAsync(ErpConnection connection, CancellationToken ct);
}

/// <summary>Hands sync runs from the request that started them to the background worker.</summary>
public interface ISyncQueue
{
    /// <summary>Queues a run for the background worker.</summary>
    ValueTask EnqueueAsync(Guid runId, CancellationToken ct = default);

    /// <summary>Yields queued runs as they arrive, until <paramref name="ct"/> is cancelled.</summary>
    IAsyncEnumerable<Guid> ReadAllAsync(CancellationToken ct);
}
