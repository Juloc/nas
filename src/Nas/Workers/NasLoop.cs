using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Nas;

/// <summary>
/// Lets the loop start its next round at once: a wake that was just sent calls <see cref="Poke"/>, so the NAS is watched from that moment and not up to two minutes later. A poke while a round runs is kept for the next wait (never more than one).
/// </summary>
public sealed class WakeSignal
{
    private readonly SemaphoreSlim _poked = new(0, 1);

    public void Poke()
    {
        try { _poked.Release(); }
        catch (SemaphoreFullException) { /* one is already waiting */ }
    }

    /// <summary>Waits up to <paramref name="time"/> or until poked; true when poked.</summary>
    public Task<bool> WaitAsync(TimeSpan time, CancellationToken ct) => _poked.WaitAsync(time, ct);
}

/// <summary>
/// The background loop (PLAN 4): a round every 2 minutes, every 10 seconds while a wake that was sent is watched (PLAN 5). It does nothing until the owner has set the account and turned the automatics on (<see cref="NasCycle"/> sends nothing to the
/// NAS before). A fault is logged as its type only (never a message, which could hold an address or a header) and the next round tries again.
/// </summary>
public sealed class NasLoop(NasCycle cycle, WakeSignal signal, ILogger<NasLoop> log) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(2), WatchEvery = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var wait = Every;
                try { if ((await cycle.RunOnceAsync(stoppingToken)).Code == NasCycle.Waking) wait = WatchEvery; }
                catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("A round of the NAS loop failed ({Type}); it is tried again in two minutes.", e.GetType().Name); }
                await signal.WaitAsync(wait, stoppingToken);
            }
        }
        catch (OperationCanceledException) { /* the server stops */ }
    }
}
