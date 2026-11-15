using System.Collections.Concurrent;
using System.Text.Json;
using Restock.Application.Abstractions;

namespace Restock.Infrastructure.Integrations;

/// <summary>
/// Stands in for the RS.ge waybill service until test access is granted (stage 5), following its
/// lifecycle: save -> activate (number assigned) -> close, or cancel. Validates what RS.ge is known
/// to validate and answers in the same spirit - negative codes for errors.
///
/// Deterministic failure switches for tests and demos:
///   service password "wrong"      -> authentication failure
///   buyer tax id "000000000"      -> buyer not found in the taxpayer registry
/// </summary>
internal sealed class SimulatedRsGeGateway(TimeProvider clock) : IWaybillGateway
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly ConcurrentDictionary<long, string> _status = new();   // id -> saved | active | closed | cancelled
    // Seeded from the clock: like RS.ge, ids are never reused, even after the simulator restarts
    // while the database keeps the waybills it issued before.
    private long _nextId = clock.GetUtcNow().ToUnixTimeMilliseconds() * 1000;

    public Task<GatewayResult> SaveAsync(RsCredentials credentials, WaybillDocument document, CancellationToken ct)
    {
        var request = Serialize(new { operation = "save_waybill", su = credentials.ServiceUser, waybill = document });
        string? error = Authenticate(credentials)
            ?? (!IsTaxId(document.SellerTaxId) ? "-1001|Seller tax id is invalid" : null)
            ?? (!IsTaxId(document.BuyerTaxId) ? "-1002|Buyer tax id is invalid" : null)
            ?? (document.BuyerTaxId == "000000000" ? "-1003|Buyer is not registered as a taxpayer" : null)
            ?? (document.BuyerTaxId == document.SellerTaxId ? "-1004|Buyer and seller cannot be the same" : null)
            ?? (document.Goods.Count == 0 ? "-1005|A waybill needs at least one line" : null)
            ?? (document.Goods.Any(g => g.Quantity <= 0) ? "-1006|Quantities must be positive" : null);
        if (error is not null) return Fail(request, error);

        var id = Interlocked.Increment(ref _nextId);
        _status[id] = "saved";
        return Ok(request, id, null);
    }

    public Task<GatewayResult> ActivateAsync(RsCredentials credentials, long waybillId, CancellationToken ct) =>
        Transition(credentials, waybillId, "send_waybill", from: "saved", to: "active",
            number: $"{clock.GetUtcNow():yy}{waybillId % 100_000_000:00000000}");

    public Task<GatewayResult> CloseAsync(RsCredentials credentials, long waybillId, CancellationToken ct) =>
        Transition(credentials, waybillId, "close_waybill", from: "active", to: "closed");

    public Task<GatewayResult> CancelAsync(RsCredentials credentials, long waybillId, CancellationToken ct)
    {
        var request = Serialize(new { operation = "ref_waybill", su = credentials.ServiceUser, waybillId });
        if (Authenticate(credentials) is { } auth) return Fail(request, auth);
        if (!_status.TryGetValue(waybillId, out var current)) return Fail(request, "-2001|Waybill not found");
        if (current is "closed" or "cancelled") return Fail(request, $"-2002|A {current} waybill cannot be cancelled");
        _status[waybillId] = "cancelled";
        return Ok(request, waybillId, null);
    }

    private Task<GatewayResult> Transition(RsCredentials credentials, long id, string operation, string from, string to, string? number = null)
    {
        var request = Serialize(new { operation, su = credentials.ServiceUser, waybillId = id });
        if (Authenticate(credentials) is { } auth) return Fail(request, auth);
        if (!_status.TryGetValue(id, out var current)) return Fail(request, "-2001|Waybill not found");
        if (current != from) return Fail(request, $"-2003|Waybill is {current}, expected {from}");
        _status[id] = to;
        return Ok(request, id, number);
    }

    private static string? Authenticate(RsCredentials c) =>
        string.IsNullOrWhiteSpace(c.ServiceUser) || c.ServicePassword == "wrong" ? "-100|Service user authentication failed" : null;

    private static bool IsTaxId(string value) => value.Length is 9 or 11 && value.All(char.IsAsciiDigit);

    private static Task<GatewayResult> Ok(string request, long id, string? number) =>
        Task.FromResult(new GatewayResult(true, id, number, null, null, request,
            Serialize(new { result = id, waybillNumber = number, simulated = true })));

    private static Task<GatewayResult> Fail(string request, string error)
    {
        var (code, message) = (error.Split('|')[0], error.Split('|')[1]);
        return Task.FromResult(new GatewayResult(false, null, null, code, message, request,
            Serialize(new { result = code, message, simulated = true })));
    }

    private static string Serialize(object value) => JsonSerializer.Serialize(value, Json);
}
