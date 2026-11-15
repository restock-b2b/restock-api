using Restock.Application.Platform;

namespace Restock.Api.Background;

/// <summary>
/// Hourly: delivered orders past their due date become "overdue" and both sides are notified.
/// Runs in-process; with several API instances, two may run it at once, which is harmless -
/// the update is idempotent and optimistic concurrency stops double notifications.
/// </summary>
internal sealed class OverdueInvoicesJob(IServiceScopeFactory scopes, TimeProvider clock, ILogger<OverdueInvoicesJob> log) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var marked = await scope.ServiceProvider.GetRequiredService<IOverdueInvoices>().MarkOverdueAsync(stoppingToken);
                if (marked > 0) log.LogInformation("Marked {Count} order(s) overdue", marked);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Overdue invoice check failed; retrying in {Interval}", Interval);   // never kill the host
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
