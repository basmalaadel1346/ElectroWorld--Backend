using Microsoft.Extensions.Options;
using TutoringBL;
using TutoringBL.Services;

namespace ElectroWorld.BackgroundJobs;

/// <summary>
/// Writes the AI spend that <see cref="AiSpendRecorder"/> accumulated in memory to
/// <c>Tutoring.AiSpend</c>, every <c>Tutoring:AiSpendFlushSeconds</c>, and once more on
/// shutdown so a clean stop loses nothing.
///
/// A failed write puts the batch back for the next tick rather than dropping it: a
/// database blip delays the numbers, it does not lose them. Only a crash can, and then
/// at most one interval's worth.
/// </summary>
public sealed class AiSpendFlushWorker : BackgroundService
{
    private readonly AiSpendRecorder _recorder;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TutoringSettings _settings;
    private readonly ILogger<AiSpendFlushWorker> _logger;

    public AiSpendFlushWorker(
        AiSpendRecorder recorder,
        IServiceScopeFactory scopeFactory,
        IOptions<TutoringSettings> settings,
        ILogger<AiSpendFlushWorker> logger)
    {
        _recorder = recorder;
        _scopeFactory = scopeFactory;
        _settings = settings.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();

        using var timer = new PeriodicTimer(_settings.AiSpendFlushInterval);

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                await FlushAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host is shutting down; StopAsync does the final flush.
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);

        // The last interval's spend, written with whatever time the host gives us.
        await FlushAsync(cancellationToken);
    }

    private async Task FlushAsync(CancellationToken cancellationToken)
    {
        var batch = _recorder.Drain();

        if (batch.Count == 0)
            return;

        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<AiSpendStore>();

            await store.AddAsync(batch, cancellationToken);
        }
        catch (Exception ex)
        {
            _recorder.Restore(batch);

            if (ex is not OperationCanceledException)
                _logger.LogWarning(ex,
                    "Could not write {Count} AI spend row(s); they are kept and retried at the next flush.",
                    batch.Count);
        }
    }
}
