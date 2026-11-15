using Restock.Application.Abstractions;
using Restock.Application.Integrations;

namespace Restock.Api.Background;

/// <summary>
/// Runs queued ERP syncs one at a time, each in its own scope (its own DbContext), so a long import
/// never holds an HTTP request open. On startup, runs orphaned by a previous crash are failed first.
/// </summary>
internal sealed class SyncWorker(ISyncQueue queue, IServiceScopeFactory scopes, ILogger<SyncWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await using (var scope = scopes.CreateAsyncScope())
        {
            var orphaned = await scope.ServiceProvider.GetRequiredService<IErpSyncService>().FailInterruptedRunsAsync(stoppingToken);
            if (orphaned > 0) log.LogWarning("Marked {Count} interrupted sync run(s) as failed", orphaned);
        }

        await foreach (var runId in queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IErpSyncService>().RunAsync(runId, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Sync run {RunId} crashed outside its own error handling", runId);   // keep the worker alive
            }
        }
    }
}
