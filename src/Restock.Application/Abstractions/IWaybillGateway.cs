using Restock.Domain.Enums;

namespace Restock.Application.Abstractions;

/// <summary>RS.ge service-user credentials, created by the taxpayer in the RS.ge portal for software access.</summary>
/// <summary>An RS.ge service user, as configured in the company's RS.ge connection.</summary>
/// <param name="ServiceUser">The service user name.</param>
/// <param name="ServicePassword">The service user password.</param>
public sealed record RsCredentials(string ServiceUser, string ServicePassword);

/// <summary>A line of a waybill document.</summary>
/// <param name="Name">The product name.</param>
/// <param name="Unit">The unit; the gateway maps it to RS.ge's unit code.</param>
/// <param name="Barcode">The barcode, if any.</param>
/// <param name="Quantity">The quantity shipped.</param>
/// <param name="UnitPrice">The unit price.</param>
/// <param name="Amount">The line amount.</param>
public sealed record WaybillLine(string Name, UnitOfMeasure Unit, string? Barcode, decimal Quantity, decimal UnitPrice, decimal Amount);

/// <summary>A waybill as Restock describes it. The gateway translates it into RS.ge's own format.</summary>
public sealed record WaybillDocument(
    short Type, string SellerTaxId, string BuyerTaxId, string BuyerName,
    string StartAddress, string EndAddress, string? DriverTaxId, string? DriverName, string? CarNumber,
    decimal TransportCost, DateTimeOffset BeginDate, string? Comment, IReadOnlyList<WaybillLine> Goods);

/// <summary>
/// What RS.ge answered. Request and response payloads are always returned - also on failure - so
/// they can be stored on the waybill for audit and for disputes.
/// </summary>
public sealed record GatewayResult(
    bool Ok, long? WaybillId, string? WaybillNumber, string? ErrorCode, string? ErrorMessage,
    string RequestPayload, string ResponsePayload);

/// <summary>
/// RS.ge waybill service. The operations mirror its lifecycle: save a draft, activate it (goods
/// leave), close it (goods arrived), or cancel it. Implementations: a simulator now; the SOAP
/// client for services.rs.ge once test access is granted (stage 5).
/// </summary>
public interface IWaybillGateway
{
    Task<GatewayResult> SaveAsync(RsCredentials credentials, WaybillDocument document, CancellationToken ct);
    Task<GatewayResult> ActivateAsync(RsCredentials credentials, long waybillId, CancellationToken ct);
    Task<GatewayResult> CloseAsync(RsCredentials credentials, long waybillId, CancellationToken ct);
    Task<GatewayResult> CancelAsync(RsCredentials credentials, long waybillId, CancellationToken ct);
}
