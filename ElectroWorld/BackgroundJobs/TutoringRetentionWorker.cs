using Microsoft.Extensions.Options;
using TutoringBL;
using TutoringBL.Services;

namespace ElectroWorld.BackgroundJobs;

/// <summary>
/// Runs <see cref="TutoringRetentionService.SweepAsync"/> every
/// <c>Tutoring:RetentionSweepIntervalMinutes</c>: retires idle dialogues, purges
/// transcripts past <c>Tutoring:TranscriptRetentionDays</c> and circuit attempts past
/// <c>Tutoring:CircuitAttemptRetentionDays</c>. The rules live in the service; this
/// class only schedules them, the same split as the other workers.
/// </summary>
public sealed class TutoringRetentionWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TutoringSettings _settings;
    private readonly ILogger<TutoringRetentionWorker> _logger;

    public TutoringRetentionWorker(
        IServiceScopeFactory scopeFactory,
        IOptions<TutoringSettings> settings,
        ILogger<TutoringRetentionWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _settings = settings.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();

        // Said once and out loud: keeping children's transcripts forever should be a
        // decision somebody can see was made, not a default nobody noticed.
        if (_settings.EffectiveTranscriptRetentionDays == 0)
            _logger.LogWarning(
                "Tutoring:TranscriptRetentionDays is 0, so tutoring transcripts — which hold children's own words — "
              + "are kept indefinitely.");

        using var timer = new PeriodicTimer(_settings.RetentionSweepInterval);

        do
        {
            await SweepOnceAsync(stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task SweepOnceAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var retention = scope.ServiceProvider.GetRequiredService<TutoringRetentionService>();

            var result = await retention.SweepAsync(stoppingToken);

            if (result.DidAnything)
                _logger.LogInformation(
                    "Tutoring retention: retired {Retired} idle dialogue(s), purged {Conversations} transcript(s) "
                  + "and {Attempts} circuit attempt(s).",
                    result.RetiredConversations, result.PurgedConversations, result.PurgedCircuitAttempts);

            // Daily AI spend older than the retention window becomes monthly rows, so the
            // spend table stops growing without losing the history.
            var rolledUp = await scope.ServiceProvider.GetRequiredService<AiSpendStore>()
                .RollUpOldDailyRowsAsync(stoppingToken);

            if (rolledUp > 0)
                _logger.LogInformation("AI spend: rolled {Rows} daily row(s) up into monthly totals.", rolledUp);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host is shutting down.
        }
        catch (Exception ex)
        {
            // Never let one failed run stop the host. The next tick retries.
            _logger.LogError(ex, "Tutoring retention sweep failed; it will run again at the next interval.");
        }
    }
}
