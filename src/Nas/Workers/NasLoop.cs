using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Nas;

/// <summary>
/// The background loop (PLAN 4): a round every 2 minutes. It does nothing until the owner has set the account and turned the automatics on (<see cref="NasCycle"/> sends nothing to the NAS before). A fault is logged as its type only
/// (never a message, which could hold an address or a header) and the next round tries again.
/// </summary>
public sealed class NasLoop(NasCycle cycle, ILogger<NasLoop> log) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every);
        try
        {
            do
            {
                try { await cycle.RunOnceAsync(stoppingToken); }
                catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("A round of the NAS loop failed ({Type}); it is tried again in two minutes.", e.GetType().Name); }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { /* the server stops */ }
    }
}
