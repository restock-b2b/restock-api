using Restock.Application.Abstractions;

namespace Restock.Infrastructure.Integrations;

/// <summary>
/// Registered when neither the real RS.ge client nor the simulator is: the app still starts, and
/// issuing a waybill fails with a clear message instead of a dependency-injection crash.
/// </summary>
internal sealed class UnconfiguredRsGeGateway : IWaybillGateway
{
    private static Task<GatewayResult> NotConfigured() => Task.FromResult(new GatewayResult(
        false, null, null, "not_configured", "The RS.ge client is not configured on this server.", "{}", "{}"));

    public Task<GatewayResult> SaveAsync(RsCredentials credentials, WaybillDocument document, CancellationToken ct) => NotConfigured();
    public Task<GatewayResult> ActivateAsync(RsCredentials credentials, long waybillId, CancellationToken ct) => NotConfigured();
    public Task<GatewayResult> CloseAsync(RsCredentials credentials, long waybillId, CancellationToken ct) => NotConfigured();
    public Task<GatewayResult> CancelAsync(RsCredentials credentials, long waybillId, CancellationToken ct) => NotConfigured();
}
